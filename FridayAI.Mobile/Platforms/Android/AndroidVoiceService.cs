#if ANDROID
using System.Collections.Concurrent;
using Android.Content;
using Android.OS;
using Android.Runtime;
using Android.Speech;
using Android.Speech.Tts;
using AndroidTts = Android.Speech.Tts.TextToSpeech;
using AndroidVoice = Android.Speech.Tts.Voice;

namespace FridayAI.Mobile.Services;

/// <summary>
/// Native Android SpeechRecognizer + Native Android TextToSpeech service for persistent hands-free Voice Mode.
/// Selects warm neural/high-quality English voices and applies matured pitch/rate emotional prosody per sentence.
/// Always manages SpeechRecognizer lifecycle on Android MainThread.
/// </summary>
public sealed class AndroidVoiceService : Java.Lang.Object, IVoiceService, IRecognitionListener
{
    private SpeechRecognizer? _recognizer;
    private AndroidTts? _tts;
    private TtsProgressBridge? _ttsListener;
    private Task<bool>? _ttsInitTask;
    private CancellationTokenSource? _speakCts;
    private readonly SemaphoreSlim _ttsGate = new(1, 1);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pendingUtterances = new();
    private bool _expectingResult;
    private bool _disposed;

    public bool IsSpeechRecognitionSupported
        => SpeechRecognizer.IsRecognitionAvailable(Android.App.Application.Context);

    public bool IsListening { get; private set; }
    public bool IsSpeaking { get; private set; }

    public event EventHandler<string>? PartialTranscriptReceived;
    public event EventHandler<string>? FinalTranscriptReceived;
    public event EventHandler<string>? RecoverableSilence;
    public event EventHandler<(string Message, bool PermissionDenied)>? RecognitionError;

    public async Task<bool> EnsureMicrophonePermissionAsync()
    {
        var status = await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var current = await Permissions.CheckStatusAsync<Permissions.Microphone>();
            if (current != PermissionStatus.Granted)
            {
                current = await Permissions.RequestAsync<Permissions.Microphone>();
            }
            return current;
        });

        return status == PermissionStatus.Granted;
    }

    public Task<bool> StartListeningAsync()
    {
        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            if (_disposed) return false;

            var ctx = Android.App.Application.Context;
            if (!SpeechRecognizer.IsRecognitionAvailable(ctx))
            {
                RecognitionError?.Invoke(this, ("Google/Android Speech Recognition service is unavailable on this device.", false));
                return false;
            }

            try
            {
                DestroyRecognizerOnMainThread();

                _recognizer = SpeechRecognizer.CreateSpeechRecognizer(ctx);
                if (_recognizer is null)
                {
                    RecognitionError?.Invoke(this, ("Could not initialize Android SpeechRecognizer on this device.", false));
                    return false;
                }
                _recognizer.SetRecognitionListener(this);

                var intent = new Intent(RecognizerIntent.ActionRecognizeSpeech);
                intent.PutExtra(RecognizerIntent.ExtraLanguageModel, RecognizerIntent.LanguageModelFreeForm);
                intent.PutExtra(RecognizerIntent.ExtraLanguage, Java.Util.Locale.Default?.ToLanguageTag() ?? "en-US");
                intent.PutExtra(RecognizerIntent.ExtraPartialResults, true);
                intent.PutExtra(RecognizerIntent.ExtraMaxResults, 3);
                intent.PutExtra(RecognizerIntent.ExtraSpeechInputMinimumLengthMillis, 1200L);
                intent.PutExtra(RecognizerIntent.ExtraSpeechInputCompleteSilenceLengthMillis, 1600L);
                intent.PutExtra(RecognizerIntent.ExtraSpeechInputPossiblyCompleteSilenceLengthMillis, 1200L);

                _expectingResult = true;
                IsListening = true;
                _recognizer.StartListening(intent);
                return true;
            }
            catch (Exception ex)
            {
                IsListening = false;
                _expectingResult = false;
                RecognitionError?.Invoke(this, ($"Could not start Android microphone listener: {ex.Message}", false));
                return false;
            }
        });
    }

    public Task StopListeningAsync()
    {
        return MainThread.InvokeOnMainThreadAsync(() =>
        {
            _expectingResult = false;
            IsListening = false;
            DestroyRecognizerOnMainThread();
        });
    }

    public async Task SpeakAsync(string text, CancellationToken ct = default)
    {
        var segments = MobileVoiceProsody.BuildSegments(text);
        if (segments.Count == 0) return;

        await _ttsGate.WaitAsync(ct);
        try
        {
            _speakCts?.Cancel();
            _speakCts?.Dispose();
            _speakCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var token = _speakCts.Token;

            IsSpeaking = true;

            bool nativeReady = await EnsureNativeTtsInitializedAsync(token);
            if (nativeReady && _tts is not null)
            {
                await SpeakExpressiveAndroidAsync(segments, token);
                return;
            }

            // Fallback to MAUI TextToSpeech with warmer pitch if native TTS init fails
            var locales = await Microsoft.Maui.Media.TextToSpeech.Default.GetLocalesAsync();
            var enLocale = locales.FirstOrDefault(l =>
                l.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));

            var options = new SpeechOptions
            {
                Locale = enLocale,
                Pitch = MobileVoiceProsody.MatureBasePitch,
                Volume = 1.0f
            };

            await Microsoft.Maui.Media.TextToSpeech.Default.SpeakAsync(text, options, token);
        }
        catch (System.OperationCanceledException)
        {
            // Expected when user stops speaking or disables Voice Mode
        }
        finally
        {
            IsSpeaking = false;
            _ttsGate.Release();
        }
    }

    public void StopSpeaking()
    {
        try
        {
            _speakCts?.Cancel();
        }
        catch
        {
            // Ignore cancellation race
        }

        try
        {
            _tts?.Stop();
        }
        catch
        {
            // Ignore engine stop race
        }

        foreach (var kvp in _pendingUtterances)
        {
            if (_pendingUtterances.TryRemove(kvp.Key, out var tcs))
                tcs.TrySetCanceled();
        }
    }

    private Task<bool> EnsureNativeTtsInitializedAsync(CancellationToken ct)
    {
        if (_ttsInitTask is { IsCompletedSuccessfully: true } && _ttsInitTask.Result)
            return _ttsInitTask;

        var initTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ttsInitTask = initTcs.Task;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_disposed)
            {
                initTcs.TrySetResult(false);
                return;
            }

            try
            {
                DisposeNativeTtsInternal();
                var initBridge = new TtsInitBridge(success =>
                {
                    if (success && _tts is not null)
                    {
                        ConfigurePreferredMatureVoice(_tts);
                    }
                    initTcs.TrySetResult(success);
                });

                _ttsListener = new TtsProgressBridge(this);
                _tts = new AndroidTts(Android.App.Application.Context, initBridge);
                _tts.SetOnUtteranceProgressListener(_ttsListener);
            }
            catch
            {
                initTcs.TrySetResult(false);
            }
        });

        return WaitWithInitResetAsync(initTcs.Task, TimeSpan.FromSeconds(4), ct);
    }

    private async Task<bool> WaitWithInitResetAsync(Task<bool> task, TimeSpan timeout, CancellationToken ct)
    {
        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var delayTask = Task.Delay(timeout, delayCts.Token);
        var winner = await Task.WhenAny(task, delayTask);
        if (winner == task)
        {
            delayCts.Cancel();
            bool ok = await task;
            if (!ok) _ttsInitTask = null;
            return ok;
        }
        _ttsInitTask = null;
        ct.ThrowIfCancellationRequested();
        return false;
    }

    private async Task SpeakExpressiveAndroidAsync(IReadOnlyList<VoiceSpeechSegment> segments, CancellationToken ct)
    {
        var tts = _tts;
        if (tts is null) return;

        foreach (var segment in segments)
        {
            ct.ThrowIfCancellationRequested();

            var utteranceId = $"friday_{Guid.NewGuid():N}";
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingUtterances[utteranceId] = tcs;

            try
            {
                tts.SetPitch(segment.Pitch);
                tts.SetSpeechRate(segment.Rate);

                var bundle = new Bundle();
                bundle.PutFloat(AndroidTts.Engine.KeyParamVolume, 1.0f);

                var enqueueStatus = tts.Speak(segment.Text, QueueMode.Flush, bundle, utteranceId);
                if (enqueueStatus == Android.Speech.Tts.OperationResult.Error)
                {
                    break;
                }

                using var reg = ct.Register(() =>
                {
                    try { tts.Stop(); } catch { }
                    tcs.TrySetCanceled(ct);
                });

                int timeoutMs = Math.Clamp(segment.Text.Length * 95 + 4000, 6000, 28000);
                var timeoutTask = Task.Delay(timeoutMs, ct);
                var completed = await Task.WhenAny(tcs.Task, timeoutTask);
                if (completed == timeoutTask)
                {
                    try { tts.Stop(); } catch { }
                }
                else
                {
                    await tcs.Task;
                }
            }
            finally
            {
                _pendingUtterances.TryRemove(utteranceId, out _);
            }

            if (segment.PauseAfterMs > 0)
            {
                await Task.Delay(segment.PauseAfterMs, ct);
            }
        }
    }

    private static void ConfigurePreferredMatureVoice(AndroidTts tts)
    {
        try
        {
            var targetLocale = Java.Util.Locale.Us ?? Java.Util.Locale.English;
            if (targetLocale is not null)
            {
                tts.SetLanguage(targetLocale);
            }

            var voices = tts.Voices;
            if (voices is null || voices.Count == 0) return;

            AndroidVoice? bestVoice = null;
            int bestScore = int.MinValue;

            foreach (var v in voices)
            {
                if (v?.Locale is null) continue;
                var lang = v.Locale.Language ?? string.Empty;
                if (!lang.StartsWith("en", StringComparison.OrdinalIgnoreCase)) continue;

                var features = v.Features;
                if (features is not null && features.Contains("notInstalled")) continue;

                var nameLower = (v.Name ?? string.Empty).ToLowerInvariant();
                var tagLower = v.Locale.ToLanguageTag()?.ToLowerInvariant() ?? string.Empty;

                int score = 0;
                if (v.Quality >= VoiceQuality.VeryHigh) score += 24;
                else if (v.Quality >= VoiceQuality.High) score += 16;
                else if (v.Quality >= VoiceQuality.Normal) score += 6;

                if (!v.IsNetworkConnectionRequired) score += 6;

                if (tagLower == "en-us") score += 12;
                else if (tagLower == "en-gb") score += 10;
                else if (tagLower == "en-ph" || tagLower == "en-ca" || tagLower == "en-au") score += 6;

                // Strongly prefer natural human-sounding female Google & OEM English voices
                if (nameLower.Contains("-tpf-") || nameLower.Contains("-tpc-") || nameLower.Contains("-sfg-")
                    || nameLower.Contains("-iob-") || nameLower.Contains("-sfb-") || nameLower.Contains("-gba-")
                    || nameLower.Contains("-gbc-") || nameLower.Contains("-fis-") || nameLower.Contains("tpf")
                    || nameLower.Contains("tpc") || nameLower.Contains("sfg") || nameLower.Contains("iob")
                    || nameLower.Contains("female") || nameLower.Contains("woman")
                    || nameLower.Contains("f00") || nameLower.Contains("f01") || nameLower.Contains("f02")
                    || nameLower.Contains("aria") || nameLower.Contains("ava") || nameLower.Contains("emma")
                    || nameLower.Contains("jenny") || nameLower.Contains("sonia") || nameLower.Contains("samantha")
                    || nameLower.Contains("karen") || nameLower.Contains("claire"))
                    score += 55;

                if (nameLower.Contains("neural") || nameLower.Contains("natural") || nameLower.Contains("wavenet")
                    || nameLower.Contains("studio") || nameLower.Contains("online"))
                    score += 18;

                // Strongly reject known Google & generic male / robotic presets so a woman's voice is chosen
                if (nameLower.Contains("-iom-") || nameLower.Contains("-tpd-") || nameLower.Contains("-iol-")
                    || nameLower.Contains("-gbb-") || nameLower.Contains("-rjs-") || nameLower.Contains("-gbd-")
                    || nameLower.Contains("-arm-") || nameLower.Contains("-aud-") || nameLower.Contains("-inm-")
                    || nameLower.Contains("m00") || (nameLower.Contains("male") && !nameLower.Contains("female")))
                    score -= 95;

                if (nameLower.Contains("espeak") || nameLower.Contains("pico"))
                    score -= 60;

                if (score > bestScore)
                {
                    bestScore = score;
                    bestVoice = v;
                }
            }

            if (bestVoice is not null)
            {
                tts.SetVoice(bestVoice);
            }
        }
        catch
        {
            // Keep default engine voice cleanly if device OEM forbids voice enumeration
        }
    }

    private void OnUtteranceCompleted(string? utteranceId)
    {
        if (!string.IsNullOrEmpty(utteranceId) && _pendingUtterances.TryRemove(utteranceId, out var tcs))
        {
            tcs.TrySetResult(true);
        }
    }

    private void OnUtteranceStopped(string? utteranceId)
    {
        if (!string.IsNullOrEmpty(utteranceId) && _pendingUtterances.TryRemove(utteranceId, out var tcs))
        {
            tcs.TrySetCanceled();
        }
    }

    private void DisposeNativeTtsInternal()
    {
        if (_tts is not null)
        {
            try
            {
                _tts.Stop();
                _tts.Shutdown();
            }
            catch
            {
                // Ignore cleanup exceptions
            }
            finally
            {
                _tts.Dispose();
                _tts = null;
            }
        }

        _ttsListener?.Dispose();
        _ttsListener = null;
    }

    private sealed class TtsInitBridge : Java.Lang.Object, AndroidTts.IOnInitListener
    {
        private readonly Action<bool> _onInit;
        public TtsInitBridge(Action<bool> onInit) => _onInit = onInit;
        public void OnInit([GeneratedEnum] Android.Speech.Tts.OperationResult status)
            => _onInit(status == Android.Speech.Tts.OperationResult.Success);
    }

    private sealed class TtsProgressBridge : UtteranceProgressListener
    {
        private readonly AndroidVoiceService _owner;
        public TtsProgressBridge(AndroidVoiceService owner) => _owner = owner;

        public override void OnStart(string? utteranceId) { }

        public override void OnDone(string? utteranceId)
            => _owner.OnUtteranceCompleted(utteranceId);

        public override void OnStop(string? utteranceId, bool interrupted)
            => _owner.OnUtteranceStopped(utteranceId);

#pragma warning disable CS0672
        public override void OnError(string? utteranceId)
            => _owner.OnUtteranceCompleted(utteranceId);
#pragma warning restore CS0672

        public override void OnError(string? utteranceId, [GeneratedEnum] TextToSpeechError errorCode)
            => _owner.OnUtteranceCompleted(utteranceId);
    }

    private void DestroyRecognizerOnMainThread()
    {
        if (_recognizer is null) return;
        try
        {
            _recognizer.SetRecognitionListener(null);
            _recognizer.Cancel();
            _recognizer.Destroy();
        }
        catch
        {
            // Ignore cleanup exceptions during shutdown/restart
        }
        finally
        {
            _recognizer.Dispose();
            _recognizer = null;
        }
    }

    // --- IRecognitionListener ---

    public void OnReadyForSpeech(Bundle? @params) => IsListening = true;
    public void OnBeginningOfSpeech() => IsListening = true;
    public void OnRmsChanged(float rmsdB) { }
    public void OnBufferReceived(byte[]? buffer) { }

    public void OnEndOfSpeech()
    {
        IsListening = false;
    }

    public void OnPartialResults(Bundle? partialResults)
    {
        var matches = partialResults?.GetStringArrayList(SpeechRecognizer.ResultsRecognition);
        var partial = matches?.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(partial))
        {
            PartialTranscriptReceived?.Invoke(this, partial.Trim());
        }
    }

    public void OnResults(Bundle? results)
    {
        IsListening = false;
        if (!_expectingResult) return;
        _expectingResult = false;

        var matches = results?.GetStringArrayList(SpeechRecognizer.ResultsRecognition);
        var transcript = matches?.FirstOrDefault()?.Trim() ?? string.Empty;

        DestroyRecognizerOnMainThread();

        if (string.IsNullOrWhiteSpace(transcript))
        {
            RecoverableSilence?.Invoke(this, "no-speech");
            return;
        }

        FinalTranscriptReceived?.Invoke(this, transcript);
    }

    public void OnError([GeneratedEnum] SpeechRecognizerError error)
    {
        IsListening = false;
        if (!_expectingResult)
        {
            DestroyRecognizerOnMainThread();
            return;
        }
        _expectingResult = false;
        DestroyRecognizerOnMainThread();

        switch (error)
        {
            case SpeechRecognizerError.NoMatch:
            case SpeechRecognizerError.SpeechTimeout:
                RecoverableSilence?.Invoke(this, error.ToString());
                break;

            case SpeechRecognizerError.InsufficientPermissions:
                RecognitionError?.Invoke(this, ("Microphone permission is required for Voice Mode. Enable Microphone access in Android Settings.", true));
                break;

            case SpeechRecognizerError.RecognizerBusy:
            case SpeechRecognizerError.Client:
                RecoverableSilence?.Invoke(this, error.ToString());
                break;

            case SpeechRecognizerError.Network:
            case SpeechRecognizerError.NetworkTimeout:
                RecognitionError?.Invoke(this, ("Speech recognition network error. Tap Retry or keep Voice Mode on when online.", false));
                break;

            default:
                RecognitionError?.Invoke(this, ($"Speech recognition notice ({error}). Voice Mode remains active — retrying or tap Retry Mic.", false));
                break;
        }
    }

    public void OnEvent(int eventType, Bundle? @params) { }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            _speakCts?.Cancel();
            _speakCts?.Dispose();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                DestroyRecognizerOnMainThread();
                DisposeNativeTtsInternal();
            });
        }
        base.Dispose(disposing);
    }
}
#endif

