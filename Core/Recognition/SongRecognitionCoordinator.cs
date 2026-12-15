using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using YTPlayer.Models;

namespace YTPlayer.Core.Recognition
{
    internal sealed record SongRecognitionProgress(string Message, int CapturedSeconds, int MaximumSeconds, int Attempt);
    internal sealed class SongRecognitionException : Exception
    {
        public int Code { get; }
        public SongRecognitionException(int code, string message) : base(L.F($"{message} (error code {code})")) { Code = code; }
    }
    internal interface IAudioFingerprintGenerator
    {
        Task<string> GenerateAsync(byte[] pcmData, int sampleRate, int channels, CancellationToken token);
    }

    internal sealed class SongRecognitionCoordinator
    {
        private readonly IAudioCaptureSource _capture;
        private readonly IAudioFingerprintGenerator _fingerprint;
        private readonly Func<string, double, string, int, CancellationToken, Task<List<SongInfo>>> _match;
        private int _running;

        public SongRecognitionCoordinator(NeteaseApiClient api, AudioCaptureService capture, AudioFingerprintGenerator fingerprint)
            : this(capture, fingerprint, api.RecognizeSongAsync) { }
        internal SongRecognitionCoordinator(IAudioCaptureSource capture, IAudioFingerprintGenerator fingerprint,
            Func<string, double, string, int, CancellationToken, Task<List<SongInfo>>> match)
        { _capture = capture; _fingerprint = fingerprint; _match = match; }
        public IReadOnlyList<AudioInputDeviceInfo> EnumerateDevices() => _capture.EnumerateDevices();

        public async Task<SongRecognitionResult> RecognizeAsync(AudioInputDeviceInfo device, int durationSeconds,
            CancellationToken token, IProgress<SongRecognitionProgress>? progress = null)
        {
            ArgumentNullException.ThrowIfNull(device);
            if (durationSeconds < 3 || durationSeconds > 30) throw new ArgumentOutOfRangeException(nameof(durationSeconds));
            token.ThrowIfCancellationRequested();
            if (Interlocked.CompareExchange(ref _running, 1, 0) != 0) throw new InvalidOperationException(L.T("Song recognition is already running. Wait for it to finish or cancel it first."));
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(50));
            try
            {
                string sessionId = Guid.NewGuid().ToString("N");
                int attempt = 0, failures = 0, captured = 0;
                bool heardSignal = false;
                Exception? lastFailure = null;
                progress?.Report(new(device.IsLoopback ? L.T("Listening to system audio…") : L.T("Listening to the microphone…"), 0, durationSeconds, 0));
                await foreach (byte[] pcm in _capture.CaptureProgressiveAsync(device, durationSeconds, deadline.Token).ConfigureAwait(false))
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    captured = pcm.Length / 16000;
                    byte[] window = SelectFingerprintWindow(pcm);
                    if (!HasSignal(window))
                    {
                        progress?.Report(new(L.T("No music detected yet. Check the audio source and volume…"), captured, durationSeconds, attempt));
                        continue;
                    }
                    heardSignal = true;
                    progress?.Report(new(L.F($"Listened for {captured} seconds. Identifying song…"), captured, durationSeconds, attempt + 1));
                    string fp = await _fingerprint.GenerateAsync(window, 8000, 1, deadline.Token).ConfigureAwait(false);
                    deadline.Token.ThrowIfCancellationRequested();
                    List<SongInfo> matches;
                    try
                    {
                        matches = await _match(fp, window.Length / 16000.0, sessionId, ++attempt, deadline.Token).ConfigureAwait(false);
                        deadline.Token.ThrowIfCancellationRequested();
                        failures = 0; lastFailure = null;
                    }
                    catch (Exception e) when (!deadline.IsCancellationRequested &&
                        (e is HttpRequestException || e is TimeoutException || e is SongRecognitionException { Code: -1 or >= 500 }))
                    {
                        lastFailure = e;
                        if (++failures >= 2) throw;
                        progress?.Report(new(L.T("Recognition service not responding. Still listening. Retrying shortly…"), captured, durationSeconds, attempt));
                        continue;
                    }
                    if (matches.Count > 0) return new SongRecognitionResult(sessionId, matches, captured);
                    progress?.Report(new(L.F($"No match after {captured} seconds. Still listening…"), captured, durationSeconds, attempt));
                }
                deadline.Token.ThrowIfCancellationRequested();
                if (!heardSignal) throw new InvalidOperationException(device.IsLoopback
                    ? L.T("No system audio detected. Check that music is playing on the selected device.") : L.T("No microphone audio detected. Check permissions, mute settings and input volume."));
                if (lastFailure != null) throw lastFailure;
                return new SongRecognitionResult(sessionId, Array.Empty<SongInfo>(), captured);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested && deadline.IsCancellationRequested)
            { throw new TimeoutException(L.T("Song recognition timed out. Check the audio device or connection and try again.")); }
            finally { Interlocked.Exchange(ref _running, 0); }
        }

        internal static byte[] SelectFingerprintWindow(byte[] pcm) => pcm.Length <= AudioFingerprintGenerator.MaximumWindowSeconds * 16000
            ? pcm : pcm.AsSpan(pcm.Length - AudioFingerprintGenerator.MaximumWindowSeconds * 16000).ToArray();

        internal static bool HasSignal(byte[] pcm)
        {
            if (pcm.Length < 2 || pcm.Length % 2 != 0) return false;
            double sum = 0, sumSquares = 0;
            int samples = pcm.Length / 2;
            for (int i = 0; i < pcm.Length; i += 2)
            {
                short sample = System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i, 2));
                sum += sample; sumSquares += (double)sample * sample;
            }
            // Reject digital silence/DC only; preserve quiet music instead of noise-gating it.
            return sumSquares / samples - Math.Pow(sum / samples, 2) >= 1;
        }
    }
}
