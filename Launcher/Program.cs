using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using MessageBox = YTPlayer.MessageBox;
using YTPlayer.Forms;
using YTPlayer.Utils;

namespace YTPlayer.Launcher
{
    internal static class Program
    {
        private const string LibsFolderName = "libs";
        private const string MainExeName = "YTPlayer.App.exe";
        private const string MainDllName = "YTPlayer.App.dll";
        private const string RootEnvVar = "YTPLAYER_ROOT";
        private static readonly Version FallbackDesktopRuntime = new Version(10, 0, 0);
        private static readonly string LauncherLogPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "YTPlayer",
            "logs",
            "launcher.log");

        [STAThread]
        private static void Main(string[] args)
        {
            try
            {
                L.InitializeFromProfile(AppDomain.CurrentDomain.BaseDirectory);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                ThemeManager.Initialize();

                string rootDir = AppDomain.CurrentDomain.BaseDirectory;
                string libsDir = Path.Combine(rootDir, LibsFolderName);
                string mainExe = Path.Combine(libsDir, MainExeName);
                string mainDll = Path.Combine(libsDir, MainDllName);

                if (!File.Exists(mainExe))
                {
                    ShowError(L.F($"YTPlayer main application not found.\r\n{mainExe}"));
                    return;
                }

                string runtimeConfigPath = Path.Combine(libsDir, "YTPlayer.App.runtimeconfig.json");
                string depsPath = Path.Combine(libsDir, "YTPlayer.App.deps.json");
                if (!EnsureDotNetDesktopRuntime(runtimeConfigPath, out string? dotNetRoot, out string? dotNetExe))
                {
                    return;
                }

                Environment.SetEnvironmentVariable(RootEnvVar, rootDir);

                var startInfo = BuildLaunchInfo(mainExe, mainDll, runtimeConfigPath, depsPath, dotNetExe, args, rootDir);

                if (!string.IsNullOrWhiteSpace(dotNetRoot))
                {
                    startInfo.EnvironmentVariables["DOTNET_ROOT"] = dotNetRoot;
                    startInfo.EnvironmentVariables["DOTNET_ROOT(x64)"] = dotNetRoot;
                    startInfo.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0";
                }

                ForegroundWindowHelper.MarkForegroundRequest(startInfo);
                Process? launchedProcess = Process.Start(startInfo);
                if (launchedProcess == null)
                {
                    ShowError(L.T("Could not launch YTPlayer. Process.Start returned no process."));
                    WriteLauncherLog("主程序启动失败：Process.Start 返回 null。");
                    return;
                }

                bool activated = ForegroundWindowHelper.TryBringProcessToForeground(
                    launchedProcess,
                    WriteLauncherLog,
                    timeoutMs: 9000);
                WriteLauncherLog(activated
                    ? $"主程序前台激活成功，PID={launchedProcess.Id}。"
                    : $"主程序前台激活失败，PID={launchedProcess.Id}，请检查系统前台限制策略。");
            }
            catch (Exception ex)
            {
                WriteLauncherLog($"启动异常：{ex}");
                ShowError(L.F($"YTPlayer failed to start.\r\n\r\n{ex.Message}"));
            }
        }

        private static bool EnsureDotNetDesktopRuntime(string runtimeConfigPath, out string? dotNetRoot, out string? dotNetExe)
        {
            dotNetRoot = null;
            dotNetExe = null;
            Version required = DependencyInstaller.TryGetRequiredDesktopRuntimeVersion(runtimeConfigPath) ?? FallbackDesktopRuntime;
            string localRoot = DependencyInstaller.GetLocalDotNetRoot();

            if (DependencyInstaller.TryResolveDesktopRuntime(
                    required,
                    out string? resolvedDotNetExe,
                    out string? resolvedDotNetRoot,
                    out _,
                    localRoot))
            {
                dotNetExe = resolvedDotNetExe;
                dotNetRoot = resolvedDotNetRoot;
                if (!string.IsNullOrWhiteSpace(dotNetRoot))
                {
                    string resolvedRoot = dotNetRoot!;
                    DependencyInstaller.ApplyDotNetRootToProcess(resolvedRoot);
                }
                return true;
            }

            DependencyInstallResult? result = null;
            using (var dialog = new DependencyInstallDialog(L.T("Preparing the runtime"), L.T("Downloading and installing the .NET 10 Desktop Runtime…")))
            {
                dialog.Shown += async (_, __) =>
                {
                    try
                    {
                        var progress = new Progress<DependencyInstallProgress>(dialog.UpdateProgress);
                        result = await DependencyInstaller.InstallDotNetDesktopRuntimeAsync(required, localRoot, progress, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        result = new DependencyInstallResult(false, ex.Message ?? L.T("Installation failed."));
                    }
                    finally
                    {
                        dialog.AllowClose();
                        dialog.Close();
                    }
                };

                dialog.ShowDialog();
            }

            if (result == null || !result.Success)
            {
                string message = result?.ErrorMessage ?? L.T(".NET Runtime installation failed.");
                ShowError(L.F($"YTPlayer cannot start because the .NET Runtime could not be installed.\r\n\r\n{message}"));
                return false;
            }

            string preferredRoot = string.IsNullOrWhiteSpace(result.InstallRoot) ? localRoot : result.InstallRoot!;
            if (DependencyInstaller.TryResolveDesktopRuntime(
                    required,
                    out string? installedDotNetExe,
                    out string? installedDotNetRoot,
                    out Version? foundVersion,
                    preferredRoot,
                    localRoot))
            {
                dotNetExe = installedDotNetExe;
                dotNetRoot = installedDotNetRoot;
                if (!string.IsNullOrWhiteSpace(dotNetRoot))
                {
                    string resolvedRoot = dotNetRoot!;
                    DependencyInstaller.ApplyDotNetRootToProcess(resolvedRoot);
                }
                return true;
            }

            string detected = foundVersion == null ? L.T("No compatible desktop runtime detected") : L.F($"Detected version {foundVersion}");
            ShowError(L.F($"YTPlayer cannot start after installation. It requires .NET Desktop Runtime {required} or later. {detected}."));
            return false;
        }

        private static ProcessStartInfo BuildLaunchInfo(
            string appExe,
            string appDll,
            string runtimeConfigPath,
            string depsPath,
            string? dotNetExe,
            string[] args,
            string rootDir)
        {
            // Prefer launching the app host directly so the shell and screen readers
            // identify the window as YTPlayer instead of generic ".NET Host".
            if (File.Exists(appExe))
            {
                return new ProcessStartInfo
                {
                    FileName = appExe,
                    Arguments = BuildArgumentString(args),
                    WorkingDirectory = rootDir,
                    UseShellExecute = false
                };
            }

            if (!string.IsNullOrWhiteSpace(dotNetExe) && File.Exists(dotNetExe))
            {
                string execArgs =
                    $"exec --runtimeconfig \"{runtimeConfigPath}\" --depsfile \"{depsPath}\" \"{appDll}\" {BuildArgumentString(args)}";
                return new ProcessStartInfo
                {
                    FileName = dotNetExe,
                    Arguments = execArgs.Trim(),
                    WorkingDirectory = rootDir,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
            }

            throw new FileNotFoundException(L.T("No application entry point found."), appExe);
        }

        private static string BuildArgumentString(string[] args)
        {
            if (args == null || args.Length == 0)
            {
                return string.Empty;
            }

            return string.Join(" ", args.Select(Quote));
        }

        private static string Quote(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "\"\"";
            }

            if (value.IndexOfAny(new[] { ' ', '"' }) < 0)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static void ShowError(string message)
        {
            MessageBox.Show(message, "YTPlayer", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static void WriteLauncherLog(string message)
        {
            try
            {
                string? dir = Path.GetDirectoryName(LauncherLogPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
                File.AppendAllText(LauncherLogPath, line + Environment.NewLine);
            }
            catch
            {
                // 忽略日志写入失败，避免影响启动流程
            }
        }
    }
}
