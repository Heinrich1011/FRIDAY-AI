namespace FridayAI.Mobile.Services;

/// <summary>
/// Coordinates persistent hands-free Voice Mode:
/// Off -> Listening -> Processing -> Speaking -> ReturningToListening -> Listening.
/// Never turns IsEnabled off after one reply; only explicit user disable or permanent mic denial stops the loop.
/// </summary>
public sealed class VoiceLoopCoordinator : IDisposable
{
    private readonly IVoiceService _voice;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private int _cycleGeneration;
    private int _consecutiveHardwareErrors;
    private CancellationTokenSource? _loopCts;

    public bool IsEnabled { get; private set; }
    public bool IsMuted { get; private set; }
    public MobileVoiceState CurrentState { get; private set; } = MobileVoiceState.Off;

    public event EventHandler<VoiceStateChangedArgs>? StateChanged;
    public event EventHandler<string>? InterimTranscriptChanged;
    public event Func<string, Task>? FinalTranscriptReady;

    public VoiceLoopCoordinator(IVoiceService voice)
    {
        _voice = voice;
        _voice.PartialTranscriptReceived += OnPartialTranscript;
        _voice.FinalTranscriptReceived += OnFinalTranscript;
        _voice.RecoverableSilence += OnRecoverableSilence;
        _voice.RecognitionError += OnRecognitionError;
    }

    public bool IsSpeechRecognitionSupported => _voice.IsSpeechRecognitionSupported;

    public async Task EnableAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            if (IsEnabled) return;

            bool hasMic = await _voice.EnsureMicrophonePermissionAsync();
            if (!hasMic)
            {
                IsEnabled = false;
                PublishState(
                    MobileVoiceState.Error,
                    "⚠ MIC PERMISSION",
                    "Microphone permission denied.",
                    "Allow Microphone access in Android Settings, then tap Retry Mic or Voice Mode.");
                return;
            }

            if (!_voice.IsSpeechRecognitionSupported)
            {
                IsEnabled = false;
                PublishState(
                    MobileVoiceState.Error,
                    "⚠ VOICE UNAVAILABLE",
                    "Speech recognition unavailable.",
                    "Android Speech Recognition is unavailable on this device/emulator image. Text Chat remains active.");
                return;
            }

            IsEnabled = true;
            _consecutiveHardwareErrors = 0;
            await StartListeningCycleInternalAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task DisableAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            IsEnabled = false;
            _consecutiveHardwareErrors = 0;
            Interlocked.Increment(ref _cycleGeneration);
            CancelLoopCts();

            _voice.StopSpeaking();
            await _voice.StopListeningAsync();

            PublishState(MobileVoiceState.Off, "● VOICE MODE: OFF", "Tap Voice Mode to start continuous hands-free conversation.");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void SetMuted(bool muted)
    {
        IsMuted = muted;
        if (muted && CurrentState == MobileVoiceState.Speaking)
        {
            StopSpeaking();
        }
    }

    public void StopSpeaking()
    {
        _voice.StopSpeaking();
        if (IsEnabled && CurrentState == MobileVoiceState.Speaking)
        {
            _ = ResumeListeningAfterDelayAsync(280);
        }
        else if (!IsEnabled && CurrentState == MobileVoiceState.Speaking)
        {
            PublishState(MobileVoiceState.Off, "● VOICE MODE: OFF", "Voice playback stopped.");
        }
    }

    public async Task SpeakReplyOnceAsync(string? spokenText)
    {
        if (string.IsNullOrWhiteSpace(spokenText)) return;

        var token = ResetLoopCts();
        PublishState(MobileVoiceState.Speaking, "🔊 REPLAYING", "Speaking reply aloud...");
        try
        {
            await _voice.SpeakAsync(spokenText, token);
        }
        finally
        {
            if (IsEnabled)
                await ResumeListeningAfterDelayAsync(320);
            else
                PublishState(MobileVoiceState.Off, "● VOICE MODE: OFF", "Tap Voice Mode to speak with FRIDAY.");
        }
    }

    public async Task NotifyProcessingExternalRequestAsync()
    {
        if (!IsEnabled) return;
        await _lifecycleLock.WaitAsync();
        try
        {
            if (!IsEnabled) return;
            Interlocked.Increment(ref _cycleGeneration);
            await _voice.StopListeningAsync();
            _voice.StopSpeaking();
            PublishState(MobileVoiceState.Processing, "◉ THINKING", "Processing your request with FRIDAY...");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task CompleteTurnAndResumeAsync(string? spokenText)
    {
        if (!IsEnabled)
        {
            PublishState(MobileVoiceState.Off, "● VOICE MODE: OFF", "Tap Voice Mode to start continuous hands-free conversation.");
            return;
        }

        var token = ResetLoopCts();
        if (!IsMuted && !string.IsNullOrWhiteSpace(spokenText))
        {
            PublishState(MobileVoiceState.Speaking, "🔊 SPEAKING", "Microphone paused while FRIDAY speaks...");
            await _voice.SpeakAsync(spokenText, token);
        }

        if (!IsEnabled)
        {
            PublishState(MobileVoiceState.Off, "● VOICE MODE: OFF", "Voice Mode turned OFF.");
            return;
        }

        await ResumeListeningAfterDelayAsync(350);
    }

    public async Task RetryListeningAsync()
    {
        await _lifecycleLock.WaitAsync();
        try
        {
            _consecutiveHardwareErrors = 0;
            bool hasMic = await _voice.EnsureMicrophonePermissionAsync();
            if (!hasMic)
            {
                IsEnabled = false;
                PublishState(
                    MobileVoiceState.Error,
                    "⚠ MIC PERMISSION",
                    "Microphone access denied.",
                    "Allow Microphone permission in Android Settings to use Voice Mode.");
                return;
            }

            IsEnabled = true;
            await StartListeningCycleInternalAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task StartListeningCycleInternalAsync()
    {
        if (!IsEnabled) return;
        int myGen = Interlocked.Increment(ref _cycleGeneration);
        CancelLoopCts();

        PublishState(MobileVoiceState.Listening, "🎤 LISTENING", "Listening — speak naturally. Voice Mode stays ON across turns.");
        bool started = await _voice.StartListeningAsync();
        if (!started && IsEnabled && _cycleGeneration == myGen)
        {
            PublishState(
                MobileVoiceState.Error,
                "⚠ VOICE NOTICE",
                "Could not open microphone listener.",
                "Tap Retry Mic to resume listening.");
        }
    }

    private async Task ResumeListeningAfterDelayAsync(int delayMs)
    {
        var token = ResetLoopCts();
        if (!IsEnabled) return;

        PublishState(MobileVoiceState.ReturningToListening, "↺ RESUMING MIC", "Returning to listening...");
        try
        {
            await Task.Delay(delayMs, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        await _lifecycleLock.WaitAsync();
        try
        {
            if (!IsEnabled || token.IsCancellationRequested) return;
            await StartListeningCycleInternalAsync();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private void OnPartialTranscript(object? sender, string partial)
    {
        if (!IsEnabled || CurrentState != MobileVoiceState.Listening) return;
        InterimTranscriptChanged?.Invoke(this, partial);
    }

    private async void OnFinalTranscript(object? sender, string transcript)
    {
        if (!IsEnabled || CurrentState != MobileVoiceState.Listening) return;

        _consecutiveHardwareErrors = 0;
        Interlocked.Increment(ref _cycleGeneration);
        PublishState(MobileVoiceState.Processing, "◉ THINKING", "Sending request to FRIDAY...");

        try
        {
            if (FinalTranscriptReady is not null)
            {
                await FinalTranscriptReady.Invoke(transcript);
            }
            else if (IsEnabled)
            {
                await ResumeListeningAfterDelayAsync(300);
            }
        }
        catch
        {
            if (IsEnabled)
                await ResumeListeningAfterDelayAsync(500);
        }
    }

    private async void OnRecoverableSilence(object? sender, string reason)
    {
        if (!IsEnabled || CurrentState != MobileVoiceState.Listening) return;
        await ResumeListeningAfterDelayAsync(320);
    }

    private async void OnRecognitionError(object? sender, (string Message, bool PermissionDenied) err)
    {
        if (!IsEnabled) return;

        if (err.PermissionDenied)
        {
            await _lifecycleLock.WaitAsync();
            try
            {
                IsEnabled = false;
                await _voice.StopListeningAsync();
                PublishState(MobileVoiceState.Error, "⚠ MIC DENIED", "Microphone access needed.", err.Message);
            }
            finally
            {
                _lifecycleLock.Release();
            }
            return;
        }

        _consecutiveHardwareErrors++;
        if (_consecutiveHardwareErrors <= 4)
        {
            int backoffMs = 450 * _consecutiveHardwareErrors;
            await ResumeListeningAfterDelayAsync(backoffMs);
        }
        else
        {
            PublishState(MobileVoiceState.Error, "⚠ VOICE NOTICE", "Paused after repeated audio errors.", err.Message);
        }
    }

    private CancellationToken ResetLoopCts()
    {
        CancelLoopCts();
        _loopCts = new CancellationTokenSource();
        return _loopCts.Token;
    }

    private void CancelLoopCts()
    {
        try
        {
            _loopCts?.Cancel();
            _loopCts?.Dispose();
        }
        catch
        {
            // Ignore
        }
        finally
        {
            _loopCts = null;
        }
    }

    private void PublishState(MobileVoiceState state, string badge, string status, string? error = null)
    {
        CurrentState = state;
        StateChanged?.Invoke(this, new VoiceStateChangedArgs(state, badge, status, error));
    }

    public void Dispose()
    {
        _voice.PartialTranscriptReceived -= OnPartialTranscript;
        _voice.FinalTranscriptReceived -= OnFinalTranscript;
        _voice.RecoverableSilence -= OnRecoverableSilence;
        _voice.RecognitionError -= OnRecognitionError;
        CancelLoopCts();
        _lifecycleLock.Dispose();
    }
}

