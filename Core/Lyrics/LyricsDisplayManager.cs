using System;

namespace YTPlayer.Core.Lyrics
{
    /// <summary>
    /// 歌词实时推送管理器
    /// 精确同步播放进度，推送歌词更新事件
    /// </summary>
    public sealed class LyricsDisplayManager : IDisposable
    {
        private readonly LyricsCacheManager _cacheManager;
        private readonly object _lock = new object();

        private bool _disposed;

        // 上次推送的歌词行，用于检测变化
        private EnhancedLyricLine? _lastLine;
        private LyricWord? _lastWord;

        /// <summary>
        /// 歌词更新事件（在检测到歌词变化时触发）
        /// </summary>
        public event EventHandler<LyricUpdateEventArgs>? LyricUpdated;

        /// <summary>
        /// 显示模式
        /// </summary>
        public LyricDisplayMode DisplayMode { get; set; } = LyricDisplayMode.OriginalWithTranslation;

        public LyricsDisplayManager(LyricsCacheManager cacheManager)
        {
            _cacheManager = cacheManager ?? throw new ArgumentNullException(nameof(cacheManager));
        }

        /// <summary>
        /// 加载新的歌词数据
        /// </summary>
        public void LoadLyrics(LyricsData? lyricsData)
        {
            lock (_lock)
            {
                _cacheManager.LoadLyrics(lyricsData);
                _lastLine = null;
                _lastWord = null;

                // 触发清空事件
                if (lyricsData == null || lyricsData.IsEmpty)
                {
                    LyricUpdated?.Invoke(this, new LyricUpdateEventArgs(null, null, TimeSpan.Zero, true));
                }
            }
        }

        /// <summary>
        /// 清空歌词
        /// </summary>
        public void Clear()
        {
            lock (_lock)
            {
                _cacheManager.Clear();
                _lastLine = null;
                _lastWord = null;
                LyricUpdated?.Invoke(this, new LyricUpdateEventArgs(null, null, TimeSpan.Zero, true));
            }
        }

        /// <summary>
        /// 更新播放位置并推送歌词（同步调用，由播放进度监控调用）
        /// </summary>
        public void UpdatePosition(TimeSpan position) => PublishPosition(position, force: false);

        /// <summary>Publish only the destination, including an empty frame before the first line.</summary>
        public void ForceUpdate(TimeSpan position) => PublishPosition(position, force: true);

        private void PublishPosition(TimeSpan position, bool force)
        {
            LyricUpdateEventArgs? lineEvent = null;
            LyricUpdateEventArgs? wordEvent = null;
            lock (_lock)
            {
                if (_disposed || !_cacheManager.HasLyrics) return;
                var line = _cacheManager.GetCurrentLine(position, out bool changed);
                if (force || changed || !ReferenceEquals(line, _lastLine))
                {
                    _lastLine = line;
                    _lastWord = null;
                    lineEvent = new LyricUpdateEventArgs(line, null, position, true);
                }
                if (line?.HasWordTimings == true)
                {
                    var word = _cacheManager.GetCurrentWord(position, line);
                    if (!ReferenceEquals(word, _lastWord))
                    {
                        _lastWord = word;
                        wordEvent = new LyricUpdateEventArgs(line, word, position, false);
                    }
                }
            }

            if (lineEvent != null) LyricUpdated?.Invoke(this, lineEvent);
            if (wordEvent != null) LyricUpdated?.Invoke(this, wordEvent);
        }

        /// <summary>根据当前选择的歌词语言生成显示文本。</summary>

        public string GetFormattedLyricText(EnhancedLyricLine? line)
        {
            if (line == null)
            {
                return L.T("No lyrics available");
            }

            var selectedKeys = _cacheManager.CurrentLyrics?.SelectedLanguageKeys;
            var languageTexts = LyricLanguagePipeline.GetOrderedLineTexts(line, selectedKeys);
            if (languageTexts.Count > 0)
            {
                return string.Join(" | ", languageTexts);
            }

            var parts = new System.Collections.Generic.List<string>();

            switch (DisplayMode)
            {
                case LyricDisplayMode.OriginalOnly:
                    return line.Text ?? string.Empty;

                case LyricDisplayMode.OriginalWithTranslation:
                    string originalText = line.Text ?? string.Empty;
                    parts.Add(originalText);
                    var translation = line.Translation;
                    if (!string.IsNullOrWhiteSpace(translation))
                    {
                        parts.Add(translation!);
                    }
                    break;

                case LyricDisplayMode.OriginalWithRoma:
                    var roma = line.RomaLyric;
                    if (!string.IsNullOrWhiteSpace(roma))
                    {
                        parts.Add(roma!);
                    }
                    parts.Add(line.Text ?? string.Empty);
                    break;

                case LyricDisplayMode.All:
                    var romaLyric = line.RomaLyric;
                    if (!string.IsNullOrWhiteSpace(romaLyric))
                    {
                        parts.Add(romaLyric!);
                    }
                    parts.Add(line.Text ?? string.Empty);
                    var translated = line.Translation;
                    if (!string.IsNullOrWhiteSpace(translated))
                    {
                        parts.Add(translated!);
                    }
                    break;
            }

            return string.Join(" | ", parts);
        }

        public System.Collections.Generic.List<string> GetSpeechSegments(EnhancedLyricLine? line)
        {
            var selectedKeys = _cacheManager.CurrentLyrics?.SelectedLanguageKeys;
            return LyricLanguagePipeline.GetOrderedLineTexts(line, selectedKeys);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }
    }
}
