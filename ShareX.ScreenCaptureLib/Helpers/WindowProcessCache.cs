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

using ShareX.HelpersLib;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ShareX.ScreenCaptureLib;

/// <summary>
/// Cached, cheap lookups for a window's class and process name.
/// Reading them through <see cref="WindowInfo"/> costs a full process table walk per handle
/// (<c>Process.GetProcessById</c>), which froze the UI thread for seconds when the capture overlay filtered
/// hundreds of window and child control handles. The process name is read with
/// <c>QueryFullProcessImageName</c>, which only needs <c>PROCESS_QUERY_LIMITED_INFORMATION</c>, and both
/// values are cached so repeated hover hits do not pay for them again.
/// </summary>
internal static class WindowProcessCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(30);
    private static readonly ConcurrentDictionary<uint, Entry> ProcessNames = new();
    private static readonly ConcurrentDictionary<IntPtr, Entry> ClassNames = new();

    private const uint ProcessQueryLimitedInformation = 0x1000;

    private sealed record Entry(string Value, DateTime StampUtc);

    public static uint GetProcessId(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return 0;
        }

        NativeMethods.GetWindowThreadProcessId(handle, out uint pid);
        return pid;
    }

    public static string GetClassName(IntPtr handle)
    {
        if (handle == IntPtr.Zero)
        {
            return string.Empty;
        }

        DateTime now = DateTime.UtcNow;

        if (ClassNames.TryGetValue(handle, out Entry? cached) && now - cached.StampUtc <= Lifetime)
        {
            return cached.Value;
        }

        string className;

        try
        {
            className = new WindowInfo(handle).ClassName ?? string.Empty;
        }
        catch
        {
            className = string.Empty;
        }

        ClassNames[handle] = new Entry(className, now);
        return className;
    }

    public static string GetProcessName(IntPtr handle) => GetProcessName(GetProcessId(handle));

    public static string GetProcessName(uint pid)
    {
        if (pid == 0)
        {
            return string.Empty;
        }

        DateTime now = DateTime.UtcNow;

        if (ProcessNames.TryGetValue(pid, out Entry? cached) && now - cached.StampUtc <= Lifetime)
        {
            return cached.Value;
        }

        string name = ReadProcessName(pid);
        ProcessNames[pid] = new Entry(name, now);
        return name;
    }

    private static string ReadProcessName(uint pid)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);

        if (process != IntPtr.Zero)
        {
            try
            {
                StringBuilder buffer = new(1024);
                uint size = (uint)buffer.Capacity;

                if (QueryFullProcessImageName(process, 0, buffer, ref size) && size > 0)
                {
                    return Path.GetFileNameWithoutExtension(buffer.ToString(0, (int)size));
                }
            }
            catch
            {
                // Fall through to the managed lookup below.
            }
            finally
            {
                CloseHandle(process);
            }
        }

        try
        {
            using Process? managed = Process.GetProcessById((int)pid);
            return managed?.ProcessName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
