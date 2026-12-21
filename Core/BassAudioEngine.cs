using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Core.Playback;
using YTPlayer.Core.Playback.Cache;
using YTPlayer.Core.Streaming;
using YTPlayer.Models;
using YTPlayer.Utils;

namespace YTPlayer.Core
{
    /// <summary>
    /// BASS 音频引擎的轻量封装，提供播放、暂停、跳转与缓存集成。
    /// </summary>
    public sealed class BassAudioEngine : IDisposable
    {
        #region BASS 常量与 P/Invoke

        private const uint DeviceFrequency = 44100;
        private const int BASS_DEVICE_STEREO = 0x8000;
        private const int BASS_DEVICE_ENABLED_FLAG = 0x1;
        private const int BASS_DEVICE_DEFAULT_FLAG = 0x2;

        private const int BASS_POS_BYTE = 0;
        private const int BASS_ATTRIB_VOL = 2;
        private const int BASS_CONFIG_BUFFER = 0;
        private const int BASS_CONFIG_UPDATEPERIOD = 1;

        private const int BASS_ACTIVE_STOPPED = 0;
        private const int BASS_ACTIVE_PLAYING = 1;
        private const int BASS_ACTIVE_STALLED = 2;
        private const int BASS_ACTIVE_PAUSED = 3;
        private const int BASS_ACTIVE_PAUSED_DEVICE = 4;

        private const int BASS_SYNC_END = 2;
        private const int BASS_SAMPLE_LOOP = 4;
        private const uint BASS_UNICODE = 0x80000000;  // UTF-16 flag for Unicode strings

        [DllImport("bass.dll")]
        private static extern bool BASS_Init(int device, uint freq, uint flags, IntPtr win, IntPtr clsid);

        [DllImport("bass.dll")]
        private static extern bool BASS_Free();

        [DllImport("bass.dll")]
        private static extern bool BASS_GetDeviceInfo(int device, out BASS_DEVICEINFO info);

        [DllImport("bass.dll")]
        private static extern bool BASS_SetDevice(int device);

        [DllImport("bass.dll")]
        private static extern int BASS_GetDevice();

        [DllImport("bass.dll", CharSet = CharSet.Unicode)]
        private static extern int BASS_PluginLoad(string file, uint flags);

        [DllImport("bass.dll")]
        private static extern bool BASS_SetConfig(int option, int value);

        [DllImport("bass.dll")]
        private static extern int BASS_ErrorGetCode();

        [DllImport("bass.dll")]
        private static extern bool BASS_StreamFree(int handle);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelPlay(int handle, bool restart);

        [DllImport("bass.dll")]
        private static extern int BASS_ChannelFlags(int handle, int flags, int mask);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelPause(int handle);

        [DllImport("bass.dll")]
        private static extern bool BASS_Start();

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelStop(int handle);

        [DllImport("bass.dll")]
        private static extern int BASS_ChannelIsActive(int handle);

        [DllImport("bass.dll")]
        private static extern long BASS_ChannelGetLength(int handle, int mode);

        [DllImport("bass.dll")]
        private static extern long BASS_ChannelGetPosition(int handle, int mode);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelSetPosition(int handle, long position, int mode);

        [DllImport("bass.dll")]
        private static extern double BASS_ChannelBytes2Seconds(int handle, long position);

        [DllImport("bass.dll")]
        private static extern long BASS_ChannelSeconds2Bytes(int handle, double seconds);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelSetAttribute(int handle, int attrib, float value);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelSlideAttribute(int handle, int attrib, float value, int time);

        [DllImport("bass.dll")]
        private static extern int BASS_ChannelSetSync(int handle, int type, long param, SYNCPROC proc, IntPtr user);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelRemoveSync(int handle, int sync);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelGetInfo(int handle, ref BASS_CHANNELINFO info);

        [DllImport("bass.dll")]
        private static extern bool BASS_ChannelSetDevice(int handle, int device);

        [StructLayout(LayoutKind.Sequential)]
        private struct BASS_DEVICEINFO
        {
            public IntPtr name;
            public IntPtr driver;
            public uint flags;
            public IntPtr guid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BASS_CHANNELINFO
        {
            public int freq;        // 采样率
            public int chans;       // 声道数
            public int flags;       // BASS_SAMPLE/STREAM/MUSIC/SPEAKER 标志
            public int ctype;       // channel类型
            public int origres;     // 原始分辨率
            public int plugin;      // 插件
            public int sample;      // 样本
            public IntPtr filename; // 文件名
        }

        private delegate void SYNCPROC(int handle, int channel, int data, IntPtr user);

        #endregion

        private sealed class GaplessPreloadEntry
        {
            public GaplessPreloadEntry(SongInfo song, Playback.PreloadedData data)
            {
                Song = song;
                Data = data;
            }

            public SongInfo Song { get; }
            public Playback.PreloadedData Data { get; }
        }

        private sealed class BassDeviceDescriptor
        {
            public BassDeviceDescriptor(int index, string name, string driver, Guid? guid, bool isEnabled, bool isDefault)
            {
                Index = index;
                Name = name;
                Driver = driver;
                Guid = guid;
                IsEnabled = isEnabled;
                IsDefault = isDefault;
            }

            public int Index { get; }
            public string Name { get; }
            public string Driver { get; }
            public Guid? Guid { get; }
            public bool IsEnabled { get; }
            public bool IsDefault { get; }
        }

        #region 字段

        private readonly object _syncRoot = new object();
        private readonly HttpClient _httpClient;
        private readonly PlaybackStateMachine _stateMachine;
        private readonly SemaphoreSlim _playSemaphore = new SemaphoreSlim(1, 1);
        private readonly SYNCPROC _endSyncProc;
        private readonly HashSet<int> _initializedDeviceIndices = new HashSet<int>();

        private CancellationTokenSource? _positionMonitorCts;
        private Task? _positionMonitorTask;

        private SmartCacheManager? _currentCacheManager;
        private BassStreamProvider? _currentStreamProvider;

        private SongInfo? _currentSong;

        private int _currentStream;
        private int _endSyncHandle;
        private long _playbackVersion;
        private long _preloadVersion;
        private SongInfo? _endedSong;
        private bool _reopenOnRepeat;
        private GaplessPreloadEntry? _gaplessPreload;

        private float _volume = 0.8f;
        private volatile PlayMode _playMode = PlayMode.Loop;
        private bool _isInitialized;
        private bool _disposed;
        private bool _bassFlacLoaded;
        private int _currentDeviceIndex;
        private string _activeOutputDeviceId = AudioOutputDeviceInfo.WindowsDefaultId;
        private DateTime _lastDeviceResumeAttemptUtc = DateTime.MinValue;
        private static readonly TimeSpan MaxBufferingDuration = TimeSpan.FromSeconds(45);

        #endregion

        #region 事件

        public event EventHandler<SongInfo>? PlaybackStarted;
        public event EventHandler<SongInfo>? PlaybackEnded;
        public event EventHandler<TimeSpan>? PositionChanged;
        public event EventHandler<PlaybackState>? StateChanged;
        public event EventHandler<string>? PlaybackError;
        public event EventHandler? PlaybackStopped;
        public event EventHandler<BufferingState>? BufferingStateChanged;
        public event EventHandler<GaplessTransitionEventArgs>? GaplessTransitionCompleted;

        #endregion

        #region 构造与属性

        public BassAudioEngine(string? preferredDeviceId = null)
        {
            // 使用专为播放优化的 HttpClient（高并发/长超时/keep-alive）
            _httpClient = Core.Streaming.OptimizedHttpClientFactory.CreateForMainPlayback(TimeSpan.FromSeconds(60));

            _stateMachine = new PlaybackStateMachine();
            _stateMachine.StateChanged += StateMachineOnStateChanged;

            _endSyncProc = OnStreamEnded;

            InitializeBass(preferredDeviceId);
        }

        public bool IsInitialized => _isInitialized;

        public bool IsPlaying => _currentStream != 0 && BASS_ChannelIsActive(_currentStream) == BASS_ACTIVE_PLAYING;

        public bool IsPaused
        {
            get
            {
                if (_currentStream == 0)
                {
                    return false;
                }

                int activeState = BASS_ChannelIsActive(_currentStream);
                return activeState == BASS_ACTIVE_PAUSED || activeState == BASS_ACTIVE_PAUSED_DEVICE;
            }
        }

        public SongInfo? CurrentSong => _currentSong;

        public PlayMode PlayMode
        {
            get => _playMode;
            set
            {
                GaplessPreloadEntry? stale;
                lock (_syncRoot)
                {
                    if (_playMode == value) return;
                    _playMode = value;
                    stale = InvalidatePreloadLocked();
                }
                ReleasePreloadInBackground(stale);
                UpdateLoopFlag();
            }
        }

        // The form owns the queue, including FM and pending insertions. The engine
        // alone owns the live decoder and can replay it without a second download.
        internal Func<bool>? CanRepeatCurrentSong { get; set; }
        internal Func<SongInfo, bool>? IsOnlyQueueSong { get; set; }
        internal Func<SongInfo, PlaybackMoveResult>? TryAdvanceGaplessQueue { get; set; }
        internal long PlaybackVersion => Interlocked.Read(ref _playbackVersion);

        internal bool IsCurrentEnd(SongInfo song)
        {
            lock (_syncRoot) return !_disposed && ReferenceEquals(_endedSong, song);
        }

        public string ActiveOutputDeviceId => _activeOutputDeviceId;

        public SmartCacheManager? CurrentCacheManager => _currentCacheManager;

        #endregion

        #region 公共 API

        public IReadOnlyList<AudioOutputDeviceInfo> GetOutputDevices()
        {
            lock (_syncRoot)
            {
                return EnumerateOutputDevicesInternal();
            }
        }

        public async Task<AudioDeviceSwitchResult> SwitchOutputDeviceAsync(
            AudioOutputDeviceInfo? selection,
            CancellationToken cancellationToken = default)
        {
            if (selection == null)
            {
                return AudioDeviceSwitchResult.Failure(L.T("Select a valid output device."));
            }

            if (!await TryEnterPlaySemaphoreAsync(cancellationToken).ConfigureAwait(false))
            {
                return AudioDeviceSwitchResult.Failure(L.T("The audio engine has been shut down."));
            }

            bool lockTaken = true;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                AudioDeviceSwitchResult result;

                lock (_syncRoot)
                {
                    var descriptors = EnumerateBassDevices();
                    var resolution = ResolveTargetDevice(selection, descriptors);

                    if (!resolution.success)
                    {
                        result = AudioDeviceSwitchResult.Failure(resolution.errorMessage ?? L.T("Output device unavailable"));
                    }
                    else if (resolution.deviceIndex == _currentDeviceIndex &&
                             string.Equals(_activeOutputDeviceId, resolution.resolvedId, StringComparison.OrdinalIgnoreCase))
                    {
                        result = AudioDeviceSwitchResult.NoChange(selection);
                    }
                    else if (!EnsureDeviceInitialized(resolution.deviceIndex, out var initError))
                    {
                        result = AudioDeviceSwitchResult.Failure(initError ?? L.T("Could not initialize the output device"));
                    }
                    else if (_currentStream != 0 && !BASS_ChannelSetDevice(_currentStream, resolution.deviceIndex))
                    {
                        int errorCode = BASS_ErrorGetCode();
                        result = AudioDeviceSwitchResult.Failure(L.F($"Could not move the playing stream. {GetErrorMessage(errorCode)}"));
                    }
                    else
                    {
                        int previousDeviceIndex = _currentDeviceIndex;
                        _currentDeviceIndex = resolution.deviceIndex;
                        _activeOutputDeviceId = resolution.resolvedId;

                        var snapshot = FindDeviceSnapshot(_activeOutputDeviceId, _currentDeviceIndex) ?? selection;

                        if (previousDeviceIndex != 0 && previousDeviceIndex != _currentDeviceIndex)
                        {
                            ReleaseDevice(previousDeviceIndex);
                        }

                        result = AudioDeviceSwitchResult.Success(snapshot);
                    }
                }

                EnsureDeviceContext();
                return result;
            }
            finally
            {
                if (lockTaken)
                {
                    try
                    {
                        _playSemaphore.Release();
                    }
                    catch (ObjectDisposedException)
                    {
                        // 已释放时忽略
                    }
                }
            }
        }

        internal enum PlaybackStartResult { Started, RefreshLink, Failed }

        public async Task<bool> PlayAsync(SongInfo song, CancellationToken cancellationToken = default,
            Playback.PreloadedData? preloadedData = null) =>
            await TryPlayAsync(song, cancellationToken, preloadedData, allowLinkRefresh: false).ConfigureAwait(false)
                == PlaybackStartResult.Started;

        internal async Task<PlaybackStartResult> TryPlayAsync(SongInfo song, CancellationToken cancellationToken,
            Playback.PreloadedData? preloadedData, bool allowLinkRefresh)
        {
            if (song == null || string.IsNullOrEmpty(song.Url))
            {
                if (preloadedData != null) await Task.Run(preloadedData.Dispose).ConfigureAwait(false);
                OnPlaybackError(L.T("Invalid song information or URL"));
                return PlaybackStartResult.Failed;
            }
            preloadedData ??= ConsumeGaplessPreload(song.Id);
            if (!await TryEnterPlaySemaphoreAsync(cancellationToken).ConfigureAwait(false))
            {
                if (preloadedData != null)
                    await Task.Run(() => ReleasePreparedPlaybackResources(preloadedData.StreamHandle, preloadedData.StreamProvider, preloadedData.CacheManager)).ConfigureAwait(false);
                return PlaybackStartResult.Failed;
            }

            long expectedVersion = PlaybackVersion;
            bool transitionedToLoading = false, committed = false, started = false;
            int preparedStream = preloadedData?.StreamHandle ?? 0;
            int preparedEndSync = 0;
            BassStreamProvider? preparedStreamProvider = preloadedData?.StreamProvider;
            SmartCacheManager? preparedCacheManager = preloadedData?.CacheManager;
            string stage = "preload";
            var elapsed = Stopwatch.StartNew();
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!HasCurrentStream()) transitionedToLoading = _stateMachine.TransitionTo(PlaybackState.Loading);
                DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackStart", $"Begin song={song.Id}, preload={preloadedData != null}");
                if (preloadedData != null)
                {
                    preparedStream = preloadedData.StreamHandle;
                    preparedStreamProvider = preloadedData.StreamProvider;
                    preparedCacheManager = preloadedData.CacheManager;
                    string failure = "";
                    if (!preloadedData.IsReady || preparedStream == 0 || preparedStreamProvider == null || preparedCacheManager == null)
                        failure = "incomplete preload";
                    else if (preparedCacheManager.IsDisposed)
                        failure = "disposed cache";
                    else if (!string.Equals(preloadedData.Url, song.Url, StringComparison.Ordinal))
                        failure = "media URL changed";
                    else if (song.Size > 0 && preloadedData.Size != song.Size)
                        failure = "media size changed";
                    else
                    {
                        using (cancellationToken.Register(preparedStreamProvider.AbortPendingReads))
                            started = await Task.Run(() => TryStartPreparedStream(song, preparedStream, song.Size, true, out preparedEndSync, out failure), cancellationToken).ConfigureAwait(false);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!started)
                    {
                        DebugLogger.Log(DebugLogger.LogLevel.Warning, "PlaybackStart", $"Discard preload and reopen: song={song.Id}, reason={failure}");
                        await Task.Run(() => ReleasePreparedPlaybackResources(preparedStream, preparedStreamProvider, preparedCacheManager)).ConfigureAwait(false);
                        preparedStream = 0; preparedStreamProvider = null; preparedCacheManager = null;
                    }
                }
                if (!started)
                {
                    stage = "cache";
                    long totalSize = song.Size;
                    if (totalSize <= 0)
                    {
                        var (_, contentLength) = await HttpRangeHelper.CheckRangeSupportAsync(song.Url, _httpClient, cancellationToken, song.CustomHeaders).ConfigureAwait(false);
                        totalSize = contentLength;
                    }
                    if (totalSize <= 0) throw new InvalidOperationException(L.T("Could not get the audio file size"));
                    preparedCacheManager = await GetOrCreateCacheManagerAsync(song, totalSize, cancellationToken, song.CustomHeaders).ConfigureAwait(false);
                    if (!await preparedCacheManager.WaitForCacheReadyAsync(0, true, cancellationToken).ConfigureAwait(false))
                        throw new TimeoutException(L.T("Cache loading timed out"));
                    cancellationToken.ThrowIfCancellationRequested();
                    stage = "decoder";
                    preparedStreamProvider = new BassStreamProvider(preparedCacheManager);
                    string failure = "";
                    // FILEPROCS can synchronously fetch data. Keep native creation/start off the UI thread,
                    // and abort those reads when a newer play request supersedes this attempt.
                    using (cancellationToken.Register(preparedStreamProvider.AbortPendingReads))
                        started = await Task.Run(() =>
                        {
                            EnsureDeviceContext();
                            preparedStream = preparedStreamProvider.CreateStream();
                            return TryStartPreparedStream(song, preparedStream, totalSize, false, out preparedEndSync, out failure);
                        }, cancellationToken).ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!started) throw new InvalidOperationException(failure);
                }

                stage = "commit";
                cancellationToken.ThrowIfCancellationRequested();
                if (!CommitPreparedPlayback(song, preparedStream, preparedEndSync, preparedStreamProvider!,
                    preparedCacheManager!, expectedVersion, cancellationToken)) return PlaybackStartResult.Failed;
                committed = true;
                if (PlaybackVersion != expectedVersion + 1) return PlaybackStartResult.Failed;
                OnPlaybackStarted(song);
                DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackStart", $"Committed song={song.Id}, elapsedMs={elapsed.ElapsedMilliseconds}");
                return PlaybackStartResult.Started;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackStart", $"Cancelled song={song.Id}, stage={stage}");
                return PlaybackStartResult.Failed;
            }
            catch (Exception ex)
            {
                DebugLogger.Log(DebugLogger.LogLevel.Error, "PlaybackStart", $"Failed song={song.Id}, stage={stage}, error={ex.GetType().Name}, elapsedMs={elapsed.ElapsedMilliseconds}");
                if (allowLinkRefresh && stage == "cache" && !cancellationToken.IsCancellationRequested &&
                    !_disposed && expectedVersion == PlaybackVersion) return PlaybackStartResult.RefreshLink;
                OnPlaybackError(L.F($"Playback error. {ex.Message}"));
                return PlaybackStartResult.Failed;
            }
            finally
            {
                if (!committed)
                {
                    await Task.Run(() => ReleasePreparedPlaybackResources(preparedStream, preparedStreamProvider, preparedCacheManager)).ConfigureAwait(false);
                    RestoreIdleAfterFailedPlayback(transitionedToLoading);
                }
                try { _playSemaphore.Release(); } catch (ObjectDisposedException) { }
            }
        }

        private bool ShouldRepeat(SongInfo song) =>
            CanRepeatCurrentSong?.Invoke() != false &&
            (_playMode == PlayMode.LoopOne ||
             (_playMode is PlayMode.Loop or PlayMode.Random && IsOnlyQueueSong?.Invoke(song) == true));

        private void UpdateLoopFlag()
        {
            int stream = _currentStream;
            var song = _currentSong;
            if (stream == 0 || song == null) return;
            bool loop = !_reopenOnRepeat && ShouldRepeat(song);
            BASS_ChannelFlags(stream, loop ? BASS_SAMPLE_LOOP : 0, BASS_SAMPLE_LOOP);
        }

        private bool TryStartPreparedStream(SongInfo song, int stream, long expectedSize, bool rewind, out int endSync, out string failure)
        {
            endSync = 0;
            failure = "";
            EnsureDeviceContext();
            if (stream == 0 || !ValidatePreparedStream(stream, expectedSize, reportFailure: false))
            { failure = L.F($"Audio stream unavailable (BASS={BASS_ErrorGetCode()})"); return false; }
            if (!BASS_ChannelSetDevice(stream, _currentDeviceIndex))
            { failure = L.F($"Could not bind the output device (BASS={BASS_ErrorGetCode()})"); return false; }
            if (rewind && !BASS_ChannelSetPosition(stream, 0, BASS_POS_BYTE))
            { failure = L.F($"Could not seek in the preloaded stream (BASS={BASS_ErrorGetCode()})"); return false; }
            // Register before rendering starts, including very short tracks. MIXTIME
            // fires while the tail is still buffered and stopping there cuts it off.
            endSync = BASS_ChannelSetSync(stream, BASS_SYNC_END, 0, _endSyncProc, IntPtr.Zero);
            if (endSync == 0)
            { failure = L.F($"Audio stream unavailable (BASS={BASS_ErrorGetCode()})"); return false; }
            // Native looping renders across the boundary, even when the UI is busy.
            if (ShouldRepeat(song)) BASS_ChannelFlags(stream, BASS_SAMPLE_LOOP, BASS_SAMPLE_LOOP);
            BASS_ChannelSetAttribute(stream, BASS_ATTRIB_VOL, _volume);
            if (!BASS_ChannelPlay(stream, false))
            { failure = L.F($"Playback could not start (BASS={BASS_ErrorGetCode()})"); return false; }
            int state = BASS_ChannelIsActive(stream);
            if (state != BASS_ACTIVE_PLAYING && state != BASS_ACTIVE_STALLED)
            { failure = L.F($"Unexpected playback state on startup (state={state}, BASS={BASS_ErrorGetCode()})"); return false; }
            return true;
        }

        private bool HasCurrentStream()
        {
            lock (_syncRoot)
            {
                return _currentStream != 0;
            }
        }

        private void RestoreIdleAfterFailedPlayback(bool shouldRestore)
        {
            if (!shouldRestore) return;
            lock (_syncRoot)
            {
                if (_currentStream == 0 && _stateMachine.CurrentState == PlaybackState.Loading)
                    _stateMachine.TransitionTo(PlaybackState.Idle);
            }
        }

        private bool ValidatePreparedStream(int stream, long expectedSize, bool reportFailure = true)
        {
            BASS_CHANNELINFO channelInfo = new BASS_CHANNELINFO();
            bool infoSuccess = BASS_ChannelGetInfo(stream, ref channelInfo);
            if (infoSuccess)
            {
                Debug.WriteLine("[BassAudioEngine] Channel信息:");
                Debug.WriteLine($"[BassAudioEngine]   采样率: {channelInfo.freq} Hz");
                Debug.WriteLine($"[BassAudioEngine]   声道数: {channelInfo.chans}");
                Debug.WriteLine($"[BassAudioEngine]   类型: 0x{channelInfo.ctype:X8}");
                Debug.WriteLine($"[BassAudioEngine]   插件: {channelInfo.plugin}");
                Debug.WriteLine($"[BassAudioEngine]   标志: 0x{channelInfo.flags:X8}");
            }
            else
            {
                Debug.WriteLine("[BassAudioEngine] ⚠️ 无法获取Channel信息");
            }

            long channelLength = BASS_ChannelGetLength(stream, BASS_POS_BYTE);
            Debug.WriteLine($"[BassAudioEngine] Channel长度: {channelLength} bytes");

            if (channelLength <= 0)
            {
                Debug.WriteLine($"[BassAudioEngine] ❌❌❌ Channel长度无效: {channelLength}，无法播放");
                if (reportFailure) OnPlaybackError(L.F($"Could not detect the audio format. Invalid stream length ({channelLength} bytes)."));
                return false;
            }

            if (expectedSize > 0 && channelLength < expectedSize * 0.5)
            {
                Debug.WriteLine($"[BassAudioEngine] ⚠️ Channel长度({channelLength})明显小于预期({expectedSize})，可能识别不完整");
                Debug.WriteLine("[BassAudioEngine] ⚠️ 继续播放，但可能提前结束");
            }

            return true;
        }

        private bool CommitPreparedPlayback(SongInfo song, int newStream, int endSync,
            BassStreamProvider newStreamProvider, SmartCacheManager newCacheManager,
            long expectedVersion, CancellationToken token, long? expectedPreload = null,
            GaplessTransitionEventArgs? transition = null)
        {
            bool stalled = BASS_ChannelIsActive(newStream) == BASS_ACTIVE_STALLED;
            BassStreamProvider? oldProvider;
            SmartCacheManager? oldCache;
            int oldStream, oldSync;
            GaplessPreloadEntry? pending;
            lock (_syncRoot)
            {
                if (_disposed || token.IsCancellationRequested || _playbackVersion != expectedVersion ||
                    (expectedPreload.HasValue && expectedPreload != _preloadVersion)) return false;

                // The UI may not pump messages until the new track has itself
                // ended. Commit the queue cursor together with its live stream.
                if (transition != null && TryAdvanceGaplessQueue is { } advance)
                {
                    transition.QueueMove = advance(song);
                    if (!transition.QueueMove.HasSong) return false;
                }

                pending = InvalidatePreloadLocked();
                oldStream = _currentStream;
                oldProvider = _currentStreamProvider;
                oldCache = _currentCacheManager;
                oldSync = _endSyncHandle;
                UnregisterStreamProviderCallbacks(oldProvider);
                _currentStream = newStream;
                _endSyncHandle = endSync;
                _currentStreamProvider = newStreamProvider;
                _currentCacheManager = newCacheManager;
                _currentSong = song;
                _endedSong = null;
                _reopenOnRepeat = false;
                _playbackVersion++;
                RegisterStreamProviderCallbacks(newStreamProvider);
                AttachCacheManager(newCacheManager);
                if (_stateMachine.CurrentState is PlaybackState.Idle or PlaybackState.Stopped)
                    _stateMachine.TransitionTo(PlaybackState.Loading);
                _stateMachine.TransitionTo(stalled ? PlaybackState.Buffering : PlaybackState.Playing);
                StartPositionMonitor();
            }

            if (pending?.Data.StreamHandle != newStream) ReleasePreloadInBackground(pending);
            newCacheManager.SetPlayingState();
            ReleaseDetachedPlaybackResources(oldStream, oldProvider, oldCache, oldSync, "CommitPreparedPlayback");
            return true;
        }

        private void ReleasePreparedPlaybackResources(int stream, BassStreamProvider? streamProvider, SmartCacheManager? cacheManager)
        {
            if (streamProvider != null)
            {
                try
                {
                    streamProvider.AbortPendingReads();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] Prepared AbortPendingReads failed: {ex.Message}");
                }
            }

            if (stream != 0)
            {
                try
                {
                    BASS_ChannelStop(stream);
                    BASS_StreamFree(stream);
                    Debug.WriteLine($"[BassAudioEngine] Released prepared stream: {stream}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] Release prepared stream failed: {ex.Message}");
                }
            }

            if (streamProvider != null)
            {
                try
                {
                    UnregisterStreamProviderCallbacks(streamProvider);
                    streamProvider.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] Dispose prepared StreamProvider failed: {ex.Message}");
                }
            }

            if (cacheManager != null)
            {
                try
                {
                    DetachCacheManager(cacheManager);
                    cacheManager.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] Dispose prepared CacheManager failed: {ex.Message}");
                }
            }
        }

        private void ReleaseDetachedPlaybackResources(
            int oldStream,
            BassStreamProvider? oldStreamProvider,
            SmartCacheManager? oldCacheManager,
            int oldEndSyncHandle,
            string reason)
        {
            if (oldStreamProvider != null)
            {
                try
                {
                    oldStreamProvider.AbortPendingReads();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] {reason}: AbortPendingReads failed: {ex.Message}");
                }
            }

            if (oldStream != 0)
            {
                if (oldEndSyncHandle != 0)
                {
                    BASS_ChannelRemoveSync(oldStream, oldEndSyncHandle);
                }

                Debug.WriteLine($"[BassAudioEngine] {reason}: stopping detached stream outside lock: {oldStream}");
                BASS_ChannelStop(oldStream);
            }

            if (oldStream != 0 || oldStreamProvider != null || oldCacheManager != null)
            {
                Task.Run(async () =>
                {
                    try
                    {
                        Debug.WriteLine($"[BassAudioEngine] {reason}: async release start (stream={oldStream})");

                        if (oldStream != 0)
                        {
                            BASS_StreamFree(oldStream);
                            Debug.WriteLine($"[BassAudioEngine] {reason}: BASS_StreamFree called: {oldStream}");
                        }

                        await Task.Delay(200);

                        if (oldStreamProvider != null)
                        {
                            oldStreamProvider.Dispose();
                            Debug.WriteLine($"[BassAudioEngine] {reason}: disposed StreamProvider");
                        }

                        if (oldCacheManager != null)
                        {
                            DetachCacheManager(oldCacheManager);
                            oldCacheManager.Dispose();
                            Debug.WriteLine($"[BassAudioEngine] {reason}: disposed CacheManager");
                        }

                        Debug.WriteLine($"[BassAudioEngine] {reason}: async release completed");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[BassAudioEngine] {reason}: release error: {ex.Message}");
                    }
                });
            }
        }

        public bool Stop()
        {
            StopInternal(raiseEvent: true);
            return true;
        }

        public void Pause()
        {
            if (_currentStream == 0)
            {
                return;
            }

            if (BASS_ChannelPause(_currentStream))
            {
                _stateMachine.TransitionTo(PlaybackState.Paused);
            }
        }

        public void Resume()
        {
            if (_currentStream == 0)
            {
                return;
            }

            if (BASS_ChannelPlay(_currentStream, false))
            {
                _stateMachine.TransitionTo(PlaybackState.Playing);
            }
        }

        public async Task<bool> PauseWithFadeAsync(int fadeMilliseconds, CancellationToken cancellationToken)
        {
            if (_currentStream == 0)
            {
                return false;
            }

            if (!BASS_ChannelSlideAttribute(_currentStream, BASS_ATTRIB_VOL, 0f, fadeMilliseconds))
            {
                Pause();
                return true;
            }

            try
            {
                await Task.Delay(fadeMilliseconds, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            Pause();
            ApplyVolume();
            return true;
        }

        public async Task<bool> ResumeWithFadeAsync(int fadeMilliseconds, CancellationToken cancellationToken)
        {
            if (_currentStream == 0)
            {
                return false;
            }

            BASS_ChannelSetAttribute(_currentStream, BASS_ATTRIB_VOL, 0f);
            if (!BASS_ChannelPlay(_currentStream, false))
            {
                return false;
            }

            if (!BASS_ChannelSlideAttribute(_currentStream, BASS_ATTRIB_VOL, _volume, fadeMilliseconds))
            {
                ApplyVolume();
                return true;
            }

            try
            {
                await Task.Delay(fadeMilliseconds, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }

            _stateMachine.TransitionTo(PlaybackState.Playing);
            return true;
        }

        public async Task<bool> SetPositionWithFadeAsync(double seconds, int fadeMilliseconds, CancellationToken cancellationToken)
        {
            bool wasPlaying = IsPlaying;

            if (wasPlaying)
            {
                await PauseWithFadeAsync(fadeMilliseconds / 2, cancellationToken).ConfigureAwait(false);
            }

            bool setSuccess = SetPosition(seconds);

            if (wasPlaying)
            {
                await ResumeWithFadeAsync(fadeMilliseconds / 2, cancellationToken).ConfigureAwait(false);
            }

            return setSuccess;
        }

        public bool SetPosition(double seconds)
        {
            if (_currentStream == 0 || !double.IsFinite(seconds) || seconds < 0) return false;

            long targetBytes = BASS_ChannelSeconds2Bytes(_currentStream, seconds);
            bool success = BASS_ChannelSetPosition(_currentStream, targetBytes, BASS_POS_BYTE);

            if (success && _currentCacheManager != null)
            {
                _currentCacheManager.UpdatePlaybackPosition(GetEstimatedFileOffset(seconds));
            }

            return success;
        }

        /// <summary>
        /// 跳转到指定位置（智能等待缓存数据就绪）
        /// 用于远距离跳转场景，确保数据可用后再执行跳转
        /// </summary>
        /// <param name="seconds">目标位置（秒）</param>
        /// <param name="timeoutMs">等待超时时间（毫秒），默认 60 秒</param>
        /// <param name="cancellationToken">取消令牌（支持取消旧的跳转命令）</param>
        /// <returns>是否成功跳转</returns>
        public async Task<bool> SetPositionWithCacheWaitAsync(
            double seconds,
            int timeoutMs = 12000,
            CancellationToken cancellationToken = default,
            bool waitTargetOnly = false)
        {
            int stream = _currentStream;
            var cache = _currentCacheManager;
            if (stream == 0 || !double.IsFinite(seconds) || seconds < 0 || cancellationToken.IsCancellationRequested) return false;
            // Decoder positions are PCM bytes. Cache positions are encoded file bytes.
            long pcmPosition = BASS_ChannelSeconds2Bytes(stream, seconds);
            long filePosition = GetEstimatedFileOffset(seconds);
            if (pcmPosition < 0) return false;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(Math.Clamp(timeoutMs, 1, 60000));
            try
            {
                if (cache != null)
                {
                    cache.UpdatePlaybackPosition(filePosition);
                    // This estimate only warms the cache. The decoder's FILESEEK/READ
                    // callbacks determine the real encoded offset, including VBR/indexes.
                    await cache.EnsurePositionAsync(filePosition, deadline.Token, allowRangeRescue: true).ConfigureAwait(false);
                    if (!await cache.WaitForPositionReadyAsync(filePosition, Math.Max(1, timeoutMs), deadline.Token,
                        forPlayback: false).ConfigureAwait(false)) return false;
                }
                // A cache hit must not cause synchronous native I/O on the UI thread.
                return await Task.Run(() =>
                {
                    if (deadline.IsCancellationRequested || _currentStream != stream || !ReferenceEquals(_currentCacheManager, cache)) return false;
                    bool success = BASS_ChannelSetPosition(stream, pcmPosition, BASS_POS_BYTE);
                    if (success && !deadline.IsCancellationRequested && _currentStream == stream)
                    {
                        if (cache != null && _currentStreamProvider != null)
                            cache.UpdatePlaybackPosition(Math.Clamp(_currentStreamProvider.CurrentPosition, 0, cache.TotalSize - 1));
                        return true;
                    }
                    return false;
                }).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return false; }
        }

        public double GetPosition()
        {
            if (_currentStream == 0)
            {
                return 0;
            }

            long position = BASS_ChannelGetPosition(_currentStream, BASS_POS_BYTE);
            return BASS_ChannelBytes2Seconds(_currentStream, position);
        }

        public double GetDuration()
        {
            if (_currentStream == 0)
            {
                return 0;
            }

            long length = BASS_ChannelGetLength(_currentStream, BASS_POS_BYTE);
            return BASS_ChannelBytes2Seconds(_currentStream, length);
        }

        public PlaybackState GetPlaybackState()
        {
            return _stateMachine.CurrentState;
        }

        /// <summary>Encoded-byte estimate for prefetch only; never pass this to BASS_ChannelSetPosition.</summary>
        public long GetEstimatedFileOffset(double seconds)
        {
            var cache = _currentCacheManager;
            return EstimateFileOffset(seconds, GetDuration(), cache?.TotalSize ?? 0);
        }

        internal static long EstimateFileOffset(double seconds, double duration, long fileSize)
        {
            if (!double.IsFinite(seconds) || !double.IsFinite(duration) || seconds <= 0 || duration <= 0 || fileSize <= 0) return 0;
            return (long)Math.Clamp(seconds / duration * fileSize, 0, fileSize - 1);
        }

        public long GetBytesFromSeconds(double seconds)
        {
            if (_currentStream == 0)
            {
                return 0;
            }

            return BASS_ChannelSeconds2Bytes(_currentStream, seconds);
        }

        public void SetVolume(float volume)
        {
            _volume = Math.Max(0f, Math.Min(volume, 1f)); // 为保持兼容，避免依赖 Math.Clamp
            ApplyVolume();
        }

        /// <summary>
        /// 应用快速 Seek 淡入效果（10ms）
        /// 用于快进/快退时减少声音突变
        /// </summary>
        public void ApplySeekFadeIn()
        {
            if (_currentStream == 0)
            {
                return;
            }

            // 立即将音量设为 0
            BASS_ChannelSetAttribute(_currentStream, BASS_ATTRIB_VOL, 0f);

            // 10ms 淡入到目标音量
            BASS_ChannelSlideAttribute(_currentStream, BASS_ATTRIB_VOL, _volume, 10);
        }

        #endregion

        #region 释放

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            StopInternal(raiseEvent: false);

            _httpClient.Dispose();

            lock (_syncRoot)
            {
                var devices = _initializedDeviceIndices.ToList();
                foreach (var deviceIndex in devices)
                {
                    try
                    {
                        ReleaseDevice(deviceIndex);
                    }
                    catch
                    {
                        // ignore release exceptions during dispose
                    }
                }

                _initializedDeviceIndices.Clear();
                _currentDeviceIndex = 0;
                _isInitialized = false;
            }

            _stateMachine.StateChanged -= StateMachineOnStateChanged;
            _playSemaphore.Dispose();
        }

        #endregion

        #region 私有实现

        private void InitializeBass(string? preferredDeviceId)
        {
            Debug.WriteLine("═══════════════════════════════════════════════════════");
            Debug.WriteLine("[BassAudioEngine] 开始初始化BASS音频引擎 (64-bit)");
            Debug.WriteLine("═══════════════════════════════════════════════════════");

            lock (_syncRoot)
            {
                var descriptors = EnumerateBassDevices();
                if (descriptors.Count == 0)
                {
                    throw new InvalidOperationException(L.T("No audio output devices found"));
                }

                var selectedDescriptor = ResolvePreferredDescriptor(preferredDeviceId, descriptors, out string resolvedId);

                if (!EnsureDeviceInitialized(selectedDescriptor.Index, out var error))
                {
                    throw new InvalidOperationException(L.F($"BASS initialization failed. {error ?? L.T("Unknown error")}"));
                }

                _currentDeviceIndex = selectedDescriptor.Index;
                _activeOutputDeviceId = resolvedId;
                _isInitialized = true;

                Debug.WriteLine($"[BassAudioEngine] ✓ 绑定输出设备: {selectedDescriptor.Name} (#{selectedDescriptor.Index})");
            }

            Debug.WriteLine("═══════════════════════════════════════════════════════");
            Debug.WriteLine("[BassAudioEngine] ✓ BASS音频引擎初始化完成");
            Debug.WriteLine("═══════════════════════════════════════════════════════");
        }

        private async Task<bool> TryEnterPlaySemaphoreAsync(CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return false;
            }

            try
            {
                await _playSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        private void LoadBassFlacPlugin()
        {
            try
            {
                // 优先从 libs 目录加载（新的依赖布局），找不到时回退到根目录
                string searchRoot = Directory.Exists(PathHelper.LibsDirectory)
                    ? PathHelper.LibsDirectory
                    : PathHelper.ApplicationRootDirectory;
                string bassflacPath = PathHelper.ResolveFromLibsOrBase("bassflac.dll");
                Debug.WriteLine($"[BassAudioEngine]   查找路径: {bassflacPath}");
                Debug.WriteLine($"[BassAudioEngine]   搜索根目录: {searchRoot}");

                // 检查文件是否存在
                if (!File.Exists(bassflacPath))
                {
                    Debug.WriteLine("[BassAudioEngine] ⚠️ bassflac.dll 文件不存在！");
                    Debug.WriteLine("[BassAudioEngine]   FLAC格式播放将不可用");
                    return;
                }

                // 验证文件信息
                var fileInfo = new FileInfo(bassflacPath);
                Debug.WriteLine($"[BassAudioEngine]   文件大小: {fileInfo.Length:N0} bytes");
                Debug.WriteLine($"[BassAudioEngine]   修改时间: {fileInfo.LastWriteTime:yyyy-MM-dd HH:mm:ss}");

                // 加载插件 (必须传递BASS_UNICODE标志，因为使用CharSet.Unicode)
                string fullPath = Path.GetFullPath(bassflacPath);
                int pluginHandle = BASS_PluginLoad(fullPath, BASS_UNICODE);

                if (pluginHandle == 0)
                {
                    int error = BASS_ErrorGetCode();
                    string errorMsg = GetErrorMessage(error);
                    Debug.WriteLine($"[BassAudioEngine] ❌ BASSFLAC插件加载失败");
                    Debug.WriteLine($"[BassAudioEngine]   错误码: {error}");
                    Debug.WriteLine($"[BassAudioEngine]   错误信息: {errorMsg}");
                    Debug.WriteLine($"[BassAudioEngine]   提示: 请确保bassflac.dll与程序架构匹配(64-bit)");
                    return;
                }

                Debug.WriteLine($"[BassAudioEngine] ✓ BASSFLAC插件加载成功");
                Debug.WriteLine($"[BassAudioEngine]   插件句柄: {pluginHandle}");
                Debug.WriteLine($"[BassAudioEngine]   支持格式: FLAC (无损音频)");
                _bassFlacLoaded = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[BassAudioEngine] ❌ 加载BASSFLAC插件异常");
                Debug.WriteLine($"[BassAudioEngine]   异常类型: {ex.GetType().Name}");
                Debug.WriteLine($"[BassAudioEngine]   异常消息: {ex.Message}");
                if (ex.InnerException != null)
                {
                    Debug.WriteLine($"[BassAudioEngine]   内部异常: {ex.InnerException.Message}");
                }
            }
        }

        private async Task<SmartCacheManager> GetOrCreateCacheManagerAsync(SongInfo song, long totalSize, CancellationToken token, IDictionary<string, string>? headers)
        {
            var manager = new SmartCacheManager(song.Id, song.Url, totalSize, _httpClient, PreferSequentialFull(song, totalSize), headers);
            try
            {
                if (!await manager.InitializeAsync(token).ConfigureAwait(false))
                    throw new InvalidOperationException(L.T("Could not initialize the cache"));
                return manager;
            }
            catch
            {
                manager.Dispose();
                throw;
            }
        }

        private bool PreferSequentialFull(SongInfo song, long totalSize)
        {
            // 估算码率：size(bytes)*8 / duration(s) /1000 = kbps
            if (song != null && song.Duration > 0 && totalSize > 0)
            {
                double kbps = (totalSize * 8.0) / song.Duration / 1000.0;
                if (kbps >= 512) // 高码率或无损
                {
                    return true;
                }
            }

            // 大文件也倾向顺序整流
            return totalSize >= 12 * 1024 * 1024; // 12MB+
        }

        private void AttachCacheManager(SmartCacheManager manager)
        {
            manager.BufferingStateChanged += CacheManagerOnBufferingStateChanged;
        }

        private void DetachCacheManager(SmartCacheManager manager)
        {
            manager.BufferingStateChanged -= CacheManagerOnBufferingStateChanged;
        }

        private void CacheManagerOnBufferingStateChanged(object? sender, BufferingState state)
        {
            DispatchEvent(BufferingStateChanged, this, state);
        }

        private void StartPositionMonitor()
        {
            _positionMonitorCts?.Cancel();
            _positionMonitorCts?.Dispose();

            _positionMonitorCts = new CancellationTokenSource();
            var token = _positionMonitorCts.Token;
            DateTime bufferingSince = DateTime.MinValue;
            int stream = _currentStream;
            var positionCache = _currentCacheManager;
            var positionProvider = _currentStreamProvider;
            bool endChunksRequested = false;

            _positionMonitorTask = Task.Run(async () =>
            {
                while (!token.IsCancellationRequested)
                {
                    if (stream != 0)
                    {
                        int activeState = BASS_ChannelIsActive(stream);
                        if (token.IsCancellationRequested) break;

                        if (activeState == BASS_ACTIVE_STALLED || activeState == BASS_ACTIVE_PAUSED_DEVICE)
                        {
                            if (bufferingSince == DateTime.MinValue)
                            {
                                bufferingSince = DateTime.UtcNow;
                            }

                            _stateMachine.TransitionTo(PlaybackState.Buffering);

                            if (activeState == BASS_ACTIVE_PAUSED_DEVICE && DateTime.UtcNow - _lastDeviceResumeAttemptUtc > TimeSpan.FromSeconds(2))
                            {
                                _lastDeviceResumeAttemptUtc = DateTime.UtcNow;
                                EnsureDeviceContext();
                                bool resumed = BASS_Start();
                                Debug.WriteLine($"[BassAudioEngine] Attempted BASS_Start after device pause: {resumed}");
                            }

                            if (DateTime.UtcNow - bufferingSince >= MaxBufferingDuration)
                            {
                                Debug.WriteLine($"[BassAudioEngine] Buffering timeout exceeded {MaxBufferingDuration.TotalSeconds:F0}s, stopping playback");
                                if (!StopInternal(raiseEvent: false, expectedStream: stream)) break;
                                OnPlaybackError(L.F($"Buffering timed out ({MaxBufferingDuration.TotalSeconds:F0} seconds)"));
                                break;
                            }
                        }
                        else
                        {
                            bufferingSince = DateTime.MinValue;

                            if (activeState == BASS_ACTIVE_PLAYING && _stateMachine.CurrentState == PlaybackState.Buffering)
                            {
                                _stateMachine.TransitionTo(PlaybackState.Playing);
                            }
                        }

                        long positionBytes = BASS_ChannelGetPosition(stream, BASS_POS_BYTE);
                        long totalBytes = BASS_ChannelGetLength(stream, BASS_POS_BYTE);
                        double seconds = BASS_ChannelBytes2Seconds(stream, positionBytes);

                        if (token.IsCancellationRequested) break;
                        if (positionCache != null && positionProvider != null)
                            positionCache.UpdatePlaybackPosition(Math.Clamp(positionProvider.CurrentPosition, 0, positionCache.TotalSize - 1));
                        PositionChanged?.Invoke(this, TimeSpan.FromSeconds(seconds));

                        if (!endChunksRequested && totalBytes > 0 && positionBytes > 0)
                        {
                            double progress = (double)positionBytes / totalBytes;
                            if (progress >= 0.85)
                            {
                                endChunksRequested = true;
                                Debug.WriteLine($"[BassAudioEngine] Playback progress {progress:P1}, proactively requesting tail chunks");

                                _ = Task.Run(async () =>
                                {
                                    try
                                    {
                                        var cacheManager = positionCache;
                                        if (cacheManager == null)
                                        {
                                            return;
                                        }

                                        long nearEndPosition = Math.Max(0, cacheManager.TotalSize - 2L * 1024 * 1024);
                                        cacheManager.UpdatePlaybackPosition(nearEndPosition);
                                        await cacheManager.PrefetchAroundAsync(nearEndPosition, aheadChunks: 8, token, allowRangeRescue: true).ConfigureAwait(false);
                                        Debug.WriteLine($"[BassAudioEngine] Requested near-end cache position: {nearEndPosition}/{totalBytes}");
                                    }
                                    catch (OperationCanceledException)
                                    {
                                        // Playback was stopped or switched.
                                    }
                                    catch (Exception ex)
                                    {
                                        Debug.WriteLine($"[BassAudioEngine] Failed to request near-end cache: {ex.Message}");
                                    }
                                }, token);
                            }
                        }
                    }

                    try
                    {
                        await Task.Delay(200, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }, token);
        }

        private bool StopInternal(bool raiseEvent, int expectedStream = 0, SongInfo? endedSong = null)
        {
            BassStreamProvider? oldProvider;
            SmartCacheManager? oldCache;
            GaplessPreloadEntry? pending;
            int oldStream, oldSync;
            lock (_syncRoot)
            {
                if (expectedStream != 0 && _currentStream != expectedStream) return false;
                pending = InvalidatePreloadLocked();
                StopPositionMonitor();
                oldStream = _currentStream;
                oldProvider = _currentStreamProvider;
                oldCache = _currentCacheManager;
                oldSync = _endSyncHandle;
                UnregisterStreamProviderCallbacks(oldProvider);
                _currentStream = 0;
                _endSyncHandle = 0;
                _currentStreamProvider = null;
                _currentCacheManager = null;
                _currentSong = null;
                _endedSong = endedSong;
                _playbackVersion++;
                if (!_disposed && _stateMachine.CurrentState != PlaybackState.Idle)
                    _stateMachine.TransitionTo(raiseEvent ? PlaybackState.Stopped : PlaybackState.Idle);
            }

            ReleasePreloadInBackground(pending);
            ReleaseDetachedPlaybackResources(oldStream, oldProvider, oldCache, oldSync, "StopInternal");
            if (raiseEvent) DispatchEvent(PlaybackStopped, this, EventArgs.Empty);
            return true;
        }

        private void StopPositionMonitor()
        {
            _positionMonitorCts?.Cancel();
            _positionMonitorCts?.Dispose();
            _positionMonitorCts = null;
            _positionMonitorTask = null;
        }

        private void ApplyVolume()
        {
            if (_currentStream != 0)
            {
                BASS_ChannelSetAttribute(_currentStream, BASS_ATTRIB_VOL, _volume);
            }
        }

        private void OnStreamEnded(int handle, int channel, int data, IntPtr user)
        {
            // Never wait for a native stream, network read or foreground play request
            // on the BASS sync thread. A very short track may still be committing.
            _ = Task.Run(() => FinishStreamAsync(handle, channel));
        }

        private async Task FinishStreamAsync(int handle, int channel)
        {
            if (!await TryEnterPlaySemaphoreAsync(CancellationToken.None).ConfigureAwait(false)) return;
            GaplessPreloadEntry? entry = null;
            try
            {
                SongInfo finished;
                long version, preloadVersion;
                bool reopen;
                lock (_syncRoot)
                {
                    if (_disposed || channel == 0 || channel != _currentStream ||
                        handle != _endSyncHandle || _currentSong == null) return;
                    finished = _currentSong;
                    version = _playbackVersion;
                    preloadVersion = _preloadVersion;
                    reopen = _reopenOnRepeat;
                    entry = _gaplessPreload;
                    _gaplessPreload = null;
                }

                bool repeat = ShouldRepeat(finished);
                if (version != PlaybackVersion) return;
                // END is also raised while natively looping. Do not restart a
                // running (or just paused) decoder. Some formats cannot loop, or
                // the user may have enabled repeat after BASS rendered the tail.
                if (repeat && !reopen && (BASS_ChannelIsActive(channel) != BASS_ACTIVE_STOPPED ||
                    BASS_ChannelPlay(channel, true)))
                {
                    // Keep the cache, provider, end sync and position monitor alive.
                    // A stopped/replaced stream must not announce itself as current.
                    if (version != PlaybackVersion) return;
                    OnPlaybackStarted(finished);
                    DispatchEvent(GaplessTransitionCompleted, this,
                        new GaplessTransitionEventArgs(finished, finished, version, isRepeat: true));
                    return;
                }

                if (!repeat && entry != null && TryStartGaplessPlayback(entry, finished, version, preloadVersion))
                {
                    entry = null; // Ownership passed to the newly committed stream.
                    return;
                }

                // Unseekable streams and failed preloads use the normal resolver once.
                if (!StopInternal(raiseEvent: false, expectedStream: channel, endedSong: finished)) return;
                DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackStart", $"Natural end: song={finished.Id}");
                DispatchEvent(PlaybackEnded, this, finished);
            }
            finally
            {
                ReleasePreloadInBackground(entry);
                try { _playSemaphore.Release(); } catch (ObjectDisposedException) { }
            }
        }

        private bool TryStartGaplessPlayback(GaplessPreloadEntry entry, SongInfo previousSong,
            long expectedVersion, long preloadVersion)
        {
            var data = entry.Data;
            if (!data.IsReady || data.StreamProvider == null || data.CacheManager == null ||
                data.CacheManager.IsDisposed || !string.Equals(data.Url, entry.Song.Url, StringComparison.Ordinal))
                return false;
            int sync;
            try
            {
                if (!TryStartPreparedStream(entry.Song, data.StreamHandle, data.Size, true, out sync, out string failure))
                {
                    DebugLogger.Log(DebugLogger.LogLevel.Warning, "PlaybackStart", $"Gapless fallback: song={entry.Song.Id}, reason={failure}");
                    return false;
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log(DebugLogger.LogLevel.Warning, "PlaybackStart", $"Gapless fallback: song={entry.Song.Id}, error={ex.GetType().Name}");
                return false;
            }
            var transition = new GaplessTransitionEventArgs(previousSong, entry.Song, expectedVersion + 1);
            if (!CommitPreparedPlayback(entry.Song, data.StreamHandle, sync, data.StreamProvider,
                data.CacheManager, expectedVersion, CancellationToken.None, preloadVersion, transition)) return false;
            if (PlaybackVersion != transition.PlaybackVersion) return true; // Stopped after commit.
            OnPlaybackStarted(entry.Song);
            DispatchEvent(GaplessTransitionCompleted, this, transition);
            return true;
        }

        private GaplessPreloadEntry? InvalidatePreloadLocked()
        {
            _preloadVersion++;
            var entry = _gaplessPreload;
            _gaplessPreload = null;
            return entry;
        }

        internal long ResetGaplessPreload(bool qualityChanged = false)
        {
            GaplessPreloadEntry? old;
            long version;
            lock (_syncRoot)
            {
                if (qualityChanged) _reopenOnRepeat = true;
                old = InvalidatePreloadLocked();
                version = _preloadVersion;
            }
            ReleasePreloadInBackground(old);
            UpdateLoopFlag();
            return version;
        }

        private static void ReleasePreloadInBackground(GaplessPreloadEntry? entry)
        {
            if (entry != null) _ = Task.Run(entry.Data.Dispose);
        }

        public void RegisterGaplessPreload(SongInfo song, Playback.PreloadedData data,
            SongInfo? expectedCurrentSong = null, long? expectedVersion = null)
        {
            if (song == null || data == null) return;
            GaplessPreloadEntry? discard;
            lock (_syncRoot)
            {
                if (_disposed || (_playMode == PlayMode.LoopOne && CanRepeatCurrentSong?.Invoke() != false) ||
                    (expectedVersion.HasValue && expectedVersion != _preloadVersion) ||
                    (expectedCurrentSong != null && !ReferenceEquals(expectedCurrentSong, _currentSong)))
                {
                    discard = new GaplessPreloadEntry(song, data);
                }
                else
                {
                    discard = _gaplessPreload;
                    _gaplessPreload = new GaplessPreloadEntry(song, data);
                }
            }
            ReleasePreloadInBackground(discard);
        }

        private BassDeviceDescriptor ResolvePreferredDescriptor(
            string? preferredDeviceId,
            IReadOnlyList<BassDeviceDescriptor> descriptors,
            out string resolvedId)
        {
            if (!string.IsNullOrWhiteSpace(preferredDeviceId) &&
                !string.Equals(preferredDeviceId, AudioOutputDeviceInfo.WindowsDefaultId, StringComparison.OrdinalIgnoreCase))
            {
                var match = descriptors.FirstOrDefault(d =>
                    d.IsEnabled && BuildDeviceIdentifier(d).Equals(preferredDeviceId, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    resolvedId = preferredDeviceId!;
                    return match;
                }
            }

            var fallback = descriptors.FirstOrDefault(d => d.IsEnabled && d.IsDefault) ??
                           descriptors.FirstOrDefault(d => d.IsEnabled) ??
                           throw new InvalidOperationException(L.T("No audio output devices found"));

            resolvedId = AudioOutputDeviceInfo.WindowsDefaultId;
            return fallback;
        }

        private List<BassDeviceDescriptor> EnumerateBassDevices()
        {
            var devices = new List<BassDeviceDescriptor>();
            int deviceIndex = 1;

            while (BASS_GetDeviceInfo(deviceIndex, out var info))
            {
                string name = Marshal.PtrToStringAnsi(info.name) ?? L.F($"Device {deviceIndex}");
                string driver = Marshal.PtrToStringAnsi(info.driver) ?? string.Empty;
                Guid? guid = info.guid != IntPtr.Zero ? Marshal.PtrToStructure<Guid>(info.guid) : (Guid?)null;
                bool enabled = (info.flags & BASS_DEVICE_ENABLED_FLAG) != 0;
                bool isDefault = (info.flags & BASS_DEVICE_DEFAULT_FLAG) != 0;

                devices.Add(new BassDeviceDescriptor(deviceIndex, name, driver, guid, enabled, isDefault));
                deviceIndex++;
            }

            return devices;
        }

        private List<AudioOutputDeviceInfo> EnumerateOutputDevicesInternal()
        {
            var descriptors = EnumerateBassDevices();
            var result = new List<AudioOutputDeviceInfo>();

            var defaultDescriptor = descriptors.FirstOrDefault(d => d.IsEnabled && d.IsDefault) ??
                                    descriptors.FirstOrDefault(d => d.IsEnabled);

            if (defaultDescriptor != null)
            {
                result.Add(CreateDefaultDeviceInfo(defaultDescriptor));
            }

            foreach (var descriptor in descriptors)
            {
                if (!descriptor.IsEnabled || IsPlaceholderDefaultDevice(descriptor))
                {
                    continue;
                }

                result.Add(CreateDeviceInfo(descriptor));
            }

            return result;
        }

        private AudioOutputDeviceInfo CreateDefaultDeviceInfo(BassDeviceDescriptor descriptor)
        {
            string displayName = string.IsNullOrWhiteSpace(descriptor.Name)
                ? L.T("Windows default")
                : L.F($"Windows default (currently {descriptor.Name})");

            return new AudioOutputDeviceInfo
            {
                DeviceId = AudioOutputDeviceInfo.WindowsDefaultId,
                DisplayName = displayName,
                IsWindowsDefault = true,
                IsEnabled = descriptor.IsEnabled,
                BassDeviceIndex = descriptor.Index,
                DeviceGuid = descriptor.Guid,
                Driver = descriptor.Driver,
                IsCurrent = _activeOutputDeviceId == AudioOutputDeviceInfo.WindowsDefaultId
            };
        }

        private AudioOutputDeviceInfo CreateDeviceInfo(BassDeviceDescriptor descriptor)
        {
            string displayName = string.IsNullOrWhiteSpace(descriptor.Name)
                ? L.F($"Device {descriptor.Index}")
                : descriptor.Name;

            return new AudioOutputDeviceInfo
            {
                DeviceId = BuildDeviceIdentifier(descriptor),
                DisplayName = displayName,
                IsWindowsDefault = false,
                IsEnabled = descriptor.IsEnabled,
                BassDeviceIndex = descriptor.Index,
                DeviceGuid = descriptor.Guid,
                Driver = descriptor.Driver,
                IsCurrent = descriptor.Index == _currentDeviceIndex &&
                            _activeOutputDeviceId != AudioOutputDeviceInfo.WindowsDefaultId
            };
        }

        private AudioOutputDeviceInfo? FindDeviceSnapshot(string deviceId, int deviceIndex)
        {
            var devices = EnumerateOutputDevicesInternal();

            var match = devices.FirstOrDefault(d =>
                string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));

            if (match != null)
            {
                return match;
            }

            return devices.FirstOrDefault(d => d.BassDeviceIndex == deviceIndex);
        }

        private (bool success, int deviceIndex, string resolvedId, string? errorMessage) ResolveTargetDevice(
            AudioOutputDeviceInfo selection,
            IReadOnlyList<BassDeviceDescriptor> descriptors)
        {
            if (selection.IsWindowsDefault)
            {
                var descriptor = descriptors.FirstOrDefault(d => d.IsEnabled && d.IsDefault) ??
                                 descriptors.FirstOrDefault(d => d.IsEnabled);
                if (descriptor == null)
                {
                    return (false, 0, AudioOutputDeviceInfo.WindowsDefaultId, L.T("No audio output devices are available."));
                }

                return (true, descriptor.Index, AudioOutputDeviceInfo.WindowsDefaultId, null);
            }

            if (selection.BassDeviceIndex > 0)
            {
                return (true, selection.BassDeviceIndex, selection.DeviceId, null);
            }

            var match = descriptors.FirstOrDefault(d =>
                BuildDeviceIdentifier(d).Equals(selection.DeviceId, StringComparison.OrdinalIgnoreCase));

            if (match == null || !match.IsEnabled)
            {
                return (false, 0, selection.DeviceId, L.T("The selected output device is unavailable."));
            }

            return (true, match.Index, selection.DeviceId, null);
        }

        private static string BuildDeviceIdentifier(BassDeviceDescriptor descriptor)
        {
            if (descriptor.Guid.HasValue && descriptor.Guid.Value != Guid.Empty)
            {
                return descriptor.Guid.Value.ToString("D");
            }

            return $"NAME:{descriptor.Name}|DRIVER:{descriptor.Driver}";
        }

        private static bool IsPlaceholderDefaultDevice(BassDeviceDescriptor descriptor)
        {
            if (!descriptor.IsDefault)
            {
                return false;
            }

            string name = descriptor.Name?.Trim() ?? string.Empty;
            string driver = descriptor.Driver?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(driver))
            {
                return true;
            }

            if (string.Equals(name, "default", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(driver) &&
                string.Equals(driver, "default", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private bool EnsureDeviceInitialized(int deviceIndex, out string? errorMessage)
        {
            if (_initializedDeviceIndices.Contains(deviceIndex))
            {
                ConfigureDeviceSettings(deviceIndex);
                errorMessage = null;
                return true;
            }

            Debug.WriteLine("[BassAudioEngine] [1/3] 初始化BASS核心库...");
            bool initialized = BASS_Init(
                deviceIndex,
                DeviceFrequency,
                BASS_DEVICE_STEREO,
                IntPtr.Zero,
                IntPtr.Zero);

            if (!initialized)
            {
                int errorCode = BASS_ErrorGetCode();
                errorMessage = GetErrorMessage(errorCode);
                Debug.WriteLine($"[BassAudioEngine] ❌ BASS_Init 失败: {errorMessage} (错误码: {errorCode})");
                return false;
            }

            Debug.WriteLine($"[BassAudioEngine] ✓ BASS_Init 成功 (设备: {deviceIndex}, 频率: {DeviceFrequency} Hz)");
            _initializedDeviceIndices.Add(deviceIndex);

            Debug.WriteLine("[BassAudioEngine] [2/3] 配置播放缓冲区...");
            ConfigureDeviceSettings(deviceIndex);
            Debug.WriteLine("[BassAudioEngine] ✓ 缓冲区配置完成 (buffer=500ms, update=50ms)");

            if (!_bassFlacLoaded)
            {
                Debug.WriteLine("[BassAudioEngine] [3/3] 加载BASSFLAC插件...");
                LoadBassFlacPlugin();
            }

            errorMessage = null;
            return true;
        }

        private void ConfigureDeviceSettings(int deviceIndex)
        {
            if (deviceIndex <= 0)
            {
                return;
            }

            if (!BASS_SetDevice(deviceIndex))
            {
                int errorCode = BASS_ErrorGetCode();
                Debug.WriteLine($"[BassAudioEngine] ⚠️ BASS_SetDevice({deviceIndex}) 失败: {GetErrorMessage(errorCode)}");
                return;
            }

            BASS_SetConfig(BASS_CONFIG_BUFFER, 500);
            BASS_SetConfig(BASS_CONFIG_UPDATEPERIOD, 50);
        }

        private void ReleaseDevice(int deviceIndex)
        {
            if (deviceIndex <= 0 || !_initializedDeviceIndices.Contains(deviceIndex))
            {
                return;
            }

            if (!BASS_SetDevice(deviceIndex))
            {
                return;
            }

            if (BASS_Free())
            {
                _initializedDeviceIndices.Remove(deviceIndex);
                Debug.WriteLine($"[BassAudioEngine] ✓ 已释放输出设备 #{deviceIndex}");
            }
        }

        private void EnsureDeviceContext()
        {
            int deviceIndex;
            lock (_syncRoot)
            {
                deviceIndex = _currentDeviceIndex;
            }

            if (deviceIndex <= 0)
            {
                return;
            }

            int current = BASS_GetDevice();
            if (current == deviceIndex)
            {
                return;
            }

            if (!BASS_SetDevice(deviceIndex))
            {
                int errorCode = BASS_ErrorGetCode();
                Debug.WriteLine($"[BassAudioEngine] ⚠️ BASS_SetDevice({deviceIndex}) 失败: {GetErrorMessage(errorCode)}");
            }
        }

        public Playback.PreloadedData? ConsumeGaplessPreload(string songId)
        {
            if (string.IsNullOrWhiteSpace(songId))
            {
                return null;
            }

            lock (_syncRoot)
            {
                if (_gaplessPreload != null && _gaplessPreload.Song != null && string.Equals(_gaplessPreload.Song.Id, songId, StringComparison.Ordinal))
                {
                    var data = _gaplessPreload.Data;
                    _gaplessPreload = null;
                    return data;
                }
            }

            return null;
        }

        private void RegisterStreamProviderCallbacks(BassStreamProvider? streamProvider)
        {
            if (streamProvider == null)
            {
                return;
            }

            streamProvider.ReadFailure -= OnStreamProviderReadFailure;
            streamProvider.ReadFailure += OnStreamProviderReadFailure;
        }

        private void UnregisterStreamProviderCallbacks(BassStreamProvider? streamProvider)
        {
            if (streamProvider == null)
            {
                return;
            }

            streamProvider.ReadFailure -= OnStreamProviderReadFailure;
        }

        private void OnStreamProviderReadFailure(object? sender, StreamReadFailureEventArgs e)
        {
            // FILEPROCS runs inside native decoding. Stopping its channel inline can wait
            // on that very callback. Let it unwind, then verify ownership under the play gate.
            _ = Task.Run(async () =>
            {
                bool entered = false;
                try
                {
                    await _playSemaphore.WaitAsync().ConfigureAwait(false);
                    entered = true;
                    int stream;
                    lock (_syncRoot)
                    {
                        if (_disposed || !ReferenceEquals(sender, _currentStreamProvider)) return;
                        stream = _currentStream;
                    }
                    DebugLogger.Log(DebugLogger.LogLevel.Warning, "PlaybackRead", $"Read exhausted: song={_currentSong?.Id}, offset={e.Position}");
                    if (!StopInternal(raiseEvent: false, expectedStream: stream)) return;
                    OnPlaybackError(L.F($"Could not read the audio stream. {e.Reason}"));
                }
                catch (ObjectDisposedException) { }
                finally
                {
                    if (entered)
                        try { _playSemaphore.Release(); } catch (ObjectDisposedException) { }
                }
            });
        }

        private void OnPlaybackStarted(SongInfo song)
        {
            DispatchEvent(PlaybackStarted, this, song);
        }

        private void OnPlaybackError(string message)
        {
            DebugLogger.Log(DebugLogger.LogLevel.Error, "PlaybackStart", message);
            DispatchEvent(PlaybackError, this, message);
        }

        private void StateMachineOnStateChanged(object? sender, StateTransitionEventArgs e)
        {
            DispatchEvent(StateChanged, this, e.NewState);
        }

        private static string GetErrorMessage(int errorCode)
        {
            return errorCode switch
            {
                0 => "OK",
                1 => L.T("Out of memory"),
                2 => L.T("Cannot open file"),
                3 => L.T("Driver unavailable"),
                4 => L.T("Insufficient buffer space"),
                5 => L.T("Invalid handle"),
                6 => L.T("Unsupported format"),
                7 => L.T("Invalid position"),
                18 => L.T("Unknown error"),
                _ => L.F($"Error code {errorCode}")
            };
        }

        private static void DispatchEvent<TEventArgs>(EventHandler<TEventArgs>? handler, object sender, TEventArgs args)
        {
            var captured = handler;
            if (captured == null)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    captured(sender, args);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] 事件处理程序异常: {ex}");
                }
            });
        }

        private static void DispatchEvent(EventHandler? handler, object sender, EventArgs args)
        {
            var captured = handler;
            if (captured == null)
            {
                return;
            }

            _ = Task.Run(() =>
            {
                try
                {
                    captured(sender, args);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[BassAudioEngine] 事件处理程序异常: {ex}");
                }
            });
        }

        #endregion
    }

    public sealed class GaplessTransitionEventArgs : EventArgs
    {
        public GaplessTransitionEventArgs(SongInfo? previousSong, SongInfo nextSong, long playbackVersion = 0, bool isRepeat = false)
        {
            PlaybackVersion = playbackVersion;
            IsRepeat = isRepeat;
            PreviousSong = previousSong;
            NextSong = nextSong ?? throw new ArgumentNullException(nameof(nextSong));
        }

        internal PlaybackMoveResult QueueMove { get; set; } = PlaybackMoveResult.None;
        public long PlaybackVersion { get; }
        public bool IsRepeat { get; }
        public SongInfo? PreviousSong { get; }
        public SongInfo NextSong { get; }
    }

    /// <summary>
    /// 播放模式定义。
    /// </summary>
    public enum PlayMode
    {
        Sequential,
        Loop,
        LoopOne,
        Random
    }
}

