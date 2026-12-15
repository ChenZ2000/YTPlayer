using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace YTPlayer.Utils
{
    // The 2.9.0 updater and manual ZIP installs overlay the old directory.
    // Only retire recognized build outputs that have a replacement in libs.
    internal static class PortableUpgrade
    {
        internal static void RetireOldOutputs(string root)
        {
            string libs = Path.Combine(root, "libs");
            if (!IsLocalDirectory(root) || !IsLocalDirectory(libs) ||
                !File.Exists(Path.Combine(libs, "YTPlayer.App.exe")) ||
                !File.Exists(Path.Combine(root, "YTPlayer.exe"))) return;

            foreach (string name in new[] { "YTPlayer.exe.config", "YTPlayer.pdb", "YTPlayer.Updater.exe",
                                           "YTPlayer.Updater.exe.config", "YTPlayer.Updater.pdb" })
                Retire(root, libs, name);

            string runtimes = Path.Combine(root, "runtimes");
            if (!IsLocalDirectory(runtimes)) return;
            foreach (string rid in new[] { "win-x64", "win-x86", "win-arm64" })
            {
                string platform = Path.Combine(runtimes, rid);
                if (!IsLocalDirectory(platform)) continue;
                string native = Path.Combine(platform, "native");
                if (IsLocalDirectory(native))
                {
                    Retire(native, libs, "WebView2Loader.dll");
                    if (rid == "win-x64") Retire(native, libs, "ClearScriptV8.win-x64.dll");
                    RemoveIfEmpty(native);
                }
                RemoveIfEmpty(platform);
            }
            RemoveIfEmpty(runtimes);
        }

        private static bool IsLocalDirectory(string path)
        {
            var directory = new DirectoryInfo(path);
            return directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }

        private static void Retire(string oldDirectory, string libs, string name)
        {
            string old = Path.Combine(oldDirectory, name);
            string replacement = Path.Combine(libs, name);
            if (!File.Exists(old) || !File.Exists(replacement)) return;
            try
            {
                if (File.GetAttributes(old).HasFlag(FileAttributes.ReparsePoint) ||
                    File.GetAttributes(replacement).HasFlag(FileAttributes.ReparsePoint)) return;
                if (name.EndsWith(".config", StringComparison.OrdinalIgnoreCase))
                {
                    // A user-edited CLR configuration is never discarded.
                    if (new FileInfo(old).Length > 8192 || new FileInfo(replacement).Length > 8192 ||
                        File.ReadAllText(old) != File.ReadAllText(replacement)) return;
                }
                else if (name.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                {
                    using var file = File.OpenRead(old);
                    var header = new byte[24];
                    if (file.Read(header) != header.Length) return;
                    string signature = System.Text.Encoding.ASCII.GetString(header);
                    if (!signature.StartsWith("Microsoft C/C++ MSF", StringComparison.Ordinal) &&
                        !signature.StartsWith("BSJB", StringComparison.Ordinal)) return;
                }
                else
                {
                    var previous = FileVersionInfo.GetVersionInfo(old);
                    var current = FileVersionInfo.GetVersionInfo(replacement);
                    if (!name.Equals(previous.OriginalFilename, StringComparison.OrdinalIgnoreCase) ||
                        string.IsNullOrEmpty(current.ProductName) || previous.ProductName != current.ProductName) return;
                }
                File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                Debug.WriteLine(ex.Message);
            }
        }

        private static void RemoveIfEmpty(string path)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine(ex.Message);
            }
        }
    }
}
