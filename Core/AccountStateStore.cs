using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using YTPlayer.Models;
using YTPlayer.Models.Auth;

namespace YTPlayer.Core
{
    /// <summary>
    /// 负责 account.json 的读写，统一管理登录状态和会话数据。
    /// account.json 包含：登录状态、用户信息、Cookie、设备指纹等。
    /// 用户可手动修改 IsLoggedIn 字段来测试不同登录状态。
    /// </summary>
    public class AccountStateStore
    {
        private static readonly object _storageLock = ApplicationStorage.SyncRoot;

        private static string AccountFilePath => ApplicationStorage.AccountFilePath;

        private static readonly ConditionalWeakTable<AccountState, JObject> Snapshots = new ConditionalWeakTable<AccountState, JObject>();

        internal static void InheritSnapshot(AccountState? original, AccountState replacement)
        {
            if (original != null && Snapshots.TryGetValue(original, out var snapshot))
                Snapshots.AddOrUpdate(replacement, snapshot);
        }

        internal static AccountState Track(AccountState state)
        {
            Snapshots.AddOrUpdate(state, JObject.FromObject(state));
            return state;
        }

        /// <summary>
        /// 加载 account.json。
        /// 如果文件不存在或读取失败，返回未登录状态。
        /// 如果 IsLoggedIn=false，程序将忽略其他账号数据，以未登录模式运行。
        /// </summary>
        public AccountState Load()
        {
            lock (_storageLock)
            {
                try
                {
                    using var transaction = StorageTransaction.Enter();
                    string accountFilePath = AccountFilePath;
                    if (!File.Exists(accountFilePath))
                    {
                        System.Diagnostics.Debug.WriteLine("[AccountStateStore] account.json 不存在，返回未登录状态");
                        return Track(CreateEmptyState());
                    }

                    string json = File.ReadAllText(accountFilePath);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        System.Diagnostics.Debug.WriteLine("[AccountStateStore] account.json 为空，返回未登录状态");
                        return Track(CreateEmptyState());
                    }

                    var state = JsonConvert.DeserializeObject<AccountState>(json);
                    if (state == null)
                    {
                        System.Diagnostics.Debug.WriteLine("[AccountStateStore] account.json 反序列化失败，返回未登录状态");
                        return Track(CreateEmptyState());
                    }

                    // 确保集合不为空
                    state.Cookies = state.Cookies ?? new List<CookieItem>();
                    state.SongLyricLanguagePreferences = state.SongLyricLanguagePreferences ??
                                                        new Dictionary<string, SongLyricLanguagePreference>(StringComparer.OrdinalIgnoreCase);
                    NormalizeSongLyricLanguagePreferences(state);

                    // 如果 IsLoggedIn=false，清空敏感数据（允许用户手动设置此标志来测试）
                    if (!state.IsLoggedIn)
                    {
                        System.Diagnostics.Debug.WriteLine("[AccountStateStore] IsLoggedIn=false，忽略账号数据");
                        // 保留设备指纹，但清空用户和认证信息
                        state.UserId = null;
                        state.Nickname = null;
                        state.AvatarUrl = null;
                        state.VipType = 0;
                        state.AccountDetail = null;
                        state.Cookie = null;
                        state.MusicU = null;
                        state.CsrfToken = null;
                        state.Cookies.Clear();
                        state.SongLyricLanguagePreferences.Clear();
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine("[AccountStateStore] 加载登录状态成功");
                    }

                    return Track(state);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[AccountStateStore] 读取 account.json 失败: {ex.Message}");
                    return Track(CreateEmptyState());
                }
            }
        }

        /// <summary>
        /// Persist changes without restoring another instance's stale login or
        /// replacing its per-song choices. A session transition is indivisible.
        /// </summary>
        public void Save(AccountState state)
        {
            ArgumentNullException.ThrowIfNull(state);
            lock (_storageLock)
            {
                using var transaction = StorageTransaction.Enter();
                Directory.CreateDirectory(ApplicationStorage.CurrentDataDirectory);
                JObject disk;
                try
                {
                    disk = File.Exists(AccountFilePath) ? StorageTransaction.ReadObject(AccountFilePath) : new JObject();
                }
                catch (JsonException)
                {
                    StorageTransaction.BackupCorruptedFile(AccountFilePath);
                    disk = new JObject();
                }
                Snapshots.TryGetValue(state, out JObject? baseline);
                state.Cookies ??= new List<CookieItem>();
                NormalizeSongLyricLanguagePreferences(state);
                var local = JObject.FromObject(state);
                if (baseline != null && !SameSession(baseline, disk))
                {
                    // Background token refresh, metadata or lyric writes from a
                    // superseded instance must not log an old account back in.
                    if (!state.IsLoggedIn || string.IsNullOrEmpty(state.MusicU) ||
                        string.Equals(state.MusicU, baseline.Value<string>(nameof(state.MusicU)), StringComparison.Ordinal))
                        return;
                }

                if (baseline != null && state.IsLoggedIn && baseline.Value<string>(nameof(state.UserId)) is string oldUser &&
                    !string.IsNullOrEmpty(state.UserId) && oldUser != state.UserId)
                {
                    state.SongLyricLanguagePreferences.Clear();
                    local = JObject.FromObject(state);
                }
                bool sameSession = disk.HasValues && baseline != null && SameSession(baseline, local) && SameSession(baseline, disk);
                var merged = StorageTransaction.Merge(disk, sameSession ? baseline : null, local, "AntiCheatToken");
                if (sameSession)
                {
                    const string prefs = nameof(AccountState.SongLyricLanguagePreferences);
                    if (baseline![prefs] is JObject before && local[prefs] is JObject current && disk[prefs] is JObject latest)
                    {
                        var choices = StorageTransaction.Merge(latest, before, current);
                        foreach (var entry in before.Properties())
                            if (!current.ContainsKey(entry.Name)) choices.Remove(entry.Name);
                        merged[prefs] = choices;
                    }
                }
                if (!JToken.DeepEquals(merged, disk))
                {
                    state.LastUpdated = DateTimeOffset.UtcNow;
                    merged[nameof(state.LastUpdated)] = local[nameof(state.LastUpdated)] = state.LastUpdated;
                    StorageTransaction.WriteJson(AccountFilePath, merged);
                }
                Snapshots.AddOrUpdate(state, local);
            }
        }

        private static bool SameSession(JObject a, JObject b)
        {
            bool loggedIn = a.Value<bool?>(nameof(AccountState.IsLoggedIn)) == true;
            if (loggedIn != (b.Value<bool?>(nameof(AccountState.IsLoggedIn)) == true)) return false;
            if (!loggedIn) return true;
            return a.Value<string>(nameof(AccountState.UserId)) == b.Value<string>(nameof(AccountState.UserId))
                && a.Value<string>(nameof(AccountState.MusicU)) == b.Value<string>(nameof(AccountState.MusicU));
        }

        public void Clear() => Clear(null);

        internal bool Clear(AccountState? expected)
        {
            lock (_storageLock)
            {
                using var transaction = StorageTransaction.Enter();
                var state = Load();
                if (expected != null && Snapshots.TryGetValue(expected, out var original) &&
                    !SameSession(original, JObject.FromObject(state))) return false;
                state.IsLoggedIn = false;
                state.UserId = null;
                state.Nickname = null;
                state.AvatarUrl = null;
                state.VipType = 0;
                state.AccountDetail = null;
                state.Cookie = null;
                state.MusicU = null;
                state.CsrfToken = null;
                state.Cookies.Clear();
                state.SongLyricLanguagePreferences.Clear();
                Save(state);
                return true;
            }
        }

        /// <summary>检查登录状态文件是否存在。</summary>
        public bool Exists()
        {
            lock (_storageLock)
            {
                return File.Exists(AccountFilePath);
            }
        }

        /// <summary>
        /// 获取 account.json 文件路径
        /// </summary>
        public string GetFilePath()
        {
            return AccountFilePath;
        }

        /// <summary>
        /// 创建空的登录状态（未登录）
        /// </summary>
        private static AccountState CreateEmptyState()
        {
            return new AccountState
            {
                IsLoggedIn = false,
                Cookies = new List<CookieItem>(),
                SongLyricLanguagePreferences = new Dictionary<string, SongLyricLanguagePreference>(StringComparer.OrdinalIgnoreCase)
            };
        }

        private static void NormalizeSongLyricLanguagePreferences(AccountState state)
        {
            if (state == null)
            {
                return;
            }

            state.SongLyricLanguagePreferences ??=
                new Dictionary<string, SongLyricLanguagePreference>(StringComparer.OrdinalIgnoreCase);

            if (state.SongLyricLanguagePreferences.Count == 0)
            {
                return;
            }

            var normalized = new Dictionary<string, SongLyricLanguagePreference>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in state.SongLyricLanguagePreferences)
            {
                string songId = pair.Key?.Trim() ?? string.Empty;
                var preference = pair.Value;
                if (string.IsNullOrWhiteSpace(songId) || preference == null)
                {
                    continue;
                }

                var selectedKeys = (preference.SelectedLanguageKeys ?? new List<string>())
                    .Where(key => !string.IsNullOrWhiteSpace(key))
                    .Select(key => key.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (selectedKeys.Count == 0)
                {
                    continue;
                }

                normalized[songId] = new SongLyricLanguagePreference
                {
                    SongId = songId,
                    SelectedLanguageKeys = selectedKeys
                };
            }

            state.SongLyricLanguagePreferences = normalized;
        }
    }
}
