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

using Microsoft.Win32;
using ShareX.HelpersLib;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ShareX.Setup
{
    internal class Program
    {
        [Flags]
        private enum SetupJobs
        {
            None = 0,
            CreateSetup = 1,
            CreatePortable = 1 << 1,
            CreateDebug = 1 << 2,
            CreateSteamFolder = 1 << 3,
            CreateMicrosoftStoreFolder = 1 << 4,
            CreateMicrosoftStoreDebugFolder = 1 << 5,
            CompileAppx = 1 << 6,
            CreateChecksumFile = 1 << 7,
            OpenOutputDirectory = 1 << 8,

            Release = CreateSetup | CreatePortable | OpenOutputDirectory,
            Debug = CreateDebug | OpenOutputDirectory,
            Steam = CreateSteamFolder | OpenOutputDirectory,
            MicrosoftStore = CreateMicrosoftStoreFolder | CompileAppx | OpenOutputDirectory,
            MicrosoftStoreDebug = CreateMicrosoftStoreDebugFolder | CompileAppx | OpenOutputDirectory
        }

        private static SetupJobs Job { get; set; } = SetupJobs.Release;
        private static bool Silent { get; set; } = false;
        private static string Platform { get; set; } = "x64";

        private static string ParentDir;
        private static string Configuration;
        private static string AppVersion;
        private static string WindowsKitsDir;

        private static string RuntimeId => Platform == "arm64" ? "win-arm64" : "win-x64";
        private static string SolutionPath => Path.Combine(ParentDir, "ShareX.sln");
        private static string BinDir => Path.Combine(ParentDir, "ShareX", "bin", Configuration, RuntimeId);
        private static string SteamLauncherDir => Path.Combine(ParentDir, "ShareX.Steam", "bin", Configuration);
        private static string ExecutablePath => Path.Combine(BinDir, "ShareX.exe");

        private static string OutputDir => Path.Combine(ParentDir, "Output");
        private static string PortableOutputDir => Path.Combine(OutputDir, "ShareX-portable");
        private static string DebugOutputDir => Path.Combine(OutputDir, "ShareX-debug");
        private static string SteamOutputDir => Path.Combine(OutputDir, "ShareX-Steam");
        private static string MicrosoftStoreOutputDir => Path.Combine(OutputDir, "ShareX-MicrosoftStore");
        private static string MicrosoftStoreDebugOutputDir => Path.Combine(OutputDir, "ShareX-MicrosoftStore-debug");

        private static string SetupDir => Path.Combine(ParentDir, "ShareX.Setup");
        private static string InnoSetupDir => Path.Combine(SetupDir, "InnoSetup");
        private static string MicrosoftStorePackageFilesDir => Path.Combine(SetupDir, "MicrosoftStore");

        private static string SetupPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-setup-{Platform}.exe");
        private static string PortableZipPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-portable-{Platform}.zip");
        private static string DebugZipPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-debug-{Platform}.zip");
        private static string SteamUpdatesDir => Path.Combine(SteamOutputDir, "Updates");
        private static string SteamZipPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-Steam-{Platform}.zip");
        private static string MicrosoftStoreAppxPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-MicrosoftStore-{Platform}.appx");
        private static string MicrosoftStoreDebugAppxPath => Path.Combine(OutputDir, $"ShareX-{AppVersion}-MicrosoftStore-debug-{Platform}.appx");
        private static string MakeAppxPath => Path.Combine(WindowsKitsDir, "x64", "makeappx.exe");

        private const string InnoSetupCompilerPath = @"C:\Program Files (x86)\Inno Setup 6\ISCC.exe";

        /// <summary>Folder inside the portable package that holds the application files.</summary>
        private const string PortableAppFolderName = "app";

        private static void Main(string[] args)
        {
            Console.WriteLine("ShareX setup started.");

            CheckArgs(args);

            Console.WriteLine("Job: " + Job);

            UpdatePaths();

            if (Directory.Exists(OutputDir))
            {
                Console.WriteLine("Cleaning output directory: " + OutputDir);

                Directory.Delete(OutputDir, true);
            }

            if (Job.HasFlag(SetupJobs.CreateSetup))
            {
                CompileSetup();
            }

            if (Job.HasFlag(SetupJobs.CreatePortable))
            {
                CreateFolder(BinDir, PortableOutputDir, SetupJobs.CreatePortable);

                CreatePortableLauncher(PortableOutputDir);

                CreateZipFile(PortableOutputDir, PortableZipPath);
            }

            if (Job.HasFlag(SetupJobs.CreateDebug))
            {
                CreateFolder(BinDir, DebugOutputDir, SetupJobs.CreateDebug);

                CreateZipFile(DebugOutputDir, DebugZipPath);
            }

            if (Job.HasFlag(SetupJobs.CreateSteamFolder))
            {
                CreateSteamFolder();

                CreateZipFile(SteamOutputDir, SteamZipPath);
            }

            if (Job.HasFlag(SetupJobs.CreateMicrosoftStoreFolder))
            {
                CreateFolder(BinDir, MicrosoftStoreOutputDir, SetupJobs.CreateMicrosoftStoreFolder);

                if (Job.HasFlag(SetupJobs.CompileAppx))
                {
                    CompileAppx(MicrosoftStoreOutputDir, MicrosoftStoreAppxPath);
                }
            }

            if (Job.HasFlag(SetupJobs.CreateMicrosoftStoreDebugFolder))
            {
                CreateFolder(BinDir, MicrosoftStoreDebugOutputDir, SetupJobs.CreateMicrosoftStoreDebugFolder);

                if (Job.HasFlag(SetupJobs.CompileAppx))
                {
                    CompileAppx(MicrosoftStoreDebugOutputDir, MicrosoftStoreDebugAppxPath);
                }
            }

            if (!Silent && Job.HasFlag(SetupJobs.OpenOutputDirectory))
            {
                FileHelpers.OpenFolder(OutputDir, false);
            }

            Console.WriteLine("ShareX setup successfully completed.");
        }

        private static void CheckArgs(string[] args)
        {
            CLIManager cli = new CLIManager(args);
            cli.ParseCommands();

            Silent = cli.IsCommandExist("Silent");

            if (Silent)
            {
                Console.WriteLine("Silent: " + Silent);
            }

            CLICommand command = cli.GetCommand("Job");

            if (command != null)
            {
                string parameter = command.Parameter;

                if (Enum.TryParse(parameter, out SetupJobs job))
                {
                    Job = job;
                }
                else
                {
                    Console.WriteLine("Invalid job: " + parameter);

                    Environment.Exit(0);
                }
            }

            CLICommand platformCommand = cli.GetCommand("Platform");

            if (platformCommand != null)
            {
                Platform = platformCommand.Parameter.ToLowerInvariant();
                Console.WriteLine("Platform: " + Platform);
            }
        }

        private static void UpdatePaths()
        {
            ParentDir = Directory.GetCurrentDirectory();

            if (!File.Exists(SolutionPath))
            {
                Console.WriteLine("Invalid parent directory: " + ParentDir);

                ParentDir = FileHelpers.GetAbsolutePath(@"..\..\..\..\");

                if (!File.Exists(SolutionPath))
                {
                    Console.WriteLine("Invalid parent directory: " + ParentDir);

                    Environment.Exit(0);
                }
            }

            Console.WriteLine("Parent directory: " + ParentDir);

            if (Job.HasFlag(SetupJobs.CreateDebug))
            {
                Configuration = "Debug";
            }
            else if (Job.HasFlag(SetupJobs.CreateSteamFolder))
            {
                Configuration = "Steam";
            }
            else if (Job.HasFlag(SetupJobs.CreateMicrosoftStoreFolder))
            {
                Configuration = "MicrosoftStore";
            }
            else if (Job.HasFlag(SetupJobs.CreateMicrosoftStoreDebugFolder))
            {
                Configuration = "MicrosoftStoreDebug";
            }
            else
            {
                Configuration = "Release";
            }

            Console.WriteLine("Configuration: " + Configuration);

            FileVersionInfo versionInfo = FileVersionInfo.GetVersionInfo(ExecutablePath);
            AppVersion = versionInfo.ProductVersion;

            Console.WriteLine("Application version: " + AppVersion);

            if (Job.HasFlag(SetupJobs.CompileAppx))
            {
                string sdkInstallationFolder = RegistryHelpers.GetValueString(@"SOFTWARE\WOW6432Node\Microsoft\Microsoft SDKs\Windows\v10.0",
                    "InstallationFolder", RegistryHive.LocalMachine);
                string sdkProductVersion = RegistryHelpers.GetValueString(@"SOFTWARE\WOW6432Node\Microsoft\Microsoft SDKs\Windows\v10.0",
                    "ProductVersion", RegistryHive.LocalMachine);
                WindowsKitsDir = Path.Combine(sdkInstallationFolder, "bin", Helpers.NormalizeVersion(sdkProductVersion).ToString());

                Console.WriteLine("Windows Kits directory: " + WindowsKitsDir);
            }
        }

        private static void CompileSetup()
        {
            CompileISSFile("ShareX-setup.iss");
            CreateChecksumFile(SetupPath);
        }

        private static void CompileISSFile(string fileName)
        {
            if (File.Exists(InnoSetupCompilerPath))
            {
                Console.WriteLine("Compiling setup file: " + fileName);

                using (Process process = new Process())
                {
                    ProcessStartInfo psi = new ProcessStartInfo()
                    {
                        FileName = InnoSetupCompilerPath,
                        WorkingDirectory = InnoSetupDir,
                        Arguments = $"/Q /DPlatform={Platform} \"{fileName}\"",
                        UseShellExecute = false
                    };

                    process.StartInfo = psi;
                    process.Start();
                    process.WaitForExit();
                }

                Console.WriteLine("Setup file compiled: " + fileName);
            }
            else
            {
                Console.WriteLine("InnoSetup compiler is missing: " + InnoSetupCompilerPath);
            }
        }

        private static void CompileAppx(string contentDirectory, string outputPackageName)
        {
            Console.WriteLine("Compiling appx file: " + contentDirectory);

            using (Process process = new Process())
            {
                ProcessStartInfo psi = new ProcessStartInfo()
                {
                    FileName = MakeAppxPath,
                    Arguments = $"pack /d \"{contentDirectory}\" /p \"{outputPackageName}\" /l /o",
                    UseShellExecute = false
                };

                process.StartInfo = psi;
                process.Start();
                process.WaitForExit();
            }

            Console.WriteLine("Appx file compiled: " + outputPackageName);

            CreateChecksumFile(outputPackageName);
        }

        private static void CreateSteamFolder()
        {
            Console.WriteLine("Creating Steam folder: " + SteamOutputDir);

            if (Directory.Exists(SteamOutputDir))
            {
                Directory.Delete(SteamOutputDir, true);
            }

            Directory.CreateDirectory(SteamOutputDir);

            FileHelpers.CopyFiles(Path.Combine(SteamLauncherDir, "ShareX_Launcher.exe"), SteamOutputDir);
            FileHelpers.CopyFiles(Path.Combine(SteamLauncherDir, "steam_appid.txt"), SteamOutputDir);
            FileHelpers.CopyFiles(Path.Combine(SteamLauncherDir, "installscript.vdf"), SteamOutputDir);
            FileHelpers.CopyFiles(SteamLauncherDir, SteamOutputDir, "*.dll");

            CreateFolder(BinDir, SteamUpdatesDir, SetupJobs.CreateSteamFolder);
        }

        private static void CreateFolder(string source, string destination, SetupJobs job)
        {
            Console.WriteLine("Creating folder: " + destination);

            if (Directory.Exists(destination))
            {
                Directory.Delete(destination, true);
            }

            Directory.CreateDirectory(destination);

            FileHelpers.CopyFiles(source, destination, "*.exe");
            FileHelpers.CopyFiles(source, destination, "*.dll");
            FileHelpers.CopyFiles(source, destination, "*.json");

            if (job == SetupJobs.CreateDebug || job == SetupJobs.CreateMicrosoftStoreDebugFolder)
            {
                FileHelpers.CopyFiles(source, destination, "*.pdb");
            }

            FileHelpers.CopyAll(Path.Combine(source, "Models"), Path.Combine(destination, "Models"));

            FileHelpers.CopyFiles(Path.Combine(ParentDir, "Licenses"), Path.Combine(destination, "Licenses"), "*.txt");

            FileHelpers.CopyFiles(Path.Combine(source, "ShareX_File_Icon.ico"), destination);

            foreach (string directory in Directory.GetDirectories(source))
            {
                string language = Path.GetFileName(directory);

                if (Regex.IsMatch(language, "^[a-z]{2}(?:-[A-Z]{2})?$"))
                {
                    FileHelpers.CopyFiles(Path.Combine(source, language), Path.Combine(destination, "Languages", language), "*.resources.dll");
                }
            }

            if (job == SetupJobs.CreatePortable)
            {
                FileHelpers.CreateEmptyFile(Path.Combine(destination, "Portable"));
            }
            else if (job == SetupJobs.CreateMicrosoftStoreFolder || job == SetupJobs.CreateMicrosoftStoreDebugFolder)
            {
                FileHelpers.CopyAll(MicrosoftStorePackageFilesDir, destination);

                string manifestPath = Path.Combine(destination, "AppxManifest.xml");

                if (File.Exists(manifestPath))
                {
                    string manifestContent = File.ReadAllText(manifestPath);
                    manifestContent = manifestContent.
                        Replace("{PLATFORM}", Platform).
                        Replace("{VERSION}", GetMicrosoftStoreManifestVersion());
                    File.WriteAllText(manifestPath, manifestContent);
                }
            }

            Console.WriteLine("Folder created: " + destination);
        }

        private static string GetMicrosoftStoreManifestVersion()
        {
            Version version = Version.Parse(AppVersion);
            int revision = version.Revision > -1 ? version.Revision : 0;
            return $"{version.Major}.{version.Minor}.{version.Build}.{revision}";
        }

        /// <summary>
        /// Keeps ShareX.exe alone at the top of the portable package: every application file moves into an
        /// "app" folder and the root exe becomes a small launcher, so the executable is easy to find after
        /// extracting. The launcher is compiled with the .NET Framework compiler so it needs no runtime.
        /// </summary>
        private static void CreatePortableLauncher(string destination)
        {
            Console.WriteLine("Creating portable launcher: " + Path.Combine(destination, "ShareX.exe"));

            string appDir = Path.Combine(destination, PortableAppFolderName);
            Directory.CreateDirectory(appDir);

            foreach (string file in Directory.GetFiles(destination))
            {
                File.Move(file, Path.Combine(appDir, Path.GetFileName(file)));
            }

            foreach (string directory in Directory.GetDirectories(destination))
            {
                if (string.Equals(Path.GetFullPath(directory), Path.GetFullPath(appDir), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.Move(directory, Path.Combine(appDir, Path.GetFileName(directory)));
            }

            string source = Path.Combine(SetupDir, "PortableLauncher", "Launcher.cs.txt");
            string prebuiltLauncher = Path.Combine(SetupDir, "PortableLauncher", "ShareX.Launcher.exe");
            string launcherPath = Path.Combine(destination, "ShareX.exe");
            string iconPath = Path.Combine(appDir, "ShareX_File_Icon.ico");

            if (File.Exists(prebuiltLauncher))
            {
                File.Copy(prebuiltLauncher, launcherPath, true);
            }
            else
            {
                CompilePortableLauncher(source, launcherPath, iconPath);
            }

            if (!File.Exists(launcherPath))
            {
                throw new FileNotFoundException("The portable launcher was not created.", launcherPath);
            }

            File.WriteAllText(Path.Combine(destination, "请先读我.txt"), BuildPortableReadme(), new UTF8Encoding(true));

            Console.WriteLine("Portable launcher created: " + launcherPath);
        }

        /// <summary>
        /// Fallback for checkout where the launcher was not built by the project: compile it with the .NET
        /// Framework compiler that ships with Windows.
        /// </summary>
        private static void CompilePortableLauncher(string source, string launcherPath, string iconPath)
        {
            if (!File.Exists(source))
            {
                throw new FileNotFoundException("The portable launcher source was not found.", source);
            }

            string compilerPath = GetCSharpCompilerPath();
            if (compilerPath == null)
            {
                throw new FileNotFoundException("The .NET Framework C# compiler (csc.exe) was not found.");
            }

            StringBuilder arguments = new StringBuilder();
            arguments.Append("/nologo /target:winexe /optimize+ ");
            arguments.Append($"/out:\"{launcherPath}\" ");
            arguments.Append("/r:System.dll /r:System.Windows.Forms.dll ");
            if (File.Exists(iconPath))
            {
                arguments.Append($"/win32icon:\"{iconPath}\" ");
            }
            arguments.Append($"\"{source}\"");

            ProcessStartInfo startInfo = new ProcessStartInfo(compilerPath, arguments.ToString())
            {
                UseShellExecute = true,
                CreateNoWindow = true
            };

            using (Process process = Process.Start(startInfo))
            {
                process.WaitForExit();

                if (process.ExitCode != 0)
                {
                    throw new Exception("The portable launcher could not be compiled. csc exit code: " + process.ExitCode +
                        Environment.NewLine + "Command line: " + arguments);
                }
            }
        }

        private static string GetCSharpCompilerPath()
        {
            string windowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string[] candidates =
            [
                Path.Combine(windowsDir, "Microsoft.NET", "Framework64", "v4.0.30319", "csc.exe"),
                Path.Combine(windowsDir, "Microsoft.NET", "Framework", "v4.0.30319", "csc.exe")
            ];

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static string BuildPortableReadme()
        {
            StringBuilder text = new StringBuilder();
            text.AppendLine("ShareX Streamline 便携版");
            text.AppendLine("========================");
            text.AppendLine();
            text.AppendLine("双击 ShareX.exe 即可运行。");
            text.AppendLine();
            text.AppendLine("目录说明");
            text.AppendLine("  ShareX.exe    启动器，单独放在最外层，方便查找");
            text.AppendLine("  app\\          程序全部文件（运行时、语言包、OCR 模型、ffmpeg 等），不要删除或移动");
            text.AppendLine("  请先读我.txt    本说明");
            text.AppendLine();
            text.AppendLine("注意事项");
            text.AppendLine("  * 请先把压缩包完整解压，不要在压缩包里直接双击运行。");
            text.AppendLine("  * app 文件夹必须和 ShareX.exe 放在同一目录，否则启动器会报找不到程序。");
            text.AppendLine("  * 便携模式：配置、日志、截图、录像都写在 app\\ShareX\\ 下，换电脑复制整个目录即可。");
            text.AppendLine("  * 首次运行若出现 Windows 安全提示，选择“更多信息 → 仍要运行”。");
            text.AppendLine();
            text.AppendLine("常用快捷键");
            text.AppendLine("  Ctrl + Shift + X          区域截图");
            text.AppendLine("  PrintScreen               全屏截图");
            text.AppendLine("  Alt + PrintScreen         活动窗口截图");
            text.AppendLine("  Ctrl + Shift + C          区域录屏");
            text.AppendLine("  Ctrl + Shift + PrintScreen 录制 GIF");
            return text.ToString();
        }

        private static void CreateZipFile(string source, string archivePath)
        {
            Console.WriteLine("Creating zip file: " + archivePath);

            ZipManager.Compress(source, archivePath);
            CreateChecksumFile(archivePath);
        }

        private static void CreateChecksumFile(string filePath)
        {
            if (Job.HasFlag(SetupJobs.CreateChecksumFile))
            {
                Console.WriteLine("Creating checksum file: " + filePath);

                Helpers.CreateChecksumFile(filePath);
            }
        }
    }
}
