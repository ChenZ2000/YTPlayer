using Newtonsoft.Json.Linq;
using YTPlayer.Core;
using YTPlayer.Models.Auth;
using YTPlayer.Utils;

internal static partial class Program
{
    private static void UserProfileTests()
    {
        string original = Root;
        var resolve = ProfilePaths.CurrentUserDirectory;
        string install = Directory.CreateDirectory(Path.Combine(original, "installed copy")).FullName;
        string user = Path.Combine(original, "当前用户");
        string documents = Path.Combine(original, "Redirected Documents");
        string redirected = Path.Combine(documents, "YTPlayer");
        string old = Path.Combine(user, "Documents", "YTPlayer");
        try
        {
            Check(ProfilePaths.ResolveUserDirectory(documents, user) == redirected,
                "use the Windows Documents known folder, including redirected Documents");
            Check(ProfilePaths.ResolveUserDirectory("", user) == old, "missing Documents falls back to this user's profile");
            Check(ProfilePaths.ResolveUserDirectory(documents, "") == redirected, "Documents does not require a profile fallback");
            Check(ProfilePaths.ResolveUserDirectory("relative", user) == old, "a relative folder cannot redirect settings to the working directory");
            try
            {
                ProfilePaths.ResolveUserDirectory("", "");
                throw new InvalidOperationException("no Windows profile was available");
            }
            catch (DirectoryNotFoundException)
            {
                Check(true, "do not silently start a portable profile when the Windows folders are unavailable");
            }
            Directory.CreateDirectory(old);
            File.WriteAllText(Path.Combine(old, "config.json"), "{}");
            Check(ProfilePaths.ResolveUserDirectory(documents, user) == old, "retain pre-redirection data of this user");
            Directory.CreateDirectory(redirected);
            File.WriteAllText(Path.Combine(redirected, "account.json"), "{}");
            Check(ProfilePaths.ResolveUserDirectory(documents, user) == redirected, "prefer the active Documents when both have data");
            File.Delete(Path.Combine(redirected, "account.json"));
            File.Delete(Path.Combine(old, "config.json"));

            Environment.SetEnvironmentVariable("YTPLAYER_ROOT", install);
            ProfilePaths.CurrentUserDirectory = () => ProfilePaths.ResolveUserDirectory(documents, user);
            ApplicationStorage.RefreshMode();
            Check(ApplicationStorage.CurrentUserDataDirectory == redirected, "use only this test's isolated profile");
            var config = Manager.Load();
            config.Volume = .38;
            config.UiLanguage = "zh-CN";
            Manager.Save(config);
            var store = new AccountStateStore();
            store.Save(new AccountState { IsLoggedIn = true, UserId = "current", DeviceId = "original" });
            var result = ApplicationStorageMigrator.MigrateTo(ApplicationStorageMode.CurrentUser);
            string marker = Path.Combine(install, "libs", "YTPlayer.storage.json");
            string legacy = Path.Combine(install, "YTPlayer.storage.json");
            void CheckMarker()
            {
                var data = JObject.Parse(File.ReadAllText(marker));
                Check(data.Count == 1 && (string?)data["Mode"] == "CurrentUser" && !File.Exists(legacy),
                    "install marker records only the mode, with no machine or user path");
            }
            void CheckProfile()
            {
                var current = Manager.Load();
                Check(current.Volume == .38 && current.UiLanguage == "zh-CN" && store.Load().UserId == "current" &&
                    Manager.GetConfigFilePath() == Path.Combine(redirected, "config.json") &&
                    store.GetFilePath() == Path.Combine(redirected, "account.json"),
                    "settings and account resolve together for the signed-in Windows user");
            }
            Check(result.TargetDirectory == redirected && !File.Exists(Path.Combine(install, "config.json")) &&
                !File.Exists(Path.Combine(install, "account.json")), "install moves only the two profile files");
            CheckMarker();
            CheckProfile();

            // Reproduce the startup failure without touching anyone's real profile.
            string blocked = Path.Combine(original, "not a directory");
            File.WriteAllText(blocked, "blocked");
            string stale = Path.Combine(blocked, "Documents", "YTPlayer");
            string other = Directory.CreateDirectory(Path.Combine(original, "other user", "Documents", "YTPlayer")).FullName;
            string otherConfig = Path.Combine(other, "config.json");
            string otherAccount = Path.Combine(other, "account.json");
            const string settings = "{\"UiLanguage\":\"en-US\",\"Volume\":0.83}";
            const string account = "{\"IsLoggedIn\":true,\"UserId\":\"foreign\"}";
            File.WriteAllText(otherConfig, settings);
            File.WriteAllText(otherAccount, account);
            foreach (string location in new[] { legacy, marker })
            foreach (JToken foreign in new JToken[] { stale, other, @"..\relative", new JArray("invalid") })
            {
                File.Delete(marker);
                File.WriteAllText(location, new JObject { ["Mode"] = "CurrentUser", ["UserDataDirectory"] = foreign }.ToString());
                CheckProfile();
                Manager.Save(Manager.Load());
                store.Save(store.Load());
                CheckMarker();
                Check(File.ReadAllText(otherConfig) == settings && File.ReadAllText(otherAccount) == account,
                    "an accessible foreign profile cannot be read, overwritten or migrated");
            }

            File.WriteAllText(marker, new JObject { ["Mode"] = "CurrentUser", ["UserDataDirectory"] = stale }.ToString());
            File.SetAttributes(marker, FileAttributes.ReadOnly);
            try
            {
                CheckProfile();
                Check((string?)JObject.Parse(File.ReadAllText(marker))["UserDataDirectory"] == stale,
                    "read-only marker can be ignored without modifying its attributes");
                try
                {
                    ApplicationStorageMigrator.MigrateTo(ApplicationStorageMode.Portable);
                    throw new InvalidOperationException("migration ignored a read-only mode marker");
                }
                catch (ApplicationStorageMigrationException ex)
                {
                    Check(!File.Exists(Path.Combine(install, "config.json")) && !File.Exists(Path.Combine(install, "account.json")),
                        "a failed return to portable mode cannot leave private files beside the launcher");
                    Check(ex.RollbackError == null && ApplicationStorage.IsCurrentUserInstalled,
                        "a read-only marker does not block migration rollback");
                    CheckProfile();
                }
            }
            finally { File.SetAttributes(marker, FileAttributes.Normal); }
            CheckProfile();
            CheckMarker();

            // Another process may lock the marker after the new files are in
            // place. Still restore any pre-existing portable data byte for byte.
            string portableConfig = Path.Combine(install, "config.json");
            File.WriteAllText(portableConfig, settings);
            FileStream? blocker = null;
            try
            {
                ApplicationStorageMigrator.MigrateTo(ApplicationStorageMode.Portable, stage =>
                {
                    if (stage == ApplicationStorageMigrationStage.FilesMigrated)
                        blocker = File.Open(marker, FileMode.Open, FileAccess.Read, FileShare.None);
                });
                throw new InvalidOperationException("migration ignored an exclusively locked marker");
            }
            catch (ApplicationStorageMigrationException ex)
            {
                Check(blocker != null && ex.RollbackError != null && File.ReadAllText(portableConfig) == settings &&
                    !File.Exists(Path.Combine(install, "account.json")), "one inaccessible snapshot cannot interrupt the remaining rollback");
            }
            finally { blocker?.Dispose(); }
            File.Delete(portableConfig);
            CheckProfile();

            File.WriteAllText(legacy, new JObject { ["Mode"] = "CurrentUser", ["UserDataDirectory"] = other }.ToString());
            File.WriteAllText(marker, new JObject
            {
                ["Mode"] = "CurrentUser", ["userDataDirectory"] = stale, ["FutureField"] = 7
            }.ToString());
            CheckProfile();
            var upgraded = JObject.Parse(File.ReadAllText(marker));
            Check(upgraded.Count == 2 && (int?)upgraded["FutureField"] == 7 && !File.Exists(legacy),
                "clean both marker locations and preserve unrelated fields from the active marker");

            ProfilePaths.CurrentUserDirectory = () => stale;
            try
            {
                Manager.Load();
                throw new InvalidOperationException("ignored a blocked current-user directory");
            }
            catch (InvalidOperationException ex) when (ex.InnerException is IOException cause)
            {
                Check(ex.Message.Contains(stale) && ex.Message.Contains(cause.Message) &&
                    !File.Exists(Path.Combine(install, "config.json")), "show the real Windows failure without changing storage mode");
            }

            // A second user can launch the very same installation without
            // inheriting the first user's identity, even with a stale marker.
            string second = Path.Combine(original, "another user", "Documents", "YTPlayer");
            File.WriteAllText(marker, new JObject { ["Mode"] = "CurrentUser", ["UserDataDirectory"] = redirected }.ToString());
            ProfilePaths.CurrentUserDirectory = () => second;
            Check(!store.Load().IsLoggedIn && Manager.Load().Volume == .5 && File.Exists(Path.Combine(second, "config.json")),
                "a new Windows user starts with their own profile");
            CheckMarker();
            ProfilePaths.CurrentUserDirectory = () => redirected;
            CheckProfile();
            ApplicationStorageMigrator.MigrateTo(ApplicationStorageMode.Portable);
            Check(!File.Exists(marker) && !File.Exists(legacy) && Manager.Load().Volume == .38 &&
                store.Load().UserId == "current" && store.GetFilePath() == Path.Combine(install, "account.json"),
                "returning to portable mode preserves only this user's settings and account");

            // Block marker publication after copying the data to exercise rollback.
            Directory.CreateDirectory(marker);
            try
            {
                ApplicationStorageMigrator.MigrateTo(ApplicationStorageMode.CurrentUser);
                throw new InvalidOperationException("migration ignored a blocked marker");
            }
            catch (ApplicationStorageMigrationException ex)
            {
                Check(ex.RollbackError == null && !ApplicationStorage.IsCurrentUserInstalled &&
                    !File.Exists(Path.Combine(redirected, "config.json")) && !File.Exists(Path.Combine(redirected, "account.json")) &&
                    Manager.Load().Volume == .38 && store.Load().UserId == "current", "failed migration restores the complete portable profile");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("YTPLAYER_ROOT", original);
            ProfilePaths.CurrentUserDirectory = resolve;
            ApplicationStorage.RefreshMode();
        }
    }
}
