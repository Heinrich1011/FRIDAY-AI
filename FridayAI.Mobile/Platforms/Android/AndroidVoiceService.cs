#if ANDROID
using Android.Content;
using Android.OS;
using Android.Runtime;
using Android.Speech;

namespace FridayAI.Mobile.Services;

/// <summary>
/// Native Android SpeechRecognizer + MAUI TextToSpeech service for persistent hands-free Voice Mode.
/// Always manages SpeechRecognizer lifecycle on Android MainThread.
/// </summary>
public sealed class AndroidVoiceService : Java.Lang.Object, IVoiceService, IRecognitionListener
{
    private SpeechRecognizer? _recognizer;
    private CancellationTokenSource? _speakCts;
    private readonly SemaphoreSlim _ttsGate = new(1, 1);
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
        if (string.IsNullOrWhiteSpace(text)) return;

        await _ttsGate.WaitAsync(ct);
        try
        {
            _speakCts?.Cancel();
            _speakCts?.Dispose();
            _speakCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

            var locales = await TextToSpeech.Default.GetLocalesAsync();
            var enLocale = locales.FirstOrDefault(l =>
                l.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));

            var options = new SpeechOptions
            {
                Locale = enLocale,
                Pitch = 1.0f,
                Volume = 1.0f
            };

            IsSpeaking = true;
            await TextToSpeech.Default.SpeakAsync(text, options, _speakCts.Token);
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
            MainThread.BeginInvokeOnMainThread(DestroyRecognizerOnMainThread);
        }
        base.Dispose(disposing);
    }
}
#endif

