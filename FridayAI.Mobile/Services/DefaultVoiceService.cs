namespace FridayAI.Mobile.Services;

/// <summary>
/// Cross-platform fallback IVoiceService supporting TextToSpeech everywhere
/// and delegating native speech recognition on Android via AndroidVoiceService.
/// </summary>
public sealed class DefaultVoiceService : IVoiceService
{
    private CancellationTokenSource? _speakCts;
    private readonly SemaphoreSlim _ttsGate = new(1, 1);

    public bool IsSpeechRecognitionSupported => false;
    public bool IsListening => false;
    public bool IsSpeaking { get; private set; }

#pragma warning disable CS0067
    public event EventHandler<string>? PartialTranscriptReceived;
    public event EventHandler<string>? FinalTranscriptReceived;
    public event EventHandler<string>? RecoverableSilence;
    public event EventHandler<(string Message, bool PermissionDenied)>? RecognitionError;
#pragma warning restore CS0067

    public async Task<bool> EnsureMicrophonePermissionAsync()
    {
        var status = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        if (status != PermissionStatus.Granted)
        {
            status = await Permissions.RequestAsync<Permissions.Microphone>();
        }
        return status == PermissionStatus.Granted;
    }

    public Task<bool> StartListeningAsync()
    {
        RecognitionError?.Invoke(this, ("Voice speech-to-text requires the Android device recognizer. You can type or enable Voice Mode on Android.", false));
        return Task.FromResult(false);
    }

    public Task StopListeningAsync() => Task.CompletedTask;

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
                Pitch = MobileVoiceProsody.MatureBasePitch,
                Volume = 1.0f
            };

            IsSpeaking = true;
            await TextToSpeech.Default.SpeakAsync(text, options, _speakCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopped by user or state change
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
}

