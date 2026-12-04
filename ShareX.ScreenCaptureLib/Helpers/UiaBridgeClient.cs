#region License Information (GPL v3)

/*
    ShareX - A program that allows you to take screenshots and share any file type
    Copyright (c) 2007-2026 ShareX Team

    This program is free software; you can redistribute it and/or
    modify it under the terms of the GNU General Public License
    as published by the Free Software Foundation; either version 2
    of the License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU General Public License for more details.

    You should have received a copy of the GNU General Public License
    along with this program; if not, write to the Free Software
    Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

    Optionally you can also view the license at <http://www.gnu.org/licenses/>.
*/

#endregion License Information (GPL v3)

#nullable enable

using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Talks to a small .NET Framework helper that owns the UI Automation client. The .NET 10 UIA wrapper
/// cannot enumerate other applications on this platform, while the .NET Framework one can, so the helper
/// answers element queries over stdin/stdout. This gives control level picking without any image analysis
/// and without starting the target application in a special mode.
/// </summary>
public static class UiaBridgeClient
{
    private static readonly object Gate = new();
    private static Process? _process;
    private static System.Collections.Concurrent.BlockingCollection<string>? _responses;
    private static Task? _reader;
    private static string? _executablePath;
    private static bool _unavailable;

    /// <summary>Starts (and compiles on first use) the helper off the UI thread.</summary>
    public static void Warmup()
    {
        lock (Gate)
        {
            EnsureProcess();
        }
    }

    public static bool TryQuery(int screenX, int screenY, int excludedProcessId, IntPtr windowHandle,
        out Rectangle rectangle, out string label)
    {
        rectangle = Rectangle.Empty;
        label = string.Empty;

        lock (Gate)
        {
            if (!EnsureProcess()) return false;

            try
            {
                if (_process == null || _process.HasExited || _responses == null) return false;

                while (_responses.TryTake(out _))
                {
                    // Drop answers that belong to an older point so a slow query cannot lag one result behind.
                }

                _process.StandardInput.WriteLine(
                    $"{screenX} {screenY} {excludedProcessId} {windowHandle.ToInt64()}");
                _process.StandardInput.Flush();

                if (!_responses.TryTake(out string? line, 900) || string.IsNullOrEmpty(line))
                {
                    while (_responses.TryTake(out _))
                    {
                    }

                    return false;
                }

                using JsonDocument document = JsonDocument.Parse(line);
                JsonElement root = document.RootElement;

                if (!root.TryGetProperty("ok", out JsonElement ok) || !ok.GetBoolean()) return false;

                rectangle = new Rectangle(
                    root.GetProperty("l").GetInt32(),
                    root.GetProperty("t").GetInt32(),
                    Math.Max(1, root.GetProperty("w").GetInt32()),
                    Math.Max(1, root.GetProperty("h").GetInt32()));

                string name = root.TryGetProperty("n", out JsonElement nameElement) ? nameElement.GetString() ?? "" : "";
                string type = root.TryGetProperty("ty", out JsonElement typeElement) ? typeElement.GetString() ?? "" : "";

                label = string.IsNullOrWhiteSpace(name) ? type : $"{type} \"{name}\"";

                return rectangle.Width > 1 && rectangle.Height > 1;
            }
            catch
            {
                Shutdown();
                return false;
            }
        }
    }

    private static string? ReadLine(Process process, int timeoutMilliseconds)
    {
        Task<string?> readTask = process.StandardOutput.ReadLineAsync();
        return readTask.Wait(timeoutMilliseconds) ? readTask.Result : null;
    }

    private static bool EnsureProcess()
    {
        // Deliberately not logged per call: the dwell timer used to write one line per query.
        if (_unavailable) return false;
        if (_process is { HasExited: false }) return true;

        Shutdown();
        string? executable = EnsureExecutable();

        if (executable == null) return false;

        try
        {
            ProcessStartInfo startInfo = new(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            _process = Process.Start(startInfo);

            if (_process == null) return false;

            BlockingCollection<string> responses = new();
            _responses = responses;

            _reader = Task.Run(() =>
            {
                try
                {
                    string? line;
                    while ((line = _process.StandardOutput.ReadLine()) != null)
                    {
                        responses.Add(line);
                    }
                }
                catch
                {
                    // reader ends when the helper exits
                }
            });

            HelpersLib.DebugHelper.WriteLine("[UIA] bridge started: " + executable + " pid=" + _process.Id);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void Shutdown()
    {
        try
        {
            if (_process is { HasExited: false })
            {
                _process.StandardInput.Close();
                _process.Kill();
            }
        }
        catch
        {
            // ignored
        }

        _process?.Dispose();
        _process = null;
    }

    /// <summary>Extracts the embedded helper source and compiles it once with the .NET Framework compiler.</summary>
    private static string? EnsureExecutable()
    {
        if (_executablePath != null && File.Exists(_executablePath)) return _executablePath;

        try
        {
            Assembly assembly = typeof(UiaBridgeClient).Assembly;
            using Stream? stream = assembly.GetManifestResourceStream("ShareX.ScreenCaptureLib.UiaBridge.cs");

            if (stream == null)
            {
                HelpersLib.DebugHelper.WriteLine("[UIA] embedded resource missing");
                _unavailable = true;
                return null;
            }

            using StreamReader reader = new(stream, Encoding.UTF8);
            string source = reader.ReadToEnd();

            using SHA256 sha = SHA256.Create();
            string hash = Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(source)))[..16];

            string directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShareX", "UiaBridge", hash);
            string executable = Path.Combine(directory, "UiaBridge.exe");

            if (File.Exists(executable))
            {
                _executablePath = executable;
                return executable;
            }

            Directory.CreateDirectory(directory);
            string sourcePath = Path.Combine(directory, "UiaBridge.cs");
            File.WriteAllText(sourcePath, source, new UTF8Encoding(false));

            string framework = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"Microsoft.NET\Framework64\v4.0.30319");
            string compiler = Path.Combine(framework, "csc.exe");
            string wpf = Path.Combine(framework, "WPF");

            if (!File.Exists(compiler))
            {
                HelpersLib.DebugHelper.WriteLine("[UIA] csc missing: " + compiler);
                _unavailable = true;
                return null;
            }

            StringBuilder arguments = new();
            arguments.Append("/nologo /target:exe /platform:x64 /optimize+ ");
            arguments.Append($"/out:\"{executable}\" ");
            arguments.Append($"/reference:\"{Path.Combine(wpf, "UIAutomationClient.dll")}\" ");
            arguments.Append($"/reference:\"{Path.Combine(wpf, "UIAutomationTypes.dll")}\" ");
            arguments.Append($"/reference:\"{Path.Combine(wpf, "WindowsBase.dll")}\" ");
            arguments.Append($"\"{sourcePath}\"");

            ProcessStartInfo compileInfo = new(compiler, arguments.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using Process? compile = Process.Start(compileInfo);
            if (compile == null) return null;

            compile.WaitForExit(30000);

            if (!File.Exists(executable))
            {
                HelpersLib.DebugHelper.WriteLine("[UIA] compile failed: " + (compile.StandardError.ReadToEnd()));
                return null;
            }

            _executablePath = executable;
            return executable;
        }
        catch
        {
            return null;
        }
    }
}