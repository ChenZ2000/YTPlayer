using System;
using System.IO;

namespace YTPlayer.Utils
{
    // Shared by the .NET player and both .NET Framework entry points.
    // An installation records a mode, never the identity or path of its owner.
    internal static class ProfilePaths
    {
        internal const string MarkerName = "YTPlayer.storage.json";
        internal const string ConfigName = "config.json";
        internal const string AccountName = "account.json";
        internal const string UserMode = "CurrentUser";

        internal static string Marker(string root) => Path.Combine(root, "libs", MarkerName);
        internal static string LegacyMarker(string root) => Path.Combine(root, MarkerName);

        internal static string FindMarker(string root)
        {
            string marker = Marker(root);
            return File.Exists(marker) ? marker : LegacyMarker(root);
        }

        // Resolve once per process. Portable startup never needs to query Windows
        // for the Documents folder, which may be on a redirected network share.
        private static readonly Lazy<string> WindowsProfileDirectory = new Lazy<string>(() =>
            ResolveUserDirectory(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify)));

        // Tests substitute a resolver for isolated Windows profiles. There is no
        // directory override in the installation marker or the user's settings.
        internal static Func<string> CurrentUserDirectory { get; set; } = () => WindowsProfileDirectory.Value;

        internal static string ResolveUserDirectory(string documents, string profile)
        {
            // Through 2.9.1 the player used <profile>\Documents
            // regardless of folder redirection. Only consider this user's old
            // location, and keep the account and settings together.
            string? legacy = !IsAbsoluteDirectory(profile) ? null :
                Path.GetFullPath(Path.Combine(profile, "Documents", "YTPlayer"));
            if (!IsAbsoluteDirectory(documents))
                return legacy ?? throw new DirectoryNotFoundException(L.T("Windows could not locate your Documents folder."));

            string current = Path.GetFullPath(Path.Combine(documents, "YTPlayer"));
            if (legacy != null && !string.Equals(current, legacy, StringComparison.OrdinalIgnoreCase) &&
                !HasProfile(current) && HasProfile(legacy))
                return legacy;

            return current;
        }

        // Path.IsPathFullyQualified is not available on .NET Framework. A
        // Windows drive root or UNC share excludes drive-relative paths.
        private static bool IsAbsoluteDirectory(string directory) =>
            !string.IsNullOrWhiteSpace(directory) && Path.GetPathRoot(directory)?.Length >= 3;

        private static bool HasProfile(string directory) =>
            File.Exists(Path.Combine(directory, ConfigName)) || File.Exists(Path.Combine(directory, AccountName));

        internal static bool IsProfileFile(string path)
        {
            string name = Path.GetFileName(path);
            return string.Equals(name, MarkerName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, ConfigName, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, AccountName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
