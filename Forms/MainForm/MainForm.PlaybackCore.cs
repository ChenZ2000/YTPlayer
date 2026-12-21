#nullable disable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using YTPlayer.Core;
using YTPlayer.Core.Download;
using YTPlayer.Core.Playback;
using YTPlayer.Core.Streaming;
using YTPlayer.Core.Unblock;
using YTPlayer.Forms;
using YTPlayer.Models;
using YTPlayer.Utils;
#pragma warning disable CS0219, CS8600, CS8601, CS8602, CS8603, CS8604, CS8618, CS8622, CS8625, CS8632, CS4014

namespace YTPlayer
{
public partial class MainForm
{
	internal static int GetPlayRequestDelayMs(TimeSpan elapsed)
	{
		// Clamp before narrowing, including when the system clock moves backwards.
		return (int)Math.Ceiling(Math.Clamp(MIN_PLAY_REQUEST_INTERVAL_MS - elapsed.TotalMilliseconds, 0d, MIN_PLAY_REQUEST_INTERVAL_MS));
	}

	private void DisposeAudioEngineInBackground(BassAudioEngine? audioEngine)
	{
		if (audioEngine == null)
		{
			return;
		}

		_ = Task.Run(() =>
		{
			try
			{
				audioEngine.Dispose();
			}
			catch (Exception ex)
			{
				Debug.WriteLine("[OnFormClosing] 音频引擎后台释放异常: " + ex.Message);
			}
		});
	}

	private QualityLevel SelectedPlaybackQuality =>
		NeteaseApiClient.GetQualityLevelFromName(_config?.DefaultQuality ?? "超清母带");

	private SongInfo PredictNextSong(bool expandPersonalFm = true)
	{
		try
		{
			SongInfo currentSong = _audioEngine?.CurrentSong;
			PlayMode playMode = ResolveEffectivePlayModeForPlayback(_audioEngine?.PlayMode ?? PlayMode.Loop, currentSong);
			// A follower cannot predict the owner's shuffle history. The insertion
			// itself still runs in its published order and can be preloaded.
			if (FollowingRoomQueue && playMode == PlayMode.Random && !_playbackQueue.HasPendingInjection) return null;
			if ((playMode == PlayMode.LoopOne && !_playbackQueue.HasInjections) || (currentSong != null &&
				playMode is PlayMode.Loop or PlayMode.Random && _playbackQueue.IsOnlyQueueSong(currentSong))) return null;
			if (expandPersonalFm) EnsurePersonalFmQueueExpandedInBackground(currentSong, requireImmediateNext: false);
			return _playbackQueue.PredictNextAvailable(playMode);
		}
		catch (Exception ex)
		{
			Debug.WriteLine("[MainForm] 预测下一首歌曲失败: " + ex.Message);
			return null;
		}
	}

	private async Task<Dictionary<string, SongUrlInfo>> GetSongUrlWithTimeoutAsync(string[] ids, QualityLevel quality, CancellationToken cancellationToken, bool skipAvailabilityCheck = false)
{
	DateTime startTime = DateTime.Now;
	Debug.WriteLine(string.Format("[MainForm] [SongUrl] start ids={0}, quality={1}, skipCheck={2}", string.Join(",", ids), quality, skipAvailabilityCheck));
	using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
	timeoutCts.CancelAfter(TimeSpan.FromSeconds(12.0));
	try
	{
		Dictionary<string, SongUrlInfo> result = await _apiClient.GetSongUrlAsync(ids, quality, skipAvailabilityCheck, timeoutCts.Token).ConfigureAwait(continueOnCapturedContext: false);
		double elapsed = (DateTime.Now - startTime).TotalMilliseconds;
		Debug.WriteLine($"[MainForm] [SongUrl] success in {elapsed:F0}ms");
		return result;
	}
	catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
	{
		double elapsed2 = (DateTime.Now - startTime).TotalMilliseconds;
		Debug.WriteLine($"[MainForm] [SongUrl] canceled by caller after {elapsed2:F0}ms");
		throw;
	}
	catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested)
	{
		double timeoutElapsed = (DateTime.Now - startTime).TotalMilliseconds;
		Debug.WriteLine($"[MainForm] [SongUrl] timeout after {timeoutElapsed:F0}ms (limit=12000ms)");
		throw new TimeoutException(L.F($"Get song URL timed out ({timeoutElapsed:F0}ms > 12000ms)"));
	}
}

private async Task<Dictionary<string, SongUrlInfo>> GetSongUrlWithRetryAsync(string[] ids, QualityLevel quality, CancellationToken cancellationToken, int? maxAttempts = 3, bool suppressStatusUpdates = false, bool skipAvailabilityCheck = false)
	{
		int attempt = 0;
		int delayMs = 1200;
		checked
		{
			while (true)
			{
				cancellationToken.ThrowIfCancellationRequested();
				attempt++;
				try
				{
					return await GetSongUrlWithTimeoutAsync(ids, quality, cancellationToken, skipAvailabilityCheck).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (SongResourceNotFoundException)
				{
					throw;
				}
				catch (PaidAlbumNotPurchasedException)
				{
					throw;
				}
				catch (OperationCanceledException)
				{
					throw;
				}
				catch (Exception ex4)
				{
					Debug.WriteLine($"[MainForm] 获取播放链接失败（尝试 {attempt}）: {ex4.Message}");
					if (maxAttempts.HasValue && attempt >= maxAttempts.Value)
					{
						throw;
					}
					if (!suppressStatusUpdates)
					{
						SetPlaybackLoadingState(isLoading: true, L.F($"Could not get the playback link. Retrying (attempt {attempt})…"));
					}
					try
					{
						await Task.Delay(Math.Min(delayMs, 5000), cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					delayMs = Math.Min(delayMs * 2, 5000);
				}
			}
		}
	}

	private static string GetQualityLevelString(QualityLevel quality)
	{
		return quality switch
		{
			QualityLevel.Standard => "standard", 
			QualityLevel.High => "exhigh", 
			QualityLevel.Lossless => "lossless", 
			QualityLevel.HiRes => "hires", 
			QualityLevel.SurroundHD => "jyeffect", 
			QualityLevel.Dolby => "sky", 
			QualityLevel.Master => "jymaster", 
			_ => "standard", 
		};
	}

	private static bool TryGetQualityLevelFromSongLevel(string? songLevel, out QualityLevel quality)
	{
		switch (songLevel?.Trim().ToLowerInvariant())
		{
			case "standard":
				quality = QualityLevel.Standard;
				return true;
			case "exhigh":
				quality = QualityLevel.High;
				return true;
			case "lossless":
				quality = QualityLevel.Lossless;
				return true;
			case "hires":
				quality = QualityLevel.HiRes;
				return true;
			case "jyeffect":
				quality = QualityLevel.SurroundHD;
				return true;
			case "sky":
				quality = QualityLevel.Dolby;
				return true;
			case "jymaster":
				quality = QualityLevel.Master;
				return true;
			default:
				quality = QualityLevel.Standard;
				return false;
		}
	}

	private async Task<bool> TryApplyUnblockAsync(SongInfo song, string targetQualityLevel, CancellationToken cancellationToken)
	{
		if (_unblockService == null || song == null || string.IsNullOrWhiteSpace(song.Id) || song.IsPodcastEpisode)
		{
			return false;
		}
		checked
		{
			using CancellationTokenSource unblockTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			unblockTimeoutCts.CancelAfter(TimeSpan.FromSeconds(25L));
			CancellationToken unblockToken = unblockTimeoutCts.Token;
			bool shouldRefreshDetail = song.IsAvailable == false ||
			                           song.Duration <= 0 ||
			                           string.IsNullOrWhiteSpace(song.AlbumId) ||
			                           song.ArtistNames == null ||
			                           song.ArtistNames.Count == 0;
			if (shouldRefreshDetail && _apiClient != null)
			{
				try
				{
					SongInfo detail = (await _apiClient.GetSongDetailAsync(new string[1] { song.Id }, unblockToken).ConfigureAwait(continueOnCapturedContext: false))?.FirstOrDefault();
					if (detail != null)
					{
						if (detail.Duration > 0 && (song.Duration <= 0 || Math.Abs(detail.Duration - song.Duration) > 1))
						{
							song.Duration = detail.Duration;
						}
						if (string.IsNullOrWhiteSpace(song.AlbumId) && !string.IsNullOrWhiteSpace(detail.AlbumId))
						{
							song.AlbumId = detail.AlbumId;
						}
						if (string.IsNullOrWhiteSpace(song.Album) && !string.IsNullOrWhiteSpace(detail.Album))
						{
							song.Album = detail.Album;
						}
						if ((song.ArtistNames == null || song.ArtistNames.Count == 0) && detail.ArtistNames != null && detail.ArtistNames.Count > 0)
						{
							song.ArtistNames = new List<string>(detail.ArtistNames);
							song.Artist = string.Join("/", song.ArtistNames);
						}
						if ((song.ArtistIds == null || song.ArtistIds.Count == 0) && detail.ArtistIds != null && detail.ArtistIds.Count > 0)
						{
							song.ArtistIds = new List<long>(detail.ArtistIds);
						}
						if (string.IsNullOrWhiteSpace(song.PicUrl) && !string.IsNullOrWhiteSpace(detail.PicUrl))
						{
							song.PicUrl = detail.PicUrl;
						}
					}
				}
				catch (Exception ex)
				{
					Exception ex2 = ex;
					Debug.WriteLine("[Unblock] 获取歌曲详情失败（忽略）: " + ex2.Message);
				}
			}
			UnblockService.UnblockMatchResult result;
			try
			{
				result = await _unblockService.TryMatchAsync(song, unblockToken).ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (Exception ex3)
			{
				Debug.WriteLine("[Unblock] 解封异常（忽略继续官方流程）: " + ex3.Message);
				return false;
			}
			if (result == null || string.IsNullOrWhiteSpace(result.Url))
			{
				Debug.WriteLine("[Unblock] 未找到可用解封资源: " + song.Name + " (" + song.Id + ")");
				return false;
			}
			Dictionary<string, string> headers = ((result.Headers != null) ? new Dictionary<string, string>(result.Headers, StringComparer.OrdinalIgnoreCase) : null);
			string level = StreamSizeEstimator.NormalizeQualityLevel(string.IsNullOrWhiteSpace(targetQualityLevel) ? GetQualityLevelString(SelectedPlaybackQuality) : targetQualityLevel);
			int durationSeconds = StreamSizeEstimator.NormalizeDurationSeconds(song.Duration);
			if (result.DurationMs.HasValue && result.DurationMs.Value > 0)
			{
				int resultSeconds = StreamSizeEstimator.NormalizeDurationSeconds((int)Math.Round((double)result.DurationMs.Value / 1000.0));
				if (resultSeconds > 0 && (durationSeconds <= 0 || Math.Abs(resultSeconds - durationSeconds) > 1))
				{
					song.Duration = resultSeconds;
					durationSeconds = resultSeconds;
					Debug.WriteLine($"[Unblock] 使用解封时长: {durationSeconds}s");
				}
			}
			static bool IsMeaningfullyDifferentSize(long currentSize, long detectedSize)
			{
				if (currentSize <= 0 || detectedSize <= 0)
				{
					return false;
				}

				long difference = Math.Abs(currentSize - detectedSize);
				return difference >= 64L * 1024 || difference >= currentSize / 100;
			}

			bool SizeLooksSafeForDuration(long candidateSize)
			{
				if (candidateSize <= 0)
				{
					return false;
				}

				if (durationSeconds <= 0)
				{
					return true;
				}

				double absoluteMinimum = durationSeconds * 56000d / 8d;
				if (candidateSize < absoluteMinimum)
				{
					return false;
				}

				int bitrate = result.BitRate.GetValueOrDefault();
				if (bitrate <= 0)
				{
					bitrate = StreamSizeEstimator.GetApproxBitrateForLevel(level);
				}

				long estimated = StreamSizeEstimator.EstimateSizeFromBitrate(bitrate, durationSeconds);
				if (estimated > 0 && candidateSize < estimated * 0.35)
				{
					return false;
				}

				return true;
			}

			long size = result.Size > 0 ? result.Size : 0;
			bool shouldProbeContentLength = size <= 0 || !SizeLooksSafeForDuration(size);
			if (shouldProbeContentLength)
			{
				using CancellationTokenSource sizeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
				sizeCts.CancelAfter(TimeSpan.FromSeconds(10L));
				long contentLength = await HttpRangeHelper.TryGetContentLengthAsync(result.Url, headers, sizeCts.Token, TimeSpan.FromSeconds(8L)).ConfigureAwait(continueOnCapturedContext: false);
				if (contentLength > 0)
				{
					if (size <= 0 || IsMeaningfullyDifferentSize(size, contentLength))
					{
						Debug.WriteLine($"[Unblock] 使用 Content-Length 修正解封大小: {size} -> {contentLength}");
						size = contentLength;
					}
				}
			}
			if (size <= 0 && !song.IsTrial && SizeLooksSafeForDuration(song.Size))
			{
				size = song.Size;
				Debug.WriteLine($"[Unblock] 沿用原始大小: {size}");
			}
			if (size <= 0)
			{
				int bitrate = result.BitRate.GetValueOrDefault();
				if (bitrate <= 0)
				{
					bitrate = StreamSizeEstimator.GetApproxBitrateForLevel(level);
				}
				size = StreamSizeEstimator.EstimateSizeFromBitrate(bitrate, durationSeconds);
				if (size > 0)
				{
					Debug.WriteLine($"[Unblock] 估算大小: {size} (bitrate={bitrate}, duration={durationSeconds}s)");
				}
			}
			if (size <= 0)
			{
				size = 16777216;
				Debug.WriteLine($"[Unblock] 大小兜底: {size}");
			}
			song.IsAvailable = true;
			song.IsTrial = result.IsTrial;
			song.TrialStart = result.IsTrial ? result.TrialStart : 0L;
			song.TrialEnd = result.IsTrial ? result.TrialEnd : 0L;
			song.IsUnblocked = true;
			song.UnblockSource = result.Source ?? string.Empty;
			song.CustomHeaders = headers;
			song.SetQualityUrl(level, result.Url, size, isAvailable: true, isTrial: result.IsTrial, trialStart: song.TrialStart, trialEnd: song.TrialEnd);
			song.Url = result.Url;
			song.Level = level;
			song.Size = size;
			OptimizedHttpClientFactory.PreWarmConnection(song.Url);
			RefreshAvailabilityIndicatorsInCurrentView(song.Id, song);
			Debug.WriteLine($"[Unblock] ✓ 解封成功: {song.Name} ({song.UnblockSource}), level={level}, size={size}, trial={song.IsTrial}");
			return true;
		}
	}

	private async Task<SongResolveResult> ResolveSongPlaybackAsync(SongInfo song, QualityLevel selectedQuality,
		CancellationToken cancellationToken, bool suppressStatusUpdates, bool refreshLink = false)
	{
		if (song == null || string.IsNullOrWhiteSpace(song.Id))
		{
			return SongResolveResult.Failed();
		}

		if (NeedsPlaylistSongDetails(song) && (song.ViewSource == ListenTogetherViewSource ||
			_playbackQueue.TryGetInjectionSource(song.Id, out _)))
			await LoadQueuedSongDetailsAsync(song, cancellationToken).ConfigureAwait(false);

		string selectedQualityLevel = StreamSizeEstimator.NormalizeQualityLevel(GetQualityLevelString(selectedQuality));
		bool needRefreshUrl = refreshLink || string.IsNullOrEmpty(song.Url) || song.IsTrial;

		void ApplyOfficialUrl(SongUrlInfo songUrl, long resolvedSize, bool isTrial, long trialStart, long trialEnd)
		{
			string actualLevel = songUrl.Level?.ToLower() ?? selectedQualityLevel;
			song.SetQualityUrl(actualLevel, songUrl.Url, resolvedSize, isAvailable: true, isTrial, trialStart, trialEnd);
			Debug.WriteLine($"[MainForm] Official URL cached: {song.Name}, level={actualLevel}, size={resolvedSize}, trial={isTrial}");
			song.IsAvailable = true;
			song.Url = songUrl.Url;
			song.Level = actualLevel;
			song.IsUnblocked = false;
			song.UnblockSource = string.Empty;
			song.CustomHeaders = null;
			song.Size = resolvedSize;
			song.IsTrial = isTrial;
			song.TrialStart = trialStart;
			song.TrialEnd = trialEnd;
			OptimizedHttpClientFactory.PreWarmConnection(song.Url);
			RefreshAvailabilityIndicatorsInCurrentView(song.Id, song);
		}

		if (song.IsAvailable == false)
		{
			Debug.WriteLine("[MainForm] 歌曲资源不可用（预检缓存）: " + song.Name);
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			return SongResolveResult.NotAvailable();
		}

		if (!needRefreshUrl && !string.IsNullOrEmpty(song.Level))
		{
			string cachedLevel = song.Level.ToLower();
			if (cachedLevel != selectedQualityLevel)
			{
				Debug.WriteLine("[MainForm] ⚠ 音质不一致（缓存: " + song.Level + ", 当前选择: " + selectedQualityLevel + "），重新获取URL");
				song.Url = null;
				song.Level = null;
				song.Size = 0L;
				needRefreshUrl = true;
			}
			else
			{
				Debug.WriteLine("[MainForm] ✓ 音质一致性检查通过: " + song.Name + ", 音质: " + song.Level);
			}
		}

		if (!needRefreshUrl)
		{
			return SongResolveResult.Success(usedCachedUrl: true);
		}

		QualityUrlInfo cachedQuality = refreshLink ? null : song.GetQualityUrl(selectedQualityLevel);
		if (cachedQuality != null && !string.IsNullOrEmpty(cachedQuality.Url) && cachedQuality.IsTrial)
		{
			Debug.WriteLine("[MainForm] ⚠\ufe0f 命中试听版缓存，播放前尝试解封: " + song.Name + ", 音质: " + selectedQualityLevel);
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			Debug.WriteLine("[MainForm] 试听版缓存未解封成功，丢弃缓存并重新拉取官方链接");
			cachedQuality = null;
		}

		if (cachedQuality != null && !string.IsNullOrEmpty(cachedQuality.Url))
		{
			Debug.WriteLine($"[MainForm] ✓ 命中多音质缓存: {song.Name}, 音质: {selectedQualityLevel}, 试听: {cachedQuality.IsTrial}");
			song.IsAvailable = true;
			song.Url = cachedQuality.Url;
			song.Level = cachedQuality.Level;
			song.Size = cachedQuality.Size;
			song.IsTrial = cachedQuality.IsTrial;
			song.TrialStart = cachedQuality.TrialStart;
			song.TrialEnd = cachedQuality.TrialEnd;
			RefreshAvailabilityIndicatorsInCurrentView(song.Id, song);
			return SongResolveResult.Success(usedCachedUrl: true);
		}

		if (cancellationToken.IsCancellationRequested)
		{
			return SongResolveResult.Canceled();
		}

		if (!song.IsAvailable.HasValue && !(await EnsureSongAvailabilityAsync(song, selectedQuality, cancellationToken).ConfigureAwait(continueOnCapturedContext: false)))
		{
			Debug.WriteLine("[MainForm] Single-song availability check returned unavailable: " + song.Name);
			song.IsAvailable = false;
			return SongResolveResult.NotAvailable();
		}

		Dictionary<string, SongUrlInfo> urlResult;
		try
		{
			urlResult = await GetSongUrlWithRetryAsync(new string[1] { song.Id }, selectedQuality, cancellationToken, 3, suppressStatusUpdates: suppressStatusUpdates).ConfigureAwait(continueOnCapturedContext: false);
		}
		catch (SongResourceNotFoundException ex)
		{
			Debug.WriteLine("[MainForm] 获取播放链接时检测到歌曲缺失: " + ex.Message);
			song.IsAvailable = false;
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			return SongResolveResult.NotAvailable();
		}
		catch (PaidAlbumNotPurchasedException ex2)
		{
			Debug.WriteLine("[MainForm] 歌曲属于付费专辑且未购买: " + ex2.Message);
			return SongResolveResult.PaidAlbumNotPurchased();
		}
		catch (OperationCanceledException)
		{
			Debug.WriteLine("[MainForm] 播放链接获取被取消");
			return SongResolveResult.Canceled();
		}
		catch (Exception ex3)
		{
			Debug.WriteLine("[MainForm] 获取播放链接失败: " + ex3.Message);
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			return SongResolveResult.Failed();
		}

		if (cancellationToken.IsCancellationRequested)
		{
			return SongResolveResult.Canceled();
		}

		if (!urlResult.TryGetValue(song.Id, out SongUrlInfo songUrl) || string.IsNullOrEmpty(songUrl?.Url))
		{
			Debug.WriteLine("[MainForm] 官方返回 URL 为空，尝试解封: " + song.Name);
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			return SongResolveResult.Failed();
		}

		static bool IsMeaningfullyDifferentSize(long currentSize, long detectedSize)
		{
			if (currentSize <= 0 || detectedSize <= 0)
			{
				return false;
			}

			long difference = Math.Abs(currentSize - detectedSize);
			return difference >= 64L * 1024 || difference >= currentSize / 100;
		}

		long resolvedSize = songUrl.Size;
		bool shouldProbeContentLength = resolvedSize <= 0 ||
			song.IsPodcastEpisode ||
			song.Duration >= 1800 ||
			resolvedSize >= 50L * 1024 * 1024;
		if (shouldProbeContentLength)
		{
			using CancellationTokenSource sizeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			sizeCts.CancelAfter(TimeSpan.FromSeconds(8));
			long contentLength = await HttpRangeHelper.TryGetContentLengthAsync(songUrl.Url, song.CustomHeaders, sizeCts.Token, TimeSpan.FromSeconds(6)).ConfigureAwait(continueOnCapturedContext: false);
			if (contentLength > 0)
			{
				if (resolvedSize <= 0 || IsMeaningfullyDifferentSize(resolvedSize, contentLength))
				{
					Debug.WriteLine($"[MainForm] 使用 CDN Content-Length 修正播放大小: {resolvedSize} -> {contentLength}");
					resolvedSize = contentLength;
				}
			}
		}
		if (resolvedSize <= 0)
		{
			resolvedSize = StreamSizeEstimator.EstimateSizeFromBitrate(songUrl.Br, song.Duration);
		}

		bool isTrial = songUrl.FreeTrialInfo != null;
		long trialStart = songUrl.FreeTrialInfo?.Start ?? 0;
		long trialEnd = songUrl.FreeTrialInfo?.End ?? 0;
		if (isTrial)
		{
			Debug.WriteLine($"[MainForm] \ud83c\udfb5 试听版本: {song.Name}, 片段: {trialStart / 1000}s - {trialEnd / 1000}s");
			if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
			{
				return SongResolveResult.Success(usedUnblock: true);
			}
			if (!(trialEnd > trialStart && resolvedSize > 0))
			{
				Debug.WriteLine($"[MainForm] ⚠\ufe0f 试听片段无效（start={trialStart}, end={trialEnd}, size={resolvedSize}），视为资源不可用");
				song.IsAvailable = false;
				if (await TryApplyUnblockAsync(song, selectedQualityLevel, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
				{
					return SongResolveResult.Success(usedUnblock: true);
				}
				return SongResolveResult.NotAvailable();
			}
		}

		ApplyOfficialUrl(songUrl, resolvedSize, isTrial, trialStart, trialEnd);
		return SongResolveResult.Success();
	}

	private async Task<(SongResolveResult Result, string? Url)> ResolveShareUrlAsync(SongInfo song, QualityLevel quality, CancellationToken cancellationToken)
	{
		if (song == null || string.IsNullOrWhiteSpace(song.Id))
		{
			return (SongResolveResult.Failed(), null);
		}
		SongResolveResult resolve = await ResolveSongPlaybackAsync(song, quality, cancellationToken, suppressStatusUpdates: true).ConfigureAwait(continueOnCapturedContext: false);
		if (resolve.Status != SongResolveStatus.Success)
		{
			return (resolve, null);
		}
		string url = (!string.IsNullOrWhiteSpace(song.Url) ? song.Url : null);
		return (resolve, url);
	}

	private async Task PlaySong(SongInfo song)
	{
        Debug.WriteLine("[MainForm] PlaySong 被调用（用户主动播放）: song=" + song?.Name);
        if (song == null)
        {
                return;
        }
        CancelPendingPlaceholderPlayback("new play request");
        if (TryQueuePlaceholderPlayback(song))
        {
                return;
        }
        CancelPendingInsertions();
        PlaybackSelectionResult selection = _playbackQueue.ManualSelect(song, _currentSongs, _currentViewSource);
        if (_queueBeforeListenTogether != null)
        {
                // Activating an isolated search result also starts a context. Ctrl+I,
                // navigation and incoming commands never go through this entry point.
                if (selection.Route == PlaybackRoute.Injection)
                        selection = _playbackQueue.ManualSelect(song, new[] { song }, _currentViewSource);
                StartLocalRoomQueue();
        }
        switch (selection.Route)
        {
        case PlaybackRoute.Queue:
        case PlaybackRoute.ReturnToQueue:
                Debug.WriteLine($"[MainForm] 队列播放: 来源={_playbackQueue.QueueSource}, 索引={selection.QueueIndex}, 刷新={selection.QueueChanged}");
                UpdateFocusForQueue(selection.QueueIndex, selection.Song);
                break;
        case PlaybackRoute.Injection:
        case PlaybackRoute.PendingInjection:
                Debug.WriteLine($"[MainForm] 插播播放: {song.Name}, 插播索引={selection.InjectionIndex}");
                UpdateFocusForInjection(song, selection.InjectionIndex);
                break;
        default:
                Debug.WriteLine("[MainForm] 播放选择未产生有效路由");
                break;
        }
        await PlaySongDirectWithCancellation(song).ConfigureAwait(continueOnCapturedContext: false);
}

private void AnnounceSongLoadingForActivation(SongInfo song)
{
        if (song == null)
        {
                return;
        }
        string statusText;
        if (IsPlaceholderSong(song))
        {
                statusText = L.T("Loading song…");
        }
        else
        {
                string name = (string.IsNullOrWhiteSpace(song.Name) ? L.T("Song") : song.Name);
                statusText = L.F($"Getting song details: {name}");
        }
        AnnounceStatusBarMessage(statusText);
}

private Task PlaySongByIndex(int index)
{
        if (_currentSongs == null || index < 0 || index >= _currentSongs.Count)
        {
                return Task.CompletedTask;
        }
        SongInfo song = _currentSongs[index];
        AnnounceSongLoadingForActivation(song);
        CancelPendingPlaceholderPlayback("new play request");
        if (TryQueuePlaceholderPlayback(song, index))
        {
                return Task.CompletedTask;
        }
        return PlaySong(song);
}

	private CancellationTokenSource? _queueMoveCancellation;
	private bool IsSwitchingTrack => Volatile.Read(ref _switchingTrackCount) > 0 || Volatile.Read(ref _queueMoveCancellation) != null;

	// The song can end before the previous request has finished its UI work.
	// Only a newer, uncommitted switch should suppress natural advancement.
	private bool HasPendingTrackChange => Volatile.Read(ref _queueMoveCancellation) != null ||
		(Volatile.Read(ref _switchingTrackCount) > 0 &&
		 !IsCurrentPlayRequest(Interlocked.Read(ref _committedPlayRequestVersion)));

	private void ReplacePendingQueueMove(CancellationTokenSource? next)
	{
		var old = Interlocked.Exchange(ref _queueMoveCancellation, next);
		// Each operation owns the lifetime of its own source.
		try { old?.Cancel(); } catch (ObjectDisposedException) { }
	}

	private (CancellationToken Token, long Version) BeginPlaybackRequestScope(CancellationToken parentToken = default)
	{
		if (!parentToken.CanBeCanceled) NotifyListenTogetherLocalControl();
		CancellationTokenSource newCts = parentToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(parentToken) : new CancellationTokenSource();
		CancellationTokenSource? previousCts;
		var token = newCts.Token;
		long requestVersion;
		lock (_playbackCancellationLock)
		{
			previousCts = _playbackCancellation;
			_playbackCancellation = newCts;
			requestVersion = Interlocked.Increment(ref _playRequestVersion);
		}

		CancelAndDisposePlaybackRequest(previousCts, "superseded");
		Debug.WriteLine($"[MainForm] New playback request created: version={requestVersion}");
		return (token, requestVersion);
	}

	private void CancelAndDisposePlaybackRequest(CancellationTokenSource? cts, string reason)
	{
		if (cts == null)
		{
			return;
		}

		try
		{
			cts.Cancel();
		}
		catch (ObjectDisposedException)
		{
		}
		finally
		{
			try
			{
				cts.Dispose();
			}
			catch (ObjectDisposedException)
			{
			}
		}

		if (!string.IsNullOrWhiteSpace(reason))
		{
			Debug.WriteLine("[MainForm] Previous playback request cancelled: " + reason);
		}
	}

	private void CancelActivePlaybackRequest(string reason)
	{
		ReplacePendingQueueMove(null);
		CancellationTokenSource? ctsToCancel = null;
		lock (_playbackCancellationLock)
		{
			ctsToCancel = _playbackCancellation;
			_playbackCancellation = null;
		}

		CancelAndDisposePlaybackRequest(ctsToCancel, reason);
	}

	private bool IsPlaybackRequestCurrent(long requestVersion, CancellationToken cancellationToken)
	{
		if (!IsCurrentPlayRequest(requestVersion))
		{
			return false;
		}

		lock (_playbackCancellationLock)
		{
			return _playbackCancellation != null && _playbackCancellation.Token == cancellationToken;
		}
	}

	private async Task PlaySongDirectWithCancellation(SongInfo song, bool isAutoPlayback = false, QualityLevel? requestedQuality = null, int? queueIndexHint = null, CancellationToken parentToken = default)
	{
		Debug.WriteLine($"[MainForm] PlaySongDirectWithCancellation called: song={song?.Name}, isAutoPlayback={isAutoPlayback}");
		if (_isApplicationExitRequested)
		{
			Debug.WriteLine("[MainForm] Exit requested, skipping play request");
			return;
		}

		if (_audioEngine == null || song == null)
		{
			Debug.WriteLine("[MainForm ERROR] _audioEngine is null or song is null");
			return;
		}

		ReplacePendingQueueMove(null);
		CancelProgressGestureForTrackChange();
		CancelPendingPlaceholderPlayback("new playback");

		ResetBufferingRecoveryTracking();

		if (_seekManager != null)
		{
			try
			{
				_seekManager.CancelPendingSeeks();
			}
			catch (Exception ex)
			{
				Debug.WriteLine("[MainForm] CancelPendingSeeks failed before switch: " + ex.Message);
			}
		}

		(CancellationToken cancellationToken, long requestVersion) = BeginPlaybackRequestScope(parentToken);

		Interlocked.Increment(ref _switchingTrackCount);
		try
		{
			TimeSpan timeSinceLastRequest = DateTime.Now - _lastPlayRequestTime;
			int delayMs = GetPlayRequestDelayMs(timeSinceLastRequest);
			if (delayMs > 0)
			{
				Debug.WriteLine($"[MainForm] Play request throttled by {delayMs}ms");
				try
				{
					await Task.Delay(delayMs, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				}
				catch (TaskCanceledException)
				{
					Debug.WriteLine("[MainForm] Play request canceled during throttle delay");
					return;
				}
			}

			_lastPlayRequestTime = DateTime.Now;
			if (_isApplicationExitRequested || cancellationToken.IsCancellationRequested || !IsPlaybackRequestCurrent(requestVersion, cancellationToken))
			{
				Debug.WriteLine($"[MainForm] Play flow skipped due exit/cancel/stale request: version={requestVersion}");
				return;
			}

			if (IsPlaceholderSong(song))
			{
				SongInfo? resolvedPlaceholderSong = await TryResolvePlaceholderSongForPlaybackAsync(song, queueIndexHint, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				if (resolvedPlaceholderSong == null || IsPlaceholderSong(resolvedPlaceholderSong))
				{
					if (cancellationToken.IsCancellationRequested || !IsPlaybackRequestCurrent(requestVersion, cancellationToken))
					{
						Debug.WriteLine("[MainForm] Placeholder play request canceled before queueing pending playback");
						return;
					}

					Debug.WriteLine("[MainForm] Placeholder unresolved, queue pending playback");
					TryQueuePlaceholderPlayback(song, queueIndexHint, ResolvePlaceholderPlaybackSource());
					return;
				}

				song = resolvedPlaceholderSong;
			}

			bool fromRoom = parentToken.CanBeCanceled && _listenTogetherApplyCancellation != null;
			await PlaySongDirect(song, cancellationToken, isAutoPlayback, requestVersion, requestedQuality, fromRoom).ConfigureAwait(continueOnCapturedContext: false);
		}
		finally
		{
			Interlocked.Decrement(ref _switchingTrackCount);
			if (!parentToken.CanBeCanceled) _listenTogetherSession?.RequestSync();
		}
	}

	private bool IsCurrentPlayRequest(long requestVersion)
	{
		return Interlocked.Read(ref _playRequestVersion) == requestVersion;
	}

	private void UpdateLoadingState(bool isLoading, string? statusMessage = null, long playRequestVersion = 0L)
	{
		if (playRequestVersion != 0L && !IsCurrentPlayRequest(playRequestVersion))
		{
			Debug.WriteLine($"[MainForm] 忽略过期播放请求的加载状态更新: version={playRequestVersion}");
		}
		else
		{
			SetPlaybackLoadingState(isLoading, statusMessage);
			UpdateStatusBar(statusMessage);
		}
	}

	private async Task<bool> ShowPurchaseLinkDialogAsync(SongInfo song, CancellationToken cancellationToken)
	{
		if (song == null || string.IsNullOrWhiteSpace(song.Id) || base.IsDisposed || cancellationToken.IsCancellationRequested)
		{
			return false;
		}
		string encodedSongId = Uri.EscapeDataString(song.Id);
		string purchaseUrl = "https://music.163.com/#/payfee?songId=" + encodedSongId;
		TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		PurchaseLinkDialog? activeDialog = null;
		void ShowDialog()
		{
			if (cancellationToken.IsCancellationRequested || base.IsDisposed)
			{
				tcs.TrySetCanceled(cancellationToken);
				return;
			}
			try
			{
				using PurchaseLinkDialog purchaseLinkDialog = new PurchaseLinkDialog(song.Name, song.Album, purchaseUrl);
				activeDialog = purchaseLinkDialog;
				DialogResult dialogResult = purchaseLinkDialog.ShowDialog(this);
				tcs.TrySetResult(dialogResult == DialogResult.OK && purchaseLinkDialog.PurchaseRequested);
			}
			catch (Exception exception)
			{
				tcs.TrySetException(exception);
			}
			finally
			{
				activeDialog = null;
			}
		}
		if (base.IsHandleCreated == false)
		{
			return false;
		}
		BeginInvoke((Action)ShowDialog);
		using (cancellationToken.Register(delegate
		{
			try
			{
				if (activeDialog is not null && activeDialog.IsDisposed == false && base.IsHandleCreated)
				{
					BeginInvoke((Action)delegate
					{
						try
						{
							if (activeDialog is not null && activeDialog.IsDisposed == false)
							{
								activeDialog.Close();
							}
						}
						catch
						{
						}
					});
				}
			}
			catch
			{
			}
			tcs.TrySetCanceled(cancellationToken);
		}))
		{
			try
			{
				return await tcs.Task.ConfigureAwait(continueOnCapturedContext: false);
			}
			catch (OperationCanceledException)
			{
				return false;
			}
		}
	}

	private async Task PlaySongDirect(SongInfo song, CancellationToken cancellationToken, bool isAutoPlayback,
		long playRequestVersion, QualityLevel? requestedQuality, bool fromRoom)
	{
		Debug.WriteLine($"[MainForm] PlaySongDirect 被调用: song={song?.Name}, isAutoPlayback={isAutoPlayback}");
		if (_audioEngine == null)
		{
			Debug.WriteLine("[MainForm ERROR] _audioEngine is null");
			return;
		}
		if (song == null)
		{
			Debug.WriteLine("[MainForm ERROR] song is null");
			return;
		}
		string currentSongId = song.Id;
		string nextSongId = fromRoom ? null : PredictNextSong()?.Id;
		_nextSongPreloader?.CleanupStaleData(currentSongId, nextSongId);
		PreloadedData preloadedData = _audioEngine?.ConsumeGaplessPreload(song.Id) ?? _nextSongPreloader?.TryGetPreloadedData(song.Id);
		if (preloadedData != null)
		{
			Debug.WriteLine($"[MainForm] ✓ 命中预加载缓存: {song.Name}, 流就绪: {preloadedData.IsReady}");
			song.Url = preloadedData.Url;
			song.Level = preloadedData.Level;
			song.Size = preloadedData.Size;
			song.IsTrial = preloadedData.IsTrial;
			song.TrialStart = preloadedData.TrialStart;
			song.TrialEnd = preloadedData.TrialEnd;
			song.IsUnblocked = preloadedData.IsUnblocked;
			song.UnblockSource = preloadedData.UnblockSource ?? string.Empty;
			song.CustomHeaders = preloadedData.CustomHeaders == null ? null :
				new Dictionary<string, string>(preloadedData.CustomHeaders, StringComparer.OrdinalIgnoreCase);
		}
		bool loadingStateActive = false;
		try
		{
			UpdateLoadingState(isLoading: true, L.F($"Getting song details: {song.Name}"), playRequestVersion);
			loadingStateActive = true;
			QualityLevel selectedQuality = requestedQuality ?? SelectedPlaybackQuality;
			// A follower consumes a ready stream on GOTO. Re-resolving solely
			// because the service supplied a lower quality changes the signed
			// URL and forces BASS to discard the prepared decoder.
			bool usePrepared = preloadedData?.CanReuseFor(selectedQuality) == true &&
				song.IsAvailable != false && !NeedsPlaylistSongDetails(song);
			SongResolveResult resolveResult = usePrepared
				? SongResolveResult.Success(usedCachedUrl: true)
				: await ResolveSongPlaybackAsync(song, selectedQuality, cancellationToken, suppressStatusUpdates: false).ConfigureAwait(false);
			DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackRequest", $"Resolved song={song.Id}, auto={isAutoPlayback}, version={playRequestVersion}, status={resolveResult.Status}, preload={preloadedData != null}, reuse={usePrepared}");
			if (cancellationToken.IsCancellationRequested || (playRequestVersion != 0L && !IsCurrentPlayRequest(playRequestVersion))) return;
			// A playlist can outlive its CDN links. Refresh a failed cached media
			// open once, bypassing both URL caches. Never retry device errors or stops.
			bool playResult = false;
			if (resolveResult.Status == SongResolveStatus.Success)
			{
				var preparedData = preloadedData;
				preloadedData = null; // The engine owns it even on cancellation or failure.
				var start = await _audioEngine.TryPlayAsync(song, cancellationToken, preparedData,
					allowLinkRefresh: resolveResult.UsedCachedUrl && _apiClient != null);
				if (start == BassAudioEngine.PlaybackStartResult.RefreshLink)
				{
					if (!IsPlaybackRequestCurrent(playRequestVersion, cancellationToken) || cancellationToken.IsCancellationRequested) return;
					DebugLogger.Log(DebugLogger.LogLevel.Info, "PlaybackRequest", $"Refreshing cached link for song={song.Id}");
					resolveResult = await ResolveSongPlaybackAsync(song, selectedQuality, cancellationToken,
						suppressStatusUpdates: true, refreshLink: true).ConfigureAwait(false);
					if (!IsPlaybackRequestCurrent(playRequestVersion, cancellationToken) || cancellationToken.IsCancellationRequested) return;
					if (resolveResult.Status == SongResolveStatus.Success)
						playResult = await _audioEngine.PlayAsync(song, cancellationToken).ConfigureAwait(false);
				}
				else playResult = start == BassAudioEngine.PlaybackStartResult.Started;
			}
			// A room load is verified by ListenTogetherPlaybackApplier. A failed
			// remote attempt must not remove a local FM song or start an automatic skip.
			if (fromRoom && (resolveResult.Status != SongResolveStatus.Success || !playResult)) return;
			switch (resolveResult.Status)
			{
			case SongResolveStatus.Success:
				break;
			case SongResolveStatus.Canceled:
				UpdateLoadingState(isLoading: false, L.T("Playback canceled"), playRequestVersion);
				loadingStateActive = false;
				return;
			case SongResolveStatus.NotAvailable:
				UpdateLoadingState(isLoading: false, L.T("Song not found. Skipped."), playRequestVersion);
				loadingStateActive = false;
				HandleSongResourceNotFoundDuringPlayback(song, isAutoPlayback, playRequestVersion, cancellationToken);
				return;
			case SongResolveStatus.PaidAlbumNotPurchased:
				UpdateLoadingState(isLoading: false, L.T("This song is part of a paid digital album. Purchase the album to play it."), playRequestVersion);
				loadingStateActive = false;
				if (!(_accountState?.IsLoggedIn ?? false) || string.IsNullOrWhiteSpace(song.Id))
				{
					SafeInvoke(delegate
					{
						MessageBox.Show(this, L.T("This song is on a paid album. Sign in or register in the NetEase Cloud Music app, buy the album, then sign in here and try again."), L.T("Purchase required"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
					});
					UpdateStatusBar(L.T("Cannot play this song until the album is purchased."));
				}
				else if (await ShowPurchaseLinkDialogAsync(song, cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
				{
					UpdateStatusBar(L.T("The official purchase page is open. Complete your purchase and try playing the song again."));
				}
				else
				{
					UpdateStatusBar(L.T("Purchase canceled"));
				}
				return;
			default:
				UpdateLoadingState(isLoading: false, L.T("Could not get playback link"), playRequestVersion);
				loadingStateActive = false;
				SafeInvoke(delegate
				{
					MessageBox.Show(this, L.T("Could not get a playback link. Try another song."), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
				});
				UpdateStatusBar(L.T("Could not get playback link"));
				return;
			}
			if (!playResult)
			{
				if (cancellationToken.IsCancellationRequested || !IsCurrentPlayRequest(playRequestVersion)) return;
				UpdateLoadingState(isLoading: false, L.T("Playback failed"), playRequestVersion);
				loadingStateActive = false;
				AnnouncePlaybackFailure();
				return;
			}
			if (!IsPlaybackRequestCurrent(playRequestVersion, cancellationToken) ||
				!ReferenceEquals(_audioEngine.CurrentSong, song)) return;
			Interlocked.Exchange(ref _committedPlayRequestVersion, playRequestVersion);
			_positionCoordinator?.ResetForTrack(song.Id);
			PreparePlaybackReportingForNextSong(song);
			ResetTrackLyrics();
			Debug.WriteLine("[MainForm] 新音频流已开始，已切换播放位置、上报上下文和歌词上下文");
			if (_seekManager != null)
			{
				if (_audioEngine.CurrentCacheManager != null)
				{
					Debug.WriteLine("[MainForm] ⭐⭐⭐ 设置 SeekManager 为缓存流模式 ⭐⭐⭐");
					Debug.WriteLine($"[MainForm] CacheManager 大小: {_audioEngine.CurrentCacheManager.TotalSize:N0} bytes");
					_seekManager.SetCacheStream(_audioEngine.CurrentCacheManager);
				}
				else
				{
					Debug.WriteLine("[MainForm] ⚠\ufe0f 设置 SeekManager 为直接流模式（不支持任意跳转）");
					_seekManager.SetDirectStream();
				}
			}
			else
			{
				Debug.WriteLine("[MainForm] ⚠\ufe0f SeekManager 为 null，无法设置流模式");
			}
			if (loadingStateActive)
			{
				string statusText = (song.IsTrial ? (L.F($"Now playing: {song.Name} [preview]")) : (L.F($"Now playing: {song.Name}")));
				UpdateLoadingState(isLoading: false, statusText, playRequestVersion);
				loadingStateActive = false;
			}
			else
			{
				string statusText2 = (song.IsTrial ? (L.F($"Now playing: {song.Name} [preview]")) : (L.F($"Now playing: {song.Name}")));
				UpdateStatusBar(statusText2);
			}
			SafeInvoke(delegate
			{
				string text = (song.IsTrial ? (L.F($"{song.Name} (preview)")) : song.Name);
				currentSongLabel.Text = text + " - " + song.Artist;
				playPauseButton.Text = BuildPlayPauseButtonText(PlaybackState.Playing, song);
				Debug.WriteLine("[PlaySongDirect] 播放成功，按钮设置为: " + playPauseButton.Text);
			});
			SafeInvoke(delegate
			{
				if (cancellationToken.IsCancellationRequested || !ReferenceEquals(_audioEngine?.CurrentSong, song)) return;
				SyncPlayPauseButtonText();
				UpdatePlayButtonDescription(song);
				UpdateTrayIconTooltip(song);
				if (!base.Visible && !isAutoPlayback)
				{
					ShowTrayBalloonTip(song);
				}
			});
			BeginPlaybackReportingSession(song);
			if (song.IsTrial)
			{
				Task.Run(delegate
				{
					bool flag = TtsHelper.SpeakText(L.T("[Preview]"), interrupt: true, suppressGlobalInterrupt: true);
					Debug.WriteLine("[TTS] 试听提示: " + (flag ? "成功" : "失败"));
				});
			}
			LoadLyrics(song, cancellationToken);
			// The room commits its cursor and mode after the transport update succeeds.
			// Predicting here would resolve the previous cursor's successor.
			if (!fromRoom)
			{
				SafeInvoke(delegate
				{
					if (!cancellationToken.IsCancellationRequested && ReferenceEquals(_audioEngine?.CurrentSong, song))
						RefreshNextSongPreload();
				});
				PersistPlaybackState();
			}
		}
		catch (OperationCanceledException)
		{
			Debug.WriteLine("[MainForm] 播放请求被取消");
			UpdateLoadingState(isLoading: false, L.T("Playback canceled"), playRequestVersion);
		}
		catch (Exception ex6) when (!fromRoom)
		{
			Exception ex7 = ex6;
			Exception ex8 = ex7;
			if (!cancellationToken.IsCancellationRequested)
			{
                                Debug.WriteLine("[MainForm ERROR] PlaySongDirect 异常: " + ex8.Message);
                                Debug.WriteLine("[MainForm ERROR] 堆栈: " + ex8.StackTrace);
                                UpdateLoadingState(isLoading: false, L.T("Playback failed"), playRequestVersion);
                                MessageBox.Show(L.F($"Playback failed. {ex8.Message}"), L.T("Error"), MessageBoxButtons.OK, MessageBoxIcon.Hand);
                                AnnouncePlaybackFailure(ex8.Message);
                        }
                }
		finally
		{
			// Resolution may exit before the engine accepts ownership of a consumed preload.
			if (preloadedData != null) await Task.Run(preloadedData.Dispose).ConfigureAwait(false);
			if (loadingStateActive)
			{
				UpdateLoadingState(isLoading: false, null, playRequestVersion);
			}
		}
	}

	private Task PlayPreviousAsync() => MoveInQueueAsync(isNext: false, isManual: true);

	private Task PlayNextAsync(bool isManual = true) => MoveInQueueAsync(isNext: true, isManual);

	private async Task MoveInQueueAsync(bool isNext, bool isManual)
	{
		if (_isFormClosing || _isApplicationExitRequested || _audioEngine == null) return;
		if (!isManual && (FollowingRoomQueue || Volatile.Read(ref _queueMoveCancellation) != null)) return;
		using var move = new CancellationTokenSource();
		ReplacePendingQueueMove(move);
		try
		{
			SongInfo currentSong = _audioEngine.CurrentSong;
			PlayMode mode = ResolveEffectivePlayModeForPlayback(_audioEngine.PlayMode, currentSong);
			if (isNext && mode != PlayMode.LoopOne)
			{
				await EnsurePersonalFmQueueExpandedForNextAsync(currentSong, requireImmediateNext: true, move.Token);
				move.Token.ThrowIfCancellationRequested();
			}
			if (isManual)
			{
				if (mode == PlayMode.Random) ExpandShuffleQueueFromCurrentView();
				if (currentSong != null) _playbackQueue.SynchronizeCurrent(currentSong, _currentViewSource);
				await PlayManualDirectionalAsync(isNext, mode, move.Token);
				return;
			}

			var result = _playbackQueue.MoveNext(mode, isManual: false, _currentViewSource);
			bool personalFm = mode == PlayMode.Sequential && IsPersonalFmPlaybackActive(currentSong);
			if (result.ReachedBoundary && !result.QueueEmpty && personalFm)
			{
				await EnsurePersonalFmQueueExpandedForNextAsync(currentSong, requireImmediateNext: true, move.Token);
				move.Token.ThrowIfCancellationRequested();
				result = _playbackQueue.MoveNext(mode, isManual: false, _currentViewSource);
			}
			if (result.HasSong)
			{
				await ExecutePlayNextResultAsync(result);
			}
			else if (result.QueueEmpty)
			{
				UpdateTrayIconTooltip(null);
				UpdateStatusBar(L.T("The playback queue is empty"));
				currentSongLabel.Text = L.T("Nothing playing");
				UpdatePlayButtonDescription(null);
			}
			else if (personalFm)
			{
				UpdateStatusBar(L.T("Could not load the next Personal FM song. Try skipping again."));
			}
			else if (mode == PlayMode.Sequential && result.ReachedBoundary)
			{
				_listenTogetherSession?.CompleteSequentialQueue(_lastRoomSongEnded);
				HandleSequentialPlaybackCompleted();
			}
		}
		catch (OperationCanceledException) when (move.IsCancellationRequested) { }
		finally
		{
			Interlocked.CompareExchange(ref _queueMoveCancellation, null, move);
		}
	}

	private async Task PlayManualDirectionalAsync(bool isNext, PlayMode playMode, CancellationToken token)
	{
		SongInfo currentSong = _audioEngine?.CurrentSong;
		HashSet<string> attemptedCandidates = new HashSet<string>(StringComparer.Ordinal);
		int maxAttempts = CalculateManualNavigationLimit();
		for (int attempt = 0; attempt < maxAttempts; attempt = checked(attempt + 1))
		{
			token.ThrowIfCancellationRequested();
			PlaybackMoveResult result = (isNext ? _playbackQueue.MoveNext(playMode, isManual: true, _currentViewSource) : _playbackQueue.MovePrevious(playMode, isManual: true, _currentViewSource));
			if (result.QueueEmpty)
			{
				Debug.WriteLine("[MainForm] Manual navigation stopped: queue is empty");
				if (isNext)
				{
					UpdateTrayIconTooltip(null);
				}
				UpdateStatusBar(L.T("The playback queue is empty"));
				return;
			}
			if (!result.HasSong)
			{
				if (result.ReachedBoundary)
				{
					UpdateStatusBar(isNext ? L.T("Already at the last track") : L.T("Already at the first track"));
				}
				RestoreQueuePosition(currentSong);
				return;
			}

			SongInfo candidate = result.Song;
			string attemptKey = BuildManualNavigationAttemptKey(result);
			if (!attemptedCandidates.Add(attemptKey))
			{
				Debug.WriteLine("[MainForm] Manual navigation loop detected, stop searching: " + attemptKey);
				UpdateStatusBar(L.T("No playable songs found"));
				RestoreQueuePosition(currentSong);
				return;
			}

			if (IsPlaceholderSong(candidate))
			{
				Debug.WriteLine($"[MainForm] Manual navigation hit placeholder candidate, resolve by index: key={attemptKey}");
				if (isNext)
				{
					await ExecutePlayNextResultAsync(result);
				}
				else
				{
					await ExecutePlayPreviousResultAsync(result);
				}
				return;
			}

			ManualNavigationAvailability availability = await PrepareSongForManualNavigationAsync(result, token);
			token.ThrowIfCancellationRequested();
			if (availability == ManualNavigationAvailability.Success)
			{
				if (isNext)
				{
					await ExecutePlayNextResultAsync(result);
				}
				else
				{
					await ExecutePlayPreviousResultAsync(result);
				}
				return;
			}
			string friendlyName = BuildFriendlySongName(candidate);
			if (availability == ManualNavigationAvailability.Missing)
			{
				string message = (string.IsNullOrEmpty(friendlyName) ? L.T("Skipped a song missing from the official catalog") : (L.F($"Skipped {friendlyName}. It is missing from the official catalog.")));
				UpdateStatusBar(message);
				Debug.WriteLine("[MainForm] Manual " + (isNext ? "next" : "previous") + " skipped missing song: " + candidate?.Id + " - " + friendlyName);
				RemoveSongFromQueueAndCaches(candidate);
				RestoreQueuePosition(currentSong);
				continue;
			}
			if (string.IsNullOrEmpty(friendlyName))
			{
				UpdateStatusBar(L.T("Could not get playback link"));
			}
			else
			{
				UpdateStatusBar(L.F($"Could not get a playback link. {friendlyName}"));
			}
			Debug.WriteLine("[MainForm] Manual navigation failed to get playback URL: " + candidate?.Id);
			RestoreQueuePosition(currentSong);
			return;
		}
		UpdateStatusBar(L.T("No playable songs found"));
		RestoreQueuePosition(currentSong);
	}

	private void RestoreQueuePosition(SongInfo currentSong)
	{
		if (currentSong != null && _playbackQueue != null)
		{
			_playbackQueue.SynchronizeCurrent(currentSong, _currentViewSource);
		}
	}

	private int CalculateManualNavigationLimit()
	{
		return Math.Max(6, _playbackQueue.QueueCount + _playbackQueue.InjectionChain.Count + 3);
	}

	private static string BuildManualNavigationAttemptKey(PlaybackMoveResult moveResult)
	{
		if (moveResult?.Song == null)
		{
			return "none";
		}

		if (!string.IsNullOrWhiteSpace(moveResult.Song.Id))
		{
			return "id:" + moveResult.Song.Id;
		}

		return moveResult.Route switch
		{
			PlaybackRoute.Queue => "queue:" + moveResult.QueueIndex,
			PlaybackRoute.ReturnToQueue => "return:" + moveResult.QueueIndex,
			PlaybackRoute.Injection => "injection:" + moveResult.InjectionIndex,
			PlaybackRoute.PendingInjection => "pending:" + moveResult.InjectionIndex,
			_ => "song:" + (moveResult.Song.Name ?? string.Empty)
		};
	}

	private async Task<ManualNavigationAvailability> PrepareSongForManualNavigationAsync(PlaybackMoveResult moveResult, CancellationToken token)
	{
		if (moveResult?.Song == null)
		{
			return ManualNavigationAvailability.Failed;
		}

		SongInfo song = moveResult.Song;
		QualityLevel selectedQuality = SelectedPlaybackQuality;

		using var resolveCts = CancellationTokenSource.CreateLinkedTokenSource(token);
		resolveCts.CancelAfter(TimeSpan.FromSeconds(20));
		try
		{
			SongResolveResult resolveResult = await ResolveSongPlaybackAsync(song, selectedQuality, resolveCts.Token, suppressStatusUpdates: true).ConfigureAwait(continueOnCapturedContext: false);
			switch (resolveResult.Status)
			{
			case SongResolveStatus.Success:
				Debug.WriteLine($"[MainForm] Manual navigation resolve success: {song.Id}, unblock={resolveResult.UsedUnblock}");
				return ManualNavigationAvailability.Success;
			case SongResolveStatus.NotAvailable:
				return ManualNavigationAvailability.Missing;
			case SongResolveStatus.PaidAlbumNotPurchased:
				Debug.WriteLine("[MainForm] Manual navigation stopped by paid album restriction: " + song.Id);
				return ManualNavigationAvailability.Failed;
			case SongResolveStatus.Canceled:
				Debug.WriteLine("[MainForm] Manual navigation resolve canceled: " + song.Id);
				return ManualNavigationAvailability.Failed;
			default:
				Debug.WriteLine("[MainForm] Manual navigation resolve failed: " + song.Id);
				return ManualNavigationAvailability.Failed;
			}
		}
		catch (OperationCanceledException)
		{
			Debug.WriteLine("[MainForm] Manual navigation resolve timeout/canceled: " + song.Id);
			return ManualNavigationAvailability.Failed;
		}
		catch (Exception ex)
		{
			Debug.WriteLine("[MainForm] Manual navigation resolve exception: " + ex.Message);
			return ManualNavigationAvailability.Failed;
		}
	}

	private static string BuildFriendlySongName(SongInfo song)
	{
		if (song == null)
		{
			return string.Empty;
		}
		string text = song.Name ?? string.Empty;
		if (!string.IsNullOrWhiteSpace(song.Artist))
		{
			return text + " - " + song.Artist;
		}
		return text;
	}

	private async Task ExecutePlayPreviousResultAsync(PlaybackMoveResult result)
	{
		if (result?.Song != null)
		{
			int? queueIndexHint = null;
			switch (result.Route)
			{
			case PlaybackRoute.Injection:
				UpdateFocusForInjection(result.Song, result.InjectionIndex);
				break;
			case PlaybackRoute.Queue:
			case PlaybackRoute.ReturnToQueue:
				queueIndexHint = result.QueueIndex;
				UpdateFocusForQueue(result.QueueIndex, result.Song);
				break;
			}
			await PlaySongDirectWithCancellation(result.Song, isAutoPlayback: true, requestedQuality: null, queueIndexHint: queueIndexHint);
		}
	}

	private async Task ExecutePlayNextResultAsync(PlaybackMoveResult result)
	{
		if (result?.Song == null)
		{
			Debug.WriteLine("[MainForm] ExecutePlayNextResultAsync received null song");
			return;
		}

		int? queueIndexHint = null;
		switch (result.Route)
		{
		case PlaybackRoute.PendingInjection:
			UpdateFocusForInjection(result.Song, result.InjectionIndex);
			await PlaySongDirectWithCancellation(result.Song, isAutoPlayback: true);
			if (ReferenceEquals(_audioEngine?.CurrentSong, result.Song))
				UpdateStatusBar(L.F($"Playing next: {result.Song.Name} - {result.Song.Artist}"));
			break;
		case PlaybackRoute.Injection:
			UpdateFocusForInjection(result.Song, result.InjectionIndex);
			await PlaySongDirectWithCancellation(result.Song, isAutoPlayback: true);
			break;
		case PlaybackRoute.Queue:
		case PlaybackRoute.ReturnToQueue:
			queueIndexHint = result.QueueIndex;
			UpdateFocusForQueue(result.QueueIndex, result.Song);
			await PlaySongDirectWithCancellation(result.Song, isAutoPlayback: true, requestedQuality: null, queueIndexHint: queueIndexHint);
			break;
		default:
			Debug.WriteLine("[MainForm] ExecutePlayNextResultAsync unmatched route");
			break;
		}
	}

	private void HandleSequentialPlaybackCompleted()
	{
		SafeInvoke(delegate
		{
			ResetTrackLyrics();
			SyncPlayPauseButtonText();
			currentSongLabel.Text = L.T("Nothing playing");
			UpdateStatusBar(L.T("Reached the end of the queue"));
			UpdatePlayButtonDescription(null);
			UpdateTrayIconTooltip(null);
		});
	}

	private bool RemoveSongFromQueueAndCaches(SongInfo song)
	{
		if (song == null)
		{
			return false;
		}
		return _playbackQueue.RemoveSongById(song.Id);
	}

	private void HandleSongResourceNotFoundDuringPlayback(SongInfo song, bool isAutoPlayback, long requestVersion, CancellationToken token)
	{
		if (song != null)
		{
			song.IsAvailable = false;
			// Post automatic skips to unwind the previous request before moving again.
			if (base.InvokeRequired || isAutoPlayback) BeginInvoke(ExecuteOnUiThread);
			else ExecuteOnUiThread();
		}
		void ExecuteOnUiThread()
		{
			if (_isFormClosing || token.IsCancellationRequested || !IsPlaybackRequestCurrent(requestVersion, token)) return;
			string text = song.Name;
			if (!string.IsNullOrWhiteSpace(song.Artist))
			{
				text = song.Name + " - " + song.Artist;
			}
			bool wasInsertion = _playbackQueue.IsInInjection;
			bool removed = RemoveSongFromQueueAndCaches(song);
			Debug.WriteLine($"[MainForm] RemoveSongById({song.Id}) => {removed}");
			if (isAutoPlayback)
			{
				string message = (string.IsNullOrEmpty(text) ? L.T("Skipped an unavailable song missing from the official catalog") : (L.F($"Skipped {text}. It is missing from the official catalog.")));
				UpdateStatusBar(message);
				Debug.WriteLine("[MainForm] 跳过缺失歌曲(自动): " + song.Id + " - " + text);
				if (removed && (wasInsertion || _audioEngine?.PlayMode != PlayMode.LoopOne) &&
					(_playbackQueue.QueueCount > 0 || _playbackQueue.HasPendingInjection || _playbackQueue.IsInInjection))
				{
					PlayNextAsync(isManual: false).SafeFireAndForget("Auto skip missing");
				}
				else
				{
					_audioEngine?.Stop();
					playPauseButton.Text = L.T("Play");
					UpdateTrayIconTooltip(null);
				}
			}
			else
			{
				string message2 = (string.IsNullOrEmpty(text) ? L.T("This song is missing from the official catalog or has been removed.") : (L.F($"Cannot play {text}. It is missing from the official catalog.")));
				UpdateStatusBar(message2);
				Debug.WriteLine("[MainForm] 无法播放缺失歌曲(手动): " + song.Id + " - " + text);
				if (base.Visible)
				{
					string text2 = (string.IsNullOrEmpty(text) ? L.T("This song is missing from the NetEase catalog or has been removed.") : (L.F($"{text} is missing from the NetEase catalog or has been removed.")));
					MessageBox.Show(L.F($"{text2}\n\nTry playing a different song."), L.T("Song unavailable"), MessageBoxButtons.OK, MessageBoxIcon.Asterisk);
				}
				SyncPlayPauseButtonText();
				SongInfo songInfo = _audioEngine?.CurrentSong;
				if (songInfo != null)
				{
					UpdateTrayIconTooltip(songInfo);
					string message3 = (songInfo.IsTrial ? (L.F($"Now playing: {songInfo.Name} - {songInfo.Artist} [preview]")) : (L.F($"Now playing: {songInfo.Name} - {songInfo.Artist}")));
					UpdateStatusBar(message3);
				}
				else
				{
					UpdateTrayIconTooltip(null);
				}
			}
		}
	}

	private void UpdateFocusForQueue(int queueIndex, SongInfo? expectedSong = null)
	{
		string queueSource = _playbackQueue?.QueueSource ?? string.Empty;
		if (IsPersonalFmViewSource(queueSource))
		{
			UpdatePersonalFmPlaybackFocus(expectedSong, queueIndex, triggerBackgroundExpansion: true);
		}
		if (!IsFocusFollowPlaybackEnabled())
		{
			return;
		}
		bool viewMatched = IsSameViewSourceForFocus(queueSource, _currentViewSource);
		int focusIndex = queueIndex;
		if (expectedSong != null && _currentSongs != null && _currentSongs.Count > 0)
		{
			bool queueIndexInRange = queueIndex >= 0 && queueIndex < _currentSongs.Count;
			if (queueIndexInRange)
			{
				SongInfo queueSong = _currentSongs[queueIndex];
				if (IsPlaceholderSong(expectedSong))
				{
					focusIndex = queueIndex;
				}
				else if (!string.IsNullOrWhiteSpace(expectedSong.Id) && queueSong != null && string.Equals(queueSong.Id, expectedSong.Id, StringComparison.OrdinalIgnoreCase))
				{
					focusIndex = queueIndex;
				}
				else if (expectedSong.IsCloudSong && !string.IsNullOrWhiteSpace(expectedSong.CloudSongId) && queueSong != null && queueSong.IsCloudSong && string.Equals(queueSong.CloudSongId, expectedSong.CloudSongId, StringComparison.OrdinalIgnoreCase))
				{
					focusIndex = queueIndex;
				}
				else
				{
					focusIndex = FindSongIndexInList(_currentSongs, expectedSong);
				}
			}
			else
			{
				focusIndex = FindSongIndexInList(_currentSongs, expectedSong);
			}
		}

		if (viewMatched && resultListView != null && focusIndex >= 0 && focusIndex < resultListView.Items.Count)
		{
			if (expectedSong != null)
			{
				RememberPlaybackFocusForSource(queueSource, expectedSong, queueIndex);
			}
			_lastListViewFocusedIndex = focusIndex;
			if (base.Visible)
			{
				ListViewItem listViewItem = resultListView.Items[focusIndex];
				listViewItem.Selected = true;
				listViewItem.Focused = true;
				resultListView.EnsureVisible(focusIndex);
			}
			Debug.WriteLine($"[MainForm] Focus followed (queue): queueIndex={queueIndex}, viewIndex={focusIndex}, source={queueSource}, visible={base.Visible}");
		}
		else
		{
			if (viewMatched && expectedSong != null && queueIndex >= 0)
			{
				RememberPlaybackFocusForSource(queueSource, expectedSong, queueIndex);
			}

			Debug.WriteLine(string.Format("[MainForm] Focus not followed: queueSource={0}, currentView={1}, queueIndex={2}, expectedSong={3}", queueSource, _currentViewSource, queueIndex, expectedSong?.Id ?? expectedSong?.CloudSongId ?? "null"));
		}
	}

	private void UpdateFocusForInjection(SongInfo song, int viewIndex)
	{
		if (song == null)
		{
			return;
		}

		string source = string.Empty;
		if (!_playbackQueue.TryGetInjectionSource(song.Id, out source) || string.IsNullOrWhiteSpace(source))
		{
			source = song.ViewSource ?? string.Empty;
		}
		if (IsPersonalFmViewSource(source))
		{
			UpdatePersonalFmPlaybackFocus(song, queueIndex: -1, triggerBackgroundExpansion: true);
		}
		if (!IsFocusFollowPlaybackEnabled())
		{
			return;
		}

		if (IsSameViewSourceForFocus(source, _currentViewSource))
		{
			RememberPlaybackFocusForSource(source, song);
			int num = -1;
			if (_currentSongs != null)
			{
				for (int i = 0; i < _currentSongs.Count; i = checked(i + 1))
				{
					if (_currentSongs[i]?.Id == song.Id)
					{
						num = i;
						break;
					}
				}
			}

			if (num >= 0 && resultListView != null && num < resultListView.Items.Count)
			{
				_lastListViewFocusedIndex = num;
				if (base.Visible)
				{
					ListViewItem listViewItem = resultListView.Items[num];
					listViewItem.Selected = true;
					listViewItem.Focused = true;
					resultListView.EnsureVisible(num);
				}
				Debug.WriteLine($"[MainForm] Focus followed (injection): viewIndex={num}, injectionIndex={viewIndex}, visible={base.Visible}, source={source}");
			}
			else
			{
				Debug.WriteLine($"[MainForm] Focus pending (injection): source={source}, currentView={_currentViewSource}, song={(song.Id ?? song.CloudSongId ?? "null")}");
			}
		}
		else
		{
			Debug.WriteLine($"[MainForm] Focus not followed (injection): source={source}, currentView={_currentViewSource}, song={(song.Id ?? song.CloudSongId ?? "null")}");
		}
	}

	private void InitializePlaybackReportingService()
	{
		if (_apiClient != null)
		{
			if (_playbackReportingService == null)
			{
				_playbackReportingService = new PlaybackReportingService(_apiClient, _config?.PlaybackReportingEnabled ?? true);
			}
			_playbackReportingService.UpdateSettings(_config);
		}
	}

	private bool _reportingCloseStarted;
	private bool _reportingCloseCompleted;

	private bool DeferCloseForPlaybackReporting(FormClosingEventArgs e)
	{
		if (_reportingCloseCompleted || _playbackReportingService == null) return false;
		e.Cancel = true;
		if (_reportingCloseStarted) return true;
		_reportingCloseStarted = true;
		_isFormClosing = true;
		CompleteActivePlaybackSession(PlaybackEndReason.Stopped);
		_ = FinishPlaybackReportingCloseAsync();
		return true;
	}

	private async Task FinishPlaybackReportingCloseAsync()
	{
		try
		{
			if (_playbackReportingService != null)
				await _playbackReportingService.DrainAsync(TimeSpan.FromSeconds(2));
		}
		catch (Exception ex) { Debug.WriteLine($"[PlaybackReporting] Close drain: {ex.GetType().Name}"); }
		finally
		{
			_reportingCloseCompleted = true;
			if (!IsDisposed && IsHandleCreated) BeginInvoke(new Action(Close));
		}
	}

	private void PreparePlaybackReportingForNextSong(SongInfo? nextSong)
	{
		if (nextSong != null)
		{
			PlaybackReportContext activePlaybackReport;
			lock (_playbackReportingLock)
			{
				activePlaybackReport = _activePlaybackReport;
			}
			if (activePlaybackReport != null && !string.Equals(activePlaybackReport.SongId, nextSong.Id, StringComparison.OrdinalIgnoreCase))
			{
				CompleteActivePlaybackSession(PlaybackEndReason.Interrupted);
			}
		}
	}

	private void BeginPlaybackReportingSession(SongInfo? song)
	{
		if (song == null || !CanReportPlayback(song))
		{
			ClearPlaybackReportingSession();
			return;
		}
		PlaybackSourceContext source = BuildPlaybackSourceContext(song);
		int durationSeconds = NormalizeDurationSeconds(song);
		string resourceType = (song.IsPodcastEpisode ? "djprogram" : "song");
		string contentOverride = (song.IsPodcastEpisode ? BuildPodcastContentOverride(song) : null);
		PlaybackReportContext playbackReportContext = new PlaybackReportContext(song.Id, song.Name ?? string.Empty, song.Artist ?? string.Empty, source, durationSeconds, song.IsTrial, resourceType)
		{
			StartedAt = DateTimeOffset.UtcNow,
			ContentOverride = contentOverride
		};
		lock (_playbackReportingLock)
		{
			_activePlaybackReport = playbackReportContext;
		}
		_playbackReportingService?.ReportSongStarted(playbackReportContext);
	}

	private void CompleteActivePlaybackSession(PlaybackEndReason reason, string? expectedSongId = null)
	{
		PlaybackReportContext activePlaybackReport;
		lock (_playbackReportingLock)
		{
			activePlaybackReport = _activePlaybackReport;
			if (activePlaybackReport == null || (!string.IsNullOrWhiteSpace(expectedSongId) && !string.Equals(activePlaybackReport.SongId, expectedSongId, StringComparison.OrdinalIgnoreCase)))
			{
				return;
			}
			if (activePlaybackReport.HasCompleted)
			{
				_activePlaybackReport = null;
				return;
			}
			activePlaybackReport.HasCompleted = true;
			activePlaybackReport.PlayedSeconds = DeterminePlaybackSeconds(activePlaybackReport);
			_activePlaybackReport = null;
		}
		_playbackReportingService?.ReportSongCompleted(activePlaybackReport, reason);
	}

	private double DeterminePlaybackSeconds(PlaybackReportContext session)
	{
		return Math.Max(0, session.PlayedSeconds);
	}

	private void ObservePlaybackReportingPosition(TimeSpan position)
	{
		lock (_playbackReportingLock)
		{
			var session = _activePlaybackReport;
			if (session == null || _audioEngine?.CurrentSong?.Id != session.SongId) return;
			session.Observe(position.TotalSeconds, _audioEngine.GetPlaybackState() == PlaybackState.Playing, Stopwatch.GetTimestamp());
		}
	}

	private void ClearPlaybackReportingSession()
	{
		lock (_playbackReportingLock)
		{
			_activePlaybackReport = null;
		}
	}

	private bool CanReportPlayback(SongInfo song)
	{
		if (song == null)
		{
			return false;
		}
		if (_playbackReportingService == null || !_playbackReportingService.IsEnabled)
		{
			return false;
		}
		return _accountState?.IsLoggedIn ?? false;
	}

	private PlaybackSourceContext BuildPlaybackSourceContext(SongInfo song)
	{
		string source = "list";
		string sourceId = null;
		if (song.IsPodcastEpisode || IsPodcastEpisodeView())
		{
			long num = ResolvePodcastRadioId(song);
			if (num > 0)
			{
				sourceId = num.ToString(CultureInfo.InvariantCulture);
			}
			else
			{
				string podcastRadioName = song.PodcastRadioName;
				if (!string.IsNullOrWhiteSpace(podcastRadioName))
				{
					sourceId = podcastRadioName;
				}
			}
			return new PlaybackSourceContext("djradio", sourceId);
		}
		if (_currentPlaylist != null && !string.IsNullOrWhiteSpace(_currentPlaylist.Id))
		{
			source = "list";
			sourceId = _currentPlaylist.Id;
		}
		else if (!string.IsNullOrWhiteSpace(song.AlbumId))
		{
			source = "album";
			sourceId = song.AlbumId;
		}
		else if (!string.IsNullOrWhiteSpace(_currentViewSource))
		{
			string[] array = _currentViewSource.Split(new char[1] { ':' }, 2, StringSplitOptions.RemoveEmptyEntries);
			if (array.Length == 2)
			{
				sourceId = array[1];
				source = ((array[0].IndexOf("album", StringComparison.OrdinalIgnoreCase) >= 0) ? "album" : "list");
			}
		}
		return new PlaybackSourceContext(source, sourceId);
	}

	private long ResolvePodcastRadioId(SongInfo song)
	{
		if (song.PodcastRadioId > 0)
		{
			return song.PodcastRadioId;
		}
		PodcastRadioInfo currentPodcast = _currentPodcast;
		if (currentPodcast != null && currentPodcast.Id > 0)
		{
			return _currentPodcast.Id;
		}
		if (!string.IsNullOrWhiteSpace(_currentViewSource) && _currentViewSource.StartsWith("podcast:", StringComparison.OrdinalIgnoreCase))
		{
			string[] array = _currentViewSource.Split(new char[1] { ':' }, StringSplitOptions.RemoveEmptyEntries);
			if (array.Length >= 2 && long.TryParse(array[1], out var result))
			{
				return result;
			}
		}
		return 0L;
	}

	private string? BuildPodcastContentOverride(SongInfo song)
	{
		if (song == null)
		{
			return null;
		}
		long num = song.PodcastProgramId;
		if (num <= 0 && long.TryParse(song.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result))
		{
			num = result;
		}
		if (num <= 0)
		{
			return null;
		}
		return $"id={num}";
	}

	private int NormalizeDurationSeconds(SongInfo song)
	{
		if (song == null)
		{
			return 0;
		}
		int num = song.Duration;
		if (num > 43200)
		{
			num /= 1000;
		}
		if (num <= 0)
		{
			try
			{
				double num2 = _audioEngine?.GetDuration() ?? 0.0;
				if (num2 > 0.0)
				{
					num = checked((int)Math.Round(num2));
				}
			}
			catch
			{
				num = 0;
			}
		}
		if (num <= 0)
		{
			num = 60;
		}
		return num;
	}

	private void InitializeCommandQueueSystem()
	{
	}

	private void DisposeCommandQueueSystem()
	{
	}

	private async Task<CommandResult> ExecuteNextCommandAsync(PlaybackCommand command, CancellationToken ct)
	{
		try
		{
			bool success = false;
			await Task.Run(delegate
			{
				if (base.InvokeRequired)
				{
					Invoke(delegate
					{
                                        PlayNextAsync().SafeFireAndForget("Command queue next");
						success = true;
					});
				}
				else
				{
                                PlayNextAsync().SafeFireAndForget("Command queue next");
					success = true;
				}
			}, ct).ConfigureAwait(continueOnCapturedContext: false);
			return success ? CommandResult.Success : CommandResult.Error(L.T("Could not go to the next track"));
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			return CommandResult.Error(ex3);
		}
	}

	private async Task<CommandResult> ExecutePreviousCommandAsync(PlaybackCommand command, CancellationToken ct)
	{
		try
		{
			bool success = false;
			await Task.Run(delegate
			{
				if (base.InvokeRequired)
				{
					Invoke(delegate
					{
                                        PlayPreviousAsync().SafeFireAndForget("Command queue previous");
						success = true;
					});
				}
				else
				{
                                PlayPreviousAsync().SafeFireAndForget("Command queue previous");
					success = true;
				}
			}, ct).ConfigureAwait(continueOnCapturedContext: false);
			return success ? CommandResult.Success : CommandResult.Error(L.T("Could not go to the previous track"));
		}
		catch (Exception ex)
		{
			Exception ex2 = ex;
			Exception ex3 = ex2;
			return CommandResult.Error(ex3);
		}
	}

	private void OnCommandStateChanged(object sender, CommandStateChangedEventArgs e)
	{
		Debug.WriteLine($"[MainForm] 命令状态变更: {e.Command.Type} - {e.State}");
		SafeInvoke(delegate
		{
			switch (e.State)
			{
			case CommandState.Executing:
				UpdateStatusBarForCommandExecuting(e.Command);
				break;
			case CommandState.Completed:
				UpdateStatusBarForCommandCompleted(e.Command);
				break;
			case CommandState.Cancelled:
				UpdateStatusBar(L.T("Operation canceled"));
				break;
			case CommandState.Failed:
				UpdateStatusBar(L.F($"Operation failed. {(e.Message ?? L.T("Unknown error"))}"));
				break;
			}
		});
	}

	private void OnAudioEngineStateChanged(object sender, PlaybackState newState)
	{
		newState = _audioEngine?.GetPlaybackState() ?? newState;
		PlaybackState oldState;
		lock (_stateCacheLock)
		{
			oldState = _cachedPlaybackState;
			_cachedPlaybackState = newState;
		}

		Debug.WriteLine($"[MainForm] Playback state changed: {oldState} -> {newState}");

		SafeInvoke(delegate
		{
			// A delayed callback must not restore the UI for an older playback state.
			PlaybackState currentState = _audioEngine?.GetPlaybackState() ?? newState;
			UpdateUIForPlaybackState(currentState);
			bool isPlaying = IsPlaybackActiveState(currentState);
			DownloadBandwidthCoordinator.Instance.NotifyPlaybackStateChanged(isPlaying);
			UpdatePlaybackPowerRequests(isPlaying);
		});
	}

	private void OnPlaybackStateChanged(object sender, StateTransitionEventArgs e)
	{
		OnAudioEngineStateChanged(sender, e.NewState);
	}

	private void UpdateStatusBarForCommandExecuting(PlaybackCommand command)
	{
		switch (command.Type)
		{
		case CommandType.Play:
			if (command.Payload is SongInfo songInfo)
			{
				UpdateStatusBar(L.F($"Now playing: {songInfo.Name}"));
			}
			else
			{
				UpdateStatusBar(L.T("Playing…"));
			}
			break;
		case CommandType.Pause:
			UpdateStatusBar(L.T("Pausing…"));
			break;
		case CommandType.Resume:
			UpdateStatusBar(L.T("Resuming playback…"));
			break;
		case CommandType.Seek:
			if (command.Payload is double seconds)
			{
				UpdateStatusBar(L.F($"Jump to {FormatTimeFromSeconds(seconds)}"));
			}
			else
			{
				UpdateStatusBar(L.T("Jumping…"));
			}
			break;
		case CommandType.Next:
			UpdateStatusBar(L.T("Switching to the next track…"));
			break;
		case CommandType.Previous:
			UpdateStatusBar(L.T("Switching to the previous track…"));
			break;
		case CommandType.Stop:
			break;
		}
	}

	private void UpdateStatusBarForCommandCompleted(PlaybackCommand command)
	{
		switch (command.Type)
		{
		case CommandType.Play:
			if (command.Payload is SongInfo songInfo)
			{
				UpdateStatusBar(L.F($"Now playing: {songInfo.Name} - {songInfo.Artist}"));
			}
			else
			{
				UpdateStatusBar(L.T("Now playing"));
			}
			break;
		case CommandType.Pause:
			UpdateStatusBar(L.T("Paused"));
			break;
		case CommandType.Resume:
			UpdateStatusBar(L.T("Now playing"));
			break;
		case CommandType.Seek:
			UpdateStatusBar(L.T("Jump complete"));
			break;
		case CommandType.Next:
		case CommandType.Previous:
			break;
		case CommandType.Stop:
			break;
		}
	}

	private void UpdateUIForPlaybackState(PlaybackState state)
	{
		SongInfo? currentSong = _audioEngine?.CurrentSong;
		switch (state)
		{
		case PlaybackState.Idle:
			playPauseButton.Text = L.T("Play");
			playPauseButton.Enabled = true;
			break;
		case PlaybackState.Loading:
			playPauseButton.Text = AppendTrialMarker(L.T("Loading…", "playback"), currentSong);
			playPauseButton.Enabled = false;
			break;
		case PlaybackState.Buffering:
			playPauseButton.Text = AppendTrialMarker(L.T("Buffering…"), currentSong);
			playPauseButton.Enabled = true;
			break;
		case PlaybackState.Playing:
			playPauseButton.Text = BuildPlayPauseButtonText(PlaybackState.Playing, currentSong);
			playPauseButton.Enabled = true;
			break;
		case PlaybackState.Paused:
			playPauseButton.Text = BuildPlayPauseButtonText(PlaybackState.Paused, currentSong);
			playPauseButton.Enabled = true;
			break;
		case PlaybackState.Stopped:
			playPauseButton.Text = L.T("Play");
			playPauseButton.Enabled = true;
			break;
		}
		UpdateTrayPlayPauseMenuTextForState(state);
		UpdateTrayIconTooltip(currentSong, isPaused: state == PlaybackState.Paused);
		UpdatePlayButtonDescription(currentSong);
		RefreshListenTogetherPlaybackDisplay();
	}

	private static bool IsPlaybackActiveState(PlaybackState state)
	{
		return state == PlaybackState.Playing
			|| state == PlaybackState.Buffering
			|| state == PlaybackState.Loading;
	}

	private void UpdatePlaybackPowerRequests(bool isPlaying)
	{
		bool shouldPreventSleep = isPlaying && _preventSleepDuringPlayback;

		if (!shouldPreventSleep)
		{
			ClearPlaybackPowerRequests();
			return;
		}

		UpdateThreadExecutionState(shouldPreventSleep);

		if (!EnsurePlaybackPowerRequestHandle())
		{
			return;
		}

		UpdatePowerRequest(PowerRequestType.PowerRequestExecutionRequired, shouldPreventSleep, ref _powerRequestSleepActive);
		UpdatePowerRequest(PowerRequestType.PowerRequestDisplayRequired, shouldPreventSleep, ref _powerRequestDisplayActive);
		UpdatePowerRequest(PowerRequestType.PowerRequestSystemRequired, shouldPreventSleep, ref _powerRequestSystemActive);

		if (!_powerRequestSleepActive && !_powerRequestDisplayActive && !_powerRequestSystemActive)
		{
			Debug.WriteLine("[PowerRequest] No active request flags after update; keeping thread execution state only");
		}
	}

	private bool EnsurePlaybackPowerRequestHandle()
	{
		if (_powerRequestHandle != IntPtr.Zero)
		{
			return true;
		}

		if (_powerRequestRetryNotBeforeUtc > DateTime.UtcNow)
		{
			return false;
		}

		const string reason = "Audio playback in progress";
		_powerRequestReasonBuffer = Marshal.StringToHGlobalUni(reason);
		ReasonContext context = new ReasonContext
		{
			Version = POWER_REQUEST_CONTEXT_VERSION,
			Flags = POWER_REQUEST_CONTEXT_SIMPLE_STRING,
			ReasonString = _powerRequestReasonBuffer
		};

		_powerRequestHandle = PowerCreateRequest(ref context);
		if (_powerRequestHandle == IntPtr.Zero || _powerRequestHandle == new IntPtr(-1))
		{
			int error = Marshal.GetLastWin32Error();
			_powerRequestHandle = IntPtr.Zero;
			ReleasePowerRequestReasonBuffer();
			_lastPowerRequestRefreshUtc = DateTime.MinValue;
			RecordPowerRequestInitFailure(error);
			return false;
		}

		_powerRequestInitFailureCount = 0;
		_powerRequestRetryNotBeforeUtc = DateTime.MinValue;
		return true;
	}

	private void RecordPowerRequestInitFailure(int error)
	{
		_powerRequestInitFailureCount = Math.Min(_powerRequestInitFailureCount + 1, 8);
		double backoffSeconds = Math.Min(60.0, Math.Pow(2.0, _powerRequestInitFailureCount - 1));
		_powerRequestRetryNotBeforeUtc = DateTime.UtcNow.AddSeconds(backoffSeconds);
		Debug.WriteLine($"[PowerRequest] Create request failed: {error}, retry in {backoffSeconds:F0}s (attempt {_powerRequestInitFailureCount})");
	}

	private void UpdatePowerRequest(PowerRequestType requestType, bool enable, ref bool activeFlag)
	{
		if (_powerRequestHandle == IntPtr.Zero)
		{
			return;
		}
		if (enable)
		{
			if (activeFlag)
			{
				return;
			}
			if (PowerSetRequest(_powerRequestHandle, requestType))
			{
				activeFlag = true;
				Debug.WriteLine($"[PowerRequest] 已启用 {requestType}");
			}
			else
			{
				int error = Marshal.GetLastWin32Error();
				Debug.WriteLine($"[PowerRequest] 启用 {requestType} 失败: {error}");
			}
		}
		else if (activeFlag)
		{
			if (PowerClearRequest(_powerRequestHandle, requestType))
			{
				activeFlag = false;
				Debug.WriteLine($"[PowerRequest] 已关闭 {requestType}");
			}
			else
			{
				int error = Marshal.GetLastWin32Error();
				Debug.WriteLine($"[PowerRequest] 关闭 {requestType} 失败: {error}");
			}
		}
	}

	private void ClearPlaybackPowerRequests()
	{
		if (_powerRequestHandle == IntPtr.Zero)
		{
			_powerRequestSleepActive = false;
			_powerRequestDisplayActive = false;
			_powerRequestSystemActive = false;
			_lastPowerRequestRefreshUtc = DateTime.MinValue;
			UpdateThreadExecutionState(isPlaying: false);
			return;
		}
		try
		{
			if (_powerRequestSleepActive)
			{
				PowerClearRequest(_powerRequestHandle, PowerRequestType.PowerRequestExecutionRequired);
				_powerRequestSleepActive = false;
			}
			if (_powerRequestDisplayActive)
			{
				PowerClearRequest(_powerRequestHandle, PowerRequestType.PowerRequestDisplayRequired);
				_powerRequestDisplayActive = false;
			}
			if (_powerRequestSystemActive)
			{
				PowerClearRequest(_powerRequestHandle, PowerRequestType.PowerRequestSystemRequired);
				_powerRequestSystemActive = false;
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine("[PowerRequest] 清理失败: " + ex.Message);
		}
		finally
		{
			UpdateThreadExecutionState(isPlaying: false);
			CloseHandle(_powerRequestHandle);
			_powerRequestHandle = IntPtr.Zero;
			ReleasePowerRequestReasonBuffer();
			_lastPowerRequestRefreshUtc = DateTime.MinValue;
		}
	}

	private void UpdateThreadExecutionState(bool isPlaying)
	{
		try
		{
			uint flags = isPlaying
				? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED | ES_DISPLAY_REQUIRED)
				: ES_CONTINUOUS;
			uint result = SetThreadExecutionState(flags);
			if (result == 0)
			{
				int error = Marshal.GetLastWin32Error();
				Debug.WriteLine($"[ExecutionState] 设置失败: {error}");
			}
		}
		catch (Exception ex)
		{
			Debug.WriteLine("[ExecutionState] 设置异常: " + ex.Message);
		}
	}

	private void ReleasePowerRequestReasonBuffer()
	{
		if (_powerRequestReasonBuffer != IntPtr.Zero)
		{
			Marshal.FreeHGlobal(_powerRequestReasonBuffer);
			_powerRequestReasonBuffer = IntPtr.Zero;
		}
	}

}
}
