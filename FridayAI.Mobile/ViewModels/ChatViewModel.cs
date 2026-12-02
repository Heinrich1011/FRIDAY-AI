using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class ChatViewModel : ObservableObject
{
    private readonly FridayApiService _api;
    private readonly AppSettingsService _settings;
    private readonly VoiceLoopCoordinator _voice;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private string _lastSpokenReply = string.Empty;

    public ObservableCollection<UiChatMessage> Messages { get; } = new();

    [ObservableProperty]
    public partial string SessionTitle { get; set; } = "Friday Assistant";

    [ObservableProperty]
    public partial string ComposerText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessages))]
    public partial bool IsEmptyState { get; set; } = true;

    public bool HasMessages => !IsEmptyState;

    [ObservableProperty]
    public partial string BackendStatusLabel { get; set; } = "Checking server...";

    [ObservableProperty]
    public partial Color BackendStatusColor { get; set; } = Color.FromArgb("#94A3B8");

    // Voice Mode UI state
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VoiceDismissLabel))]
    public partial bool IsVoiceModeEnabled { get; set; }

    public string VoiceDismissLabel => IsVoiceModeEnabled ? "Turn OFF" : "Dismiss";

    [ObservableProperty]
    public partial bool IsVoiceHudVisible { get; set; }

    [ObservableProperty]
    public partial MobileVoiceState VoiceState { get; set; } = MobileVoiceState.Off;

    [ObservableProperty]
    public partial string VoiceToggleLabel { get; set; } = "OFF";

    [ObservableProperty]
    public partial Color VoiceToggleBgColor { get; set; } = Color.FromArgb("#1E293B");

    [ObservableProperty]
    public partial Color VoiceToggleBorderColor { get; set; } = Color.FromArgb("#475569");

    [ObservableProperty]
    public partial Color VoiceDotColor { get; set; } = Color.FromArgb("#64748B");

    [ObservableProperty]
    public partial string VoiceStatusBadge { get; set; } = "● VOICE MODE: OFF";

    [ObservableProperty]
    public partial string VoiceStatusText { get; set; } = "Tap VOICE MODE above for continuous hands-free chat.";

    [ObservableProperty]
    public partial string HeardTranscript { get; set; } = "Waiting for your voice...";

    [ObservableProperty]
    public partial bool IsSpeaking { get; set; }

    [ObservableProperty]
    public partial bool IsMuted { get; set; }

    [ObservableProperty]
    public partial bool ShowRetryMic { get; set; }

    [ObservableProperty]
    public partial string VoiceErrorText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool HasVoiceError { get; set; }

    [ObservableProperty]
    public partial bool CanReplayLastReply { get; set; }

    public ChatViewModel(FridayApiService api, AppSettingsService settings, VoiceLoopCoordinator voice)
    {
        _api = api;
        _settings = settings;
        _voice = voice;

        _voice.StateChanged += OnVoiceStateChanged;
        _voice.InterimTranscriptChanged += OnVoiceInterimChanged;
        _voice.FinalTranscriptReady += OnVoiceFinalTranscriptAsync;
    }

    public async Task InitializeAsync()
    {
        await RefreshConnectionBadgeAsync();

        var existingSessionId = _settings.ActiveSessionId;
        if (existingSessionId.HasValue && Messages.Count == 0)
        {
            await LoadSessionAsync(existingSessionId.Value);
        }
    }

    public async Task RefreshConnectionBadgeAsync()
    {
        var health = await _api.CheckHealthAsync();
        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (health.Success && health.Data is not null)
            {
                BackendStatusLabel = health.Data.GroqConfigured
                    ? $"Online • {health.Data.McpToolCount} tools"
                    : "Online • Key missing";
                BackendStatusColor = health.Data.GroqConfigured
                    ? Color.FromArgb("#10B981")
                    : Color.FromArgb("#F59E0B");
            }
            else
            {
                BackendStatusLabel = "Offline • Tap for Settings";
                BackendStatusColor = Color.FromArgb("#EF4444");
            }
        });
    }

    [RelayCommand]
    public async Task OpenSettingsAsync()
    {
        await Shell.Current.GoToAsync("//settings");
    }

    [RelayCommand]
    public async Task SendMessageAsync()
    {
        var text = (ComposerText ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(text)) return;

        ComposerText = string.Empty;
        await SubmitPromptInternalAsync(text, IsVoiceModeEnabled ? "voice" : "text");
    }

    [RelayCommand]
    public async Task SendSuggestedPromptAsync(string prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return;
        await SubmitPromptInternalAsync(prompt, IsVoiceModeEnabled ? "voice" : "text");
    }

    [RelayCommand]
    public async Task ConfirmPendingActionAsync(PendingConfirmationDto? confirmation)
    {
        if (confirmation is null) return;
        await SubmitPromptInternalAsync($"CONFIRM {confirmation.ConfirmationId}", IsVoiceModeEnabled ? "voice" : "text");
    }

    [RelayCommand]
    public async Task CancelPendingActionAsync(PendingConfirmationDto? confirmation)
    {
        if (confirmation is null) return;
        await SubmitPromptInternalAsync($"CANCEL {confirmation.ConfirmationId}", IsVoiceModeEnabled ? "voice" : "text");
    }

    [RelayCommand]
    public async Task StartNewConversationAsync()
    {
        _settings.ActiveSessionId = null;
        Messages.Clear();
        SessionTitle = "Friday Assistant";
        IsEmptyState = true;
        await RefreshConnectionBadgeAsync();
    }

    [RelayCommand]
    public async Task ToggleVoiceModeAsync()
    {
        if (_voice.IsEnabled)
        {
            await _voice.DisableAsync();
        }
        else
        {
            HeardTranscript = "Waiting for your voice...";
            await _voice.EnableAsync();
        }
    }

    [RelayCommand]
    public void StopSpeaking()
    {
        _voice.StopSpeaking();
    }

    [RelayCommand]
    public void ToggleMute()
    {
        IsMuted = !IsMuted;
        _voice.SetMuted(IsMuted);
    }

    [RelayCommand]
    public async Task RetryMicAsync()
    {
        await _voice.RetryListeningAsync();
    }

    [RelayCommand]
    public async Task ReplayLastReplyAsync()
    {
        if (string.IsNullOrWhiteSpace(_lastSpokenReply)) return;
        await _voice.SpeakReplyOnceAsync(_lastSpokenReply);
    }

    [RelayCommand]
    public async Task DismissVoiceNoticeAsync()
    {
        if (_voice.IsEnabled)
        {
            await _voice.DisableAsync();
        }
        else
        {
            HasVoiceError = false;
            VoiceErrorText = string.Empty;
            IsVoiceHudVisible = false;
        }
    }

    public async Task LoadSessionAsync(Guid sessionId)
    {
        IsBusy = true;
        try
        {
            var res = await _api.GetSessionDetailAsync(sessionId);
            if (!res.Success || res.Data is null) return;

            _settings.ActiveSessionId = res.Data.SessionId;
            SessionTitle = string.IsNullOrWhiteSpace(res.Data.Title) ? "Conversation" : res.Data.Title;
            Messages.Clear();

            for (int i = 0; i < res.Data.Messages.Count; i++)
            {
                var m = res.Data.Messages[i];
                bool isLastAssistant = i == res.Data.Messages.Count - 1 && !string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase);

                Messages.Add(new UiChatMessage
                {
                    Role = m.Role,
                    Text = m.Content,
                    ActivitySummaryText = m.ActivitySummary.Count > 0 ? string.Join("  •  ", m.ActivitySummary) : string.Empty,
                    PendingConfirmation = isLastAssistant ? res.Data.PendingConfirmation : null,
                    TimestampText = m.CreatedAtUtc.ToLocalTime().ToString("h:mm tt")
                });
            }

            IsEmptyState = Messages.Count == 0;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task OnVoiceFinalTranscriptAsync(string transcript)
    {
        MainThread.BeginInvokeOnMainThread(() => HeardTranscript = transcript);
        await SubmitPromptInternalAsync(transcript, "voice", invokedFromVoiceLoop: true);
    }

    private async Task SubmitPromptInternalAsync(string text, string inputMode, bool invokedFromVoiceLoop = false)
    {
        await _sendLock.WaitAsync();
        try
        {
            if (_voice.IsEnabled && !invokedFromVoiceLoop)
            {
                await _voice.NotifyProcessingExternalRequestAsync();
            }

            MainThread.BeginInvokeOnMainThread(() =>
            {
                IsBusy = true;
                IsEmptyState = false;
                Messages.Add(new UiChatMessage
                {
                    Role = "user",
                    Text = text,
                    TimestampText = DateTime.Now.ToString("h:mm tt")
                });
            });

            var result = await _api.SendChatAsync(new FridayChatRequestDto
            {
                SessionId = _settings.ActiveSessionId,
                Message = text,
                InputMode = inputMode
            });

            if (result.Success && result.Data is not null)
            {
                var payload = result.Data;
                if (payload.SessionId != Guid.Empty)
                {
                    _settings.ActiveSessionId = payload.SessionId;
                }

                var spoken = !string.IsNullOrWhiteSpace(payload.SpokenSummary)
                    ? payload.SpokenSummary
                    : FallbackSpeechSummary(payload.Message);

                _lastSpokenReply = spoken;

                var activityText = payload.ActivitySummary.Count > 0
                    ? string.Join("  •  ", payload.ActivitySummary)
                    : string.Empty;

                var tableText = FormatTablePreview(payload.Table);

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!string.IsNullOrWhiteSpace(payload.SessionTitle))
                        SessionTitle = payload.SessionTitle;

                    CanReplayLastReply = !string.IsNullOrWhiteSpace(_lastSpokenReply);
                    Messages.Add(new UiChatMessage
                    {
                        Role = "assistant",
                        Text = payload.Message,
                        ActivitySummaryText = activityText,
                        TablePreviewText = tableText,
                        PendingConfirmation = payload.PendingConfirmation,
                        IsError = payload.IsError,
                        TimestampText = DateTime.Now.ToString("h:mm tt")
                    });
                    IsBusy = false;
                });

                await _voice.CompleteTurnAndResumeAsync(spoken);
            }
            else
            {
                var errMsg = result.ErrorMessage ?? "Could not reach FRIDAY backend.";
                _lastSpokenReply = "I could not reach the FRIDAY backend server. Check your server URL in Settings.";

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    CanReplayLastReply = true;
                    Messages.Add(new UiChatMessage
                    {
                        Role = "assistant",
                        Text = errMsg,
                        IsError = true,
                        TimestampText = DateTime.Now.ToString("h:mm tt")
                    });
                    IsBusy = false;
                });

                await _voice.CompleteTurnAndResumeAsync(_lastSpokenReply);
            }
        }
        finally
        {
            MainThread.BeginInvokeOnMainThread(() => IsBusy = false);
            _sendLock.Release();
        }
    }

    private void OnVoiceStateChanged(object? sender, VoiceStateChangedArgs args)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            VoiceState = args.State;
            IsVoiceModeEnabled = _voice.IsEnabled;
            VoiceToggleLabel = _voice.IsEnabled ? "ON" : "OFF";
            VoiceToggleBgColor = _voice.IsEnabled ? Color.FromArgb("#083344") : Color.FromArgb("#1E293B");
            VoiceToggleBorderColor = _voice.IsEnabled ? Color.FromArgb("#22D3EE") : Color.FromArgb("#475569");
            VoiceDotColor = _voice.IsEnabled ? Color.FromArgb("#22D3EE") : Color.FromArgb("#64748B");

            VoiceStatusBadge = args.BadgeText;
            VoiceStatusText = args.StatusText;
            IsSpeaking = args.State == MobileVoiceState.Speaking;

            HasVoiceError = !string.IsNullOrWhiteSpace(args.ErrorText);
            VoiceErrorText = args.ErrorText ?? string.Empty;
            ShowRetryMic = args.State == MobileVoiceState.Error;

            IsVoiceHudVisible = _voice.IsEnabled || args.State != MobileVoiceState.Off || HasVoiceError;
        });
    }

    private void OnVoiceInterimChanged(object? sender, string partial)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            HeardTranscript = partial;
        });
    }

    private static string FormatTablePreview(TableResultDto? table)
    {
        if (table is null || table.Rows.Count == 0) return string.Empty;

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(table.Title))
            sb.AppendLine(table.Title);

        if (table.Columns.Count > 0)
            sb.AppendLine(string.Join(" | ", table.Columns));

        int maxRows = Math.Min(table.Rows.Count, 8);
        for (int i = 0; i < maxRows; i++)
        {
            sb.AppendLine("• " + string.Join(" | ", table.Rows[i]));
        }

        if (table.Rows.Count > maxRows)
            sb.AppendLine($"...and {table.Rows.Count - maxRows} more row(s)");

        if (!string.IsNullOrWhiteSpace(table.FooterSummary))
            sb.Append(table.FooterSummary);

        return sb.ToString().Trim();
    }

    private static string FallbackSpeechSummary(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return string.Empty;
        var clean = Regex.Replace(markdown, @"```[\s\S]*?```", " Code sample displayed on screen. ");
        clean = Regex.Replace(clean, @"https?://\S+", "");
        clean = Regex.Replace(clean, @"[#*_`>|]", " ");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean.Length <= 380 ? clean : clean[..377] + "...";
    }
}
