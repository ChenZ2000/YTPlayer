using System.IO;

namespace YTPlayer.Update
{
    internal static class UpdaterPayload
    {
        private const string Executable = "YTPlayer.Updater.exe";
        private const string JsonAssembly = "Newtonsoft.Json.dll";

        // Run outside the installation so the updater can replace its own files.
        // Never copy the whole libs directory: it can contain logs and profile data.
        internal static string? Stage(string installRoot, string session)
        {
            string libs = Path.Combine(installRoot, "libs");
            string current = Path.Combine(libs, Executable);
            string legacy = Path.Combine(installRoot, Executable);
            string source = File.Exists(current) ? current : legacy;
            if (!File.Exists(source)) return null;

            // Older distributions stored the config either beside the root
            // executable or in libs. Prefer the executable's own configuration.
            string config = source + ".config";
            if (!File.Exists(config)) config = (source == current ? legacy : current) + ".config";

            string json = Path.Combine(libs, "updater", JsonAssembly);
            if (!File.Exists(json)) json = Path.Combine(libs, JsonAssembly);
            if (!File.Exists(json)) json = Path.Combine(installRoot, JsonAssembly);

            string executable = Path.Combine(session, Executable);
            Directory.CreateDirectory(session);
            File.Copy(source, executable);
            File.Copy(config, executable + ".config");
            File.Copy(json, Path.Combine(session, JsonAssembly));
            return executable;
        }
    }
}
