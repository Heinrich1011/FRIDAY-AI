namespace FridayAI.Mobile.Services;

public enum MobileVoiceState
{
    Off,
    Listening,
    Processing,
    Speaking,
    ReturningToListening,
    Error
}

public sealed record VoiceStateChangedArgs(
    MobileVoiceState State,
    string BadgeText,
    string StatusText,
    string? ErrorText = null);

public interface IVoiceService
{
    bool IsSpeechRecognitionSupported { get; }
    bool IsListening { get; }
    bool IsSpeaking { get; }

    event EventHandler<string>? PartialTranscriptReceived;
    event EventHandler<string>? FinalTranscriptReceived;
    event EventHandler<string>? RecoverableSilence;
    event EventHandler<(string Message, bool PermissionDenied)>? RecognitionError;

    Task<bool> EnsureMicrophonePermissionAsync();
    Task<bool> StartListeningAsync();
    Task StopListeningAsync();
    Task SpeakAsync(string text, CancellationToken ct = default);
    void StopSpeaking();
}

