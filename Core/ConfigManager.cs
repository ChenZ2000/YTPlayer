using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YTPlayer.Models;
using YTPlayer.Models.Download;
using YTPlayer.Utils;

namespace YTPlayer.Core
{
    /// <summary>
    /// 配置管理器 - 负责配置文件的加载、保存和管理。
    /// 默认使用便携式目录；安装到当前 Windows 用户后，配置文件会切换到用户文档目录。
    /// </summary>
    public class ConfigManager
    {
        private static readonly object _lock = ApplicationStorage.SyncRoot;
        private static volatile ConfigManager? _instance;
        private readonly ConditionalWeakTable<ConfigModel, JObject> _snapshots = new ConditionalWeakTable<ConfigModel, JObject>();

        internal const int MaxSearchHistoryCount = 50;

        /// <summary>
        /// 获取程序所在目录
        /// </summary>
        private static string GetApplicationDirectory()
        {
            try
            {
                return PathHelper.ApplicationRootDirectory;
            }
            catch
            {
                return Directory.GetCurrentDirectory();
            }
        }

        /// <summary>
        /// 配置文件路径
        /// </summary>
        private static string ConfigFilePath => ApplicationStorage.ConfigFilePath;

        /// <summary>
        /// 配置目录路径
        /// </summary>
        private static string ConfigDirectory => ApplicationStorage.CurrentDataDirectory;

        /// <summary>
        /// 单例实例
        /// </summary>
        public static ConfigManager Instance
        {
            get
            {
                if (_instance == null)
                {
                    lock (_lock)
                    {
                        if (_instance == null)
                        {
                            _instance = new ConfigManager();
                        }
                    }
                }
                return _instance;
            }
        }

        /// <summary>
        /// 私有构造函数，确保单例模式
        /// </summary>
        private ConfigManager()
        {
            using var transaction = StorageTransaction.Enter();
            EnsureConfigDirectoryExists();
            MigrateLegacyConfigFileIfNeeded();
        }

        /// <summary>
        /// 确保配置目录存在
        /// </summary>
        private void EnsureConfigDirectoryExists()
        {
            string directory = ConfigDirectory;
            try
            {
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(L.F($"Could not create the settings folder “{directory}”.\r\n{ex.Message}"), ex);
            }
        }

        private void MigrateLegacyConfigFileIfNeeded()
        {
            try
            {
                if (File.Exists(ConfigFilePath))
                {
                    return;
                }

                if (ApplicationStorage.IsCurrentUserInstalled || !IsDevelopmentBuildDirectory(ConfigDirectory))
                {
                    return;
                }

                string projectRoot = Path.GetFullPath(Path.Combine(ConfigDirectory, "..", ".."));
                if (!File.Exists(Path.Combine(projectRoot, "YTPlayer.csproj")))
                {
                    return;
                }
                string legacyPath = Path.Combine(projectRoot, "config.json");
                if (!File.Exists(legacyPath))
                {
                    return;
                }

                StorageTransaction.WriteBytes(ConfigFilePath, File.ReadAllBytes(legacyPath));
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] legacy config.json 已复制到程序目录: {ConfigFilePath}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] 迁移 legacy config.json 失败: {ex.Message}");
            }
        }

        private static bool IsDevelopmentBuildDirectory(string directory)
        {
            if (string.IsNullOrEmpty(directory))
            {
                return false;
            }

            string normalized = directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return normalized.EndsWith(@"bin\Debug", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(@"bin\Release", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(@"bin/Debug", StringComparison.OrdinalIgnoreCase) ||
                   normalized.EndsWith(@"bin/Release", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 获取默认下载路径（相对路径：程序目录的 Downloads 文件夹）
        /// </summary>
        /// <returns>默认下载路径（相对路径）</returns>
        public static string GetDefaultDownloadPath()
        {
            // 返回相对路径：程序目录的 Downloads 文件夹
            return Path.Combine(".", "Downloads");
        }

        /// <summary>
        /// 获取下载目录的完整路径（将相对路径转换为绝对路径）
        /// </summary>
        /// <param name="downloadDirectory">下载目录（可能是相对路径或绝对路径）</param>
        /// <returns>绝对路径</returns>
        public static string GetFullDownloadPath(string downloadDirectory)
        {
            if (string.IsNullOrWhiteSpace(downloadDirectory))
            {
                downloadDirectory = GetDefaultDownloadPath();
            }

            // 如果是相对路径，转换为基于程序目录的绝对路径
            if (!Path.IsPathRooted(downloadDirectory))
            {
                downloadDirectory = Path.Combine(GetApplicationDirectory(), downloadDirectory);
            }

            return Path.GetFullPath(downloadDirectory);
        }

        /// <summary>
        /// 从文件加载配置
        /// </summary>
        /// <returns>配置对象</returns>
        public ConfigModel Load()
        {
            lock (_lock)
            {
                using var transaction = StorageTransaction.Enter();
                EnsureConfigDirectoryExists();
                if (!File.Exists(ConfigFilePath))
                {
                    var initial = CreateDefaultConfig();
                    Persist(initial, new JObject(), null);
                    return initial;
                }

                JObject disk;
                ConfigModel config;
                try
                {
                    disk = StorageTransaction.ReadObject(ConfigFilePath);
                    var follow = disk.GetValue(nameof(ConfigModel.FocusFollowPlayback), StringComparison.OrdinalIgnoreCase);
                    bool repairFollow = follow?.Type != JTokenType.Boolean;
                    if (repairFollow) follow?.Parent?.Remove();
                    // A model initializer supplies the display language when absent.
                    // Persist it once even if all other settings are already valid.
                    var language = disk.GetValue(nameof(ConfigModel.UiLanguage), StringComparison.OrdinalIgnoreCase);
                    bool missingLanguage = language?.Type != JTokenType.String;
                    if (missingLanguage) language?.Parent?.Remove();
                    var source = NormalizeLyricOutput(disk);
                    config = source.ToObject<ConfigModel>() ?? throw new JsonReaderException(L.T("Settings are empty."));
                    if (ValidateAndFixConfig(config) || repairFollow || missingLanguage || !ReferenceEquals(source, disk))
                        Persist(config, disk, null);
                    else
                        _snapshots.Add(config, JObject.FromObject(config));
                    return config;
                }
                catch (JsonException ex)
                {
                    // Do not replace a potentially recoverable file on I/O or lock failures.
                    StorageTransaction.BackupCorruptedFile(ConfigFilePath);
                    var initial = CreateDefaultConfig();
                    Persist(initial, new JObject(), null);
                    throw new InvalidOperationException(L.T("The settings file was damaged. Default settings have been created."), ex);
                }
            }
        }

        // Older builds stored two booleans. Preserve an explicit opt-out and
        // prefer the desktop if both were set. Never infer global speech from
        // an invalid new value or reset unrelated settings on a parse error.
        private static JObject NormalizeLyricOutput(JObject disk)
        {
            const string key = nameof(ConfigModel.LyricOutputMode);
            var stored = disk.GetValue(key, StringComparison.OrdinalIgnoreCase);
            var desktop = disk.GetValue("DesktopLyricsEnabled", StringComparison.OrdinalIgnoreCase);
            var reading = disk.GetValue("LyricsReadingEnabled", StringComparison.OrdinalIgnoreCase);
            LyricOutputMode mode = LyricOutputMode.InApp;
            if (stored == null)
            {
                if (desktop?.Type == JTokenType.Boolean && (bool)desktop) mode = LyricOutputMode.Desktop;
                else if (reading?.Type == JTokenType.Boolean && !(bool)reading) mode = LyricOutputMode.Off;
            }
            else if (stored.Type == JTokenType.String && Enum.TryParse<LyricOutputMode>((string?)stored, true, out var value)
                && Enum.IsDefined(value) && value.ToString().Equals((string?)stored, StringComparison.OrdinalIgnoreCase))
            {
                if (desktop == null && reading == null && (string?)disk[key] == value.ToString()) return disk;
                mode = value;
            }

            var normalized = (JObject)disk.DeepClone();
            normalized.Property(key, StringComparison.OrdinalIgnoreCase)?.Remove();
            normalized[key] = mode.ToString();
            return normalized;
        }

        public void Save(ConfigModel config)
        {
            ArgumentNullException.ThrowIfNull(config);
            lock (_lock)
            {
                using var transaction = StorageTransaction.Enter();
                EnsureConfigDirectoryExists();
                bool exists = File.Exists(ConfigFilePath);
                var disk = exists ? StorageTransaction.ReadObject(ConfigFilePath) : new JObject();
                _snapshots.TryGetValue(config, out JObject? baseline);
                Persist(config, disk, exists ? baseline : null);
            }
        }

        private void Persist(ConfigModel config, JObject disk, JObject? baseline)
        {
            ValidateAndFixConfig(config);
            var local = JObject.FromObject(config);
            // Position, queue and source form one resume point. Likewise a window
            // rectangle must not combine dimensions from different instances.
            var merged = StorageTransaction.Merge(disk, baseline, local, "LastPlaying", "Window", "DesktopLyricsBounds");
            merged.Property("LyricsReadingEnabled", StringComparison.OrdinalIgnoreCase)?.Remove();
            merged.Property("DesktopLyricsEnabled", StringComparison.OrdinalIgnoreCase)?.Remove();
            const string history = nameof(ConfigModel.SearchHistory);
            if (baseline?[history] is JArray before && disk[history] is JArray latest &&
                !JToken.DeepEquals(before, local[history]) && !JToken.DeepEquals(before, latest))
            {
                var entries = MergeHistory(before, config.SearchHistory, latest);
                config.SearchHistory = entries;
                merged[history] = local[history] = JArray.FromObject(entries);
            }
            if (!JToken.DeepEquals(merged, disk))
                StorageTransaction.WriteJson(ConfigFilePath, merged);
            _snapshots.AddOrUpdate(config, local);
        }

        private static List<string> MergeHistory(JArray before, List<string> local, JArray latest)
        {
            if (local.Count == 0) return new List<string>();
            var comparer = StringComparer.OrdinalIgnoreCase;
            // Search moves a keyword to the front. Only replay that new prefix:
            // copying a stale suffix would undo a clear from another instance.
            var old = before.Values<string>().OfType<string>().ToList();
            int suffix = local.Count;
            for (int i = old.Count - 1; i >= 0 && suffix > 0; i--)
                if (comparer.Equals(old[i], local[suffix - 1])) suffix--;
            var removed = old.Except(local, comparer).ToHashSet(comparer);
            return local.Take(suffix).Concat(latest.Values<string>().OfType<string>().Where(s => !removed.Contains(s)))
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(comparer).Take(MaxSearchHistoryCount).ToList();
        }

        /// <summary>
        /// 创建默认配置（参考 Python 版本 Netease-music.py:2505-2525）
        /// </summary>
        /// <returns>默认配置对象</returns>
        public ConfigModel CreateDefaultConfig()
        {
            var config = new ConfigModel
            {
                // 基础设置
                Volume = 0.5,
                PlaybackOrder = "顺序播放",
                DefaultQuality = "超清母带",

                // 搜索历史
                SearchHistory = new List<string>(),

                // 下载设置
                DownloadDirectory = GetDefaultDownloadPath(),
                OutputDevice = AudioOutputDeviceInfo.WindowsDefaultId,

                // 听歌识曲
                RecognitionInputDeviceId = AudioInputDeviceInfo.WindowsDefaultId,
                RecognitionAutoCloseDialog = true,
                // 识曲后端：默认指向公开可用的 api-enhanced 部署
                RecognitionApiBaseUrl = "http://159.75.21.45:5000",

                // Note: Account-related fields (Cookies, MusicU, CsrfToken, MusicA, etc.) are now managed by AccountState
                // Note: Device fingerprint fields are now managed by AccountState
                // Note: Window configuration fields are optional and populated on demand

                // UI 和交互
                FollowCursor = true,
                FocusFollowPlayback = true,
                SeekMinIntervalMs = 30,
                SequenceNumberHidden = false,
                CommentSequenceNumberHidden = false,
                TransferListSequenceNumberHidden = false,
                BatchDownloadDialogSequenceNumberHidden = false,
                ControlBarHidden = false,

                // 其他设置
                LastPlayingSongId = string.Empty,
                LastPlayingSource = string.Empty,
                LastPlayingSongName = string.Empty,
                LastPlayingDuration = 0,
                LastPlayingQueue = new List<string>(),
                LastPlayingQueueIndex = -1,
                LastPlayingSourceIndex = -1,
                LyricsFontSize = 12
            };
            _snapshots.Add(config, JObject.FromObject(config));
            return config;
        }

        /// <summary>
        /// 验证和修复配置（参考 Python 版本的默认值设置逻辑）
        /// </summary>
        /// <param name="config">配置对象</param>
        private bool ValidateAndFixConfig(ConfigModel config)
        {
            if (config == null)
            {
                throw new ArgumentNullException(nameof(config));
            }

            bool changed = false;

            if (string.IsNullOrWhiteSpace(config.UiLanguage))
            {
                config.UiLanguage = L.SystemLanguage;
                changed = true;
            }

            if (!Enum.IsDefined(config.LyricOutputMode))
            {
                config.LyricOutputMode = LyricOutputMode.InApp;
                changed = true;
            }

            // 验证音量范围（0-1）
            if (config.Volume < 0 || config.Volume > 1)
            {
                config.Volume = 0.5;
                changed = true;
            }

            // 验证播放顺序
            var validPlaybackOrders = new[] { "顺序播放", "列表循环", "单曲循环", "随机播放" };
            if (string.IsNullOrWhiteSpace(config.PlaybackOrder) ||
                !System.Array.Exists(validPlaybackOrders, x => x == config.PlaybackOrder))
            {
                config.PlaybackOrder = "顺序播放";
                changed = true;
            }

            // 验证默认音质（使用完整名称，与 NeteaseApiClient.QualityMap 保持一致）
            var validQualities = new[] { "标准音质", "极高音质", "无损音质", "Hi-Res音质", "高清环绕声", "沉浸环绕声", "超清母带" };
            if (string.IsNullOrWhiteSpace(config.DefaultQuality) ||
                !System.Array.Exists(validQualities, x => x == config.DefaultQuality))
            {
                config.DefaultQuality = "超清母带";
                changed = true;
            }

            // 验证搜索历史
            if (config.SearchHistory == null)
            {
                config.SearchHistory = new List<string>();
                changed = true;
            }
            else
            {
                List<string> cleanedHistory = new List<string>(config.SearchHistory.Count);
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string item in config.SearchHistory)
                {
                    if (string.IsNullOrWhiteSpace(item))
                    {
                        continue;
                    }

                    string trimmed = item.Trim();
                    if (!seen.Add(trimmed))
                    {
                        continue;
                    }

                    cleanedHistory.Add(trimmed);
                    if (cleanedHistory.Count >= MaxSearchHistoryCount)
                    {
                        break;
                    }
                }

                if (cleanedHistory.Count != config.SearchHistory.Count ||
                    !config.SearchHistory.SequenceEqual(cleanedHistory, StringComparer.OrdinalIgnoreCase))
                {
                    config.SearchHistory = cleanedHistory;
                    changed = true;
                }
            }

            var parts = DownloadNamePart.Normalize(config.DownloadNameParts);
            if (config.DownloadNameParts == null || config.DownloadNameParts.Any(p => p == null) ||
                !config.DownloadNameParts.Select(p => (p.Key, p.Enabled)).SequenceEqual(parts.Select(p => (p.Key, p.Enabled))))
            {
                config.DownloadNameParts = parts;
                changed = true;
            }

            // 验证下载目录路径（仅在为空时设置默认值，不要重置已有配置）
            if (string.IsNullOrWhiteSpace(config.DownloadDirectory))
            {
                config.DownloadDirectory = GetDefaultDownloadPath();
                changed = true;
            }

            // 下载或主动打开目录时才创建，加载配置不应产生空目录。

            // Note: Cookies and LoginVipType are now managed by AccountState, not ConfigModel
            // Note: Device fingerprint fields (DeviceId, SDeviceId, etc.) are now managed by AccountState
            // Note: NmtId, NtesNuid, WnmCid, MusicA, AntiCheatToken are managed by AccountState

            if (string.IsNullOrWhiteSpace(config.OutputDevice))
            {
                config.OutputDevice = AudioOutputDeviceInfo.WindowsDefaultId;
                changed = true;
            }

            // 验证听歌识曲相关配置
            if (string.IsNullOrWhiteSpace(config.RecognitionInputDeviceId))
            {
                config.RecognitionInputDeviceId = AudioInputDeviceInfo.WindowsDefaultId;
                changed = true;
            }

            // RecognitionAutoCloseDialog 为 bool，无需额外验证

            if (string.IsNullOrWhiteSpace(config.RecognitionApiBaseUrl))
            {
                config.RecognitionApiBaseUrl = "http://159.75.21.45:5000";
                changed = true;
            }
            else
            {
                var trimmed = config.RecognitionApiBaseUrl.Trim();
                Uri? parsed;
                bool isValid = Uri.TryCreate(trimmed, UriKind.Absolute, out parsed) &&
                               parsed != null &&
                               (parsed.Scheme == Uri.UriSchemeHttp || parsed.Scheme == Uri.UriSchemeHttps);
                bool isLoopback = isValid && parsed != null &&
                                  (parsed.IsLoopback || parsed.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

                if (!isValid || isLoopback)
                {
                    // 防止默认写死到本地端口导致连接被拒绝
                    config.RecognitionApiBaseUrl = "http://159.75.21.45:5000";
                    changed = true;
                }
                else if (!string.Equals(trimmed, config.RecognitionApiBaseUrl, StringComparison.Ordinal))
                {
                    config.RecognitionApiBaseUrl = trimmed;
                    changed = true;
                }
            }

            // 验证上次播放队列
            if (config.LastPlayingQueue == null)
            {
                config.LastPlayingQueue = new List<string>();
                changed = true;
            }
            else
            {
                var cleanedQueue = new List<string>(config.LastPlayingQueue.Count);
                foreach (string id in config.LastPlayingQueue)
                {
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        continue;
                    }
                    string trimmed = id.Trim();
                    cleanedQueue.Add(trimmed);
                }
                if (!config.LastPlayingQueue.SequenceEqual(cleanedQueue, StringComparer.OrdinalIgnoreCase))
                {
                    config.LastPlayingQueue = cleanedQueue;
                    changed = true;
                }
            }

            if (config.LastPlayingQueueIndex >= config.LastPlayingQueue.Count)
            {
                config.LastPlayingQueueIndex = (config.LastPlayingQueue.Count > 0) ? 0 : -1;
                changed = true;
            }
            if (config.LastPlayingQueueIndex < -1)
            {
                config.LastPlayingQueueIndex = -1;
                changed = true;
            }


            if (config.LastPlayingSourceIndex < -1)
            {
                config.LastPlayingSourceIndex = -1;
                changed = true;
            }

            if (config.LastPlayingDuration < 0)
            {
                config.LastPlayingDuration = 0;
                changed = true;
            }

            if (config.LastPlayingSource == null)
            {
                config.LastPlayingSource = string.Empty;
                changed = true;
            }

            if (config.LastPlayingSongName == null)
            {
                config.LastPlayingSongName = string.Empty;
                changed = true;
            }

            // 验证跳转间隔
            if (config.SeekMinIntervalMs < 0 || config.SeekMinIntervalMs > 1000)
            {
                config.SeekMinIntervalMs = 30;
                changed = true;
            }

            // Note: Window configuration fields are optional; keep defaults when absent

            // 验证歌词字体大小
            if (config.LyricsFontSize < 8 || config.LyricsFontSize > 32)
            {
                config.LyricsFontSize = 12;
                changed = true;
            }

            // 验证窗口布局
            if (config.WindowWidth.HasValue && config.WindowWidth.Value <= 0)
            {
                config.WindowWidth = null;
                changed = true;
            }
            if (config.WindowHeight.HasValue && config.WindowHeight.Value <= 0)
            {
                config.WindowHeight = null;
                changed = true;
            }
            if (config.WindowX.HasValue && !config.WindowWidth.HasValue)
            {
                config.WindowX = null;
                changed = true;
            }
            if (config.WindowY.HasValue && !config.WindowHeight.HasValue)
            {
                config.WindowY = null;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(config.WindowState))
            {
                string state = config.WindowState.Trim();
                if (!string.Equals(state, "Normal", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(state, "Maximized", StringComparison.OrdinalIgnoreCase))
                {
                    config.WindowState = null;
                    changed = true;
                }
                else if (!string.Equals(state, config.WindowState, StringComparison.Ordinal))
                {
                    config.WindowState = state;
                    changed = true;
                }
            }

            return changed;
        }

        /// <summary>
        /// 重置为默认配置
        /// </summary>
        /// <returns>默认配置对象</returns>
        public ConfigModel Reset()
        {
            lock (_lock)
            {
                var defaultConfig = CreateDefaultConfig();
                using var transaction = StorageTransaction.Enter();
                EnsureConfigDirectoryExists();
                Persist(defaultConfig, new JObject(), null);
                return defaultConfig;
            }
        }

        /// <summary>
        /// 获取配置文件路径
        /// </summary>
        /// <returns>配置文件完整路径</returns>
        public string GetConfigFilePath()
        {
            return ConfigFilePath;
        }

        /// <summary>
        /// 检查配置文件是否存在
        /// </summary>
        /// <returns>配置文件是否存在</returns>
        public bool ConfigFileExists()
        {
            return File.Exists(ConfigFilePath);
        }
    }
}
