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
    private readonly MobileLocationService _location;
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private string _lastSpokenReply = string.Empty;

    public event EventHandler<MobileLocationSnapshot>? InlineMapSnapshotReady;
    public event EventHandler? InlineMapCenterRequested;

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
    public partial Color VoiceToggleBgColor { get; set; } = MobileThemeColors.VoiceToggleBg(false);

    [ObservableProperty]
    public partial Color VoiceToggleBorderColor { get; set; } = MobileThemeColors.VoiceToggleBorder(false);

    [ObservableProperty]
    public partial Color VoiceDotColor { get; set; } = MobileThemeColors.VoiceDot(false);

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

    // Inline Map Dock UI state (coordinates stay strictly device-only)
    [ObservableProperty]
    public partial bool IsMapDockVisible { get; set; }

    [ObservableProperty]
    public partial string LocationStateBadge { get; set; } = "GPS IDLE";

    [ObservableProperty]
    public partial string LocationCoordsSummary { get; set; } = "Coordinates stay device-only";

    [ObservableProperty]
    public partial bool IsLocationTracking { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeQuickToggleLabel))]
    public partial bool IsLightMode { get; set; }

    public string ThemeQuickToggleLabel => IsLightMode ? "🌙 Dark Mode" : "☀️ Light Mode";

    public string DockTrackButtonLabel => IsLocationTracking ? "Stop Track" : "Track";

    partial void OnIsLocationTrackingChanged(bool value)
    {
        OnPropertyChanged(nameof(DockTrackButtonLabel));
    }

    public ChatViewModel(
        FridayApiService api,
        AppSettingsService settings,
        VoiceLoopCoordinator voice,
        MobileLocationService location)
    {
        _api = api;
        _settings = settings;
        _voice = voice;
        _location = location;

        IsLightMode = _settings.IsLightMode;
        _voice.StateChanged += OnVoiceStateChanged;
        _voice.InterimTranscriptChanged += OnVoiceInterimChanged;
        _voice.FinalTranscriptReady += OnVoiceFinalTranscriptAsync;
        _location.SnapshotChanged += OnLocationSnapshotChanged;
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += (_, e) =>
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    IsLightMode = e.RequestedTheme == AppTheme.Light;
                    RefreshDynamicThemeColors();
                });
        }
        ApplyLocationSnapshot(_location.CurrentSnapshot);
    }

    [RelayCommand]
    public void ToggleThemeMode()
    {
        var next = !_settings.IsLightMode;
        _settings.IsLightMode = next;
        IsLightMode = next;
        RefreshDynamicThemeColors();
    }

    private void RefreshDynamicThemeColors()
    {
        VoiceToggleBgColor = MobileThemeColors.VoiceToggleBg(_voice.IsEnabled);
        VoiceToggleBorderColor = MobileThemeColors.VoiceToggleBorder(_voice.IsEnabled);
        VoiceDotColor = MobileThemeColors.VoiceDot(_voice.IsEnabled);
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
        await Shell.Current.GoToAsync("settings");
    }

    [RelayCommand]
    public async Task OpenFullMapTabAsync()
    {
        await Shell.Current.GoToAsync("//location");
    }

    [RelayCommand]
    public async Task ToggleMapDockAsync()
    {
        IsMapDockVisible = !IsMapDockVisible;
        if (IsMapDockVisible)
        {
            var snap = _location.CurrentSnapshot;
            if (!snap.HasCoordinates)
            {
                await _location.LocateOnceAsync();
            }
            else
            {
                ApplyLocationSnapshot(snap);
            }
        }
    }

    [RelayCommand]
    public async Task DockLocateMeAsync()
    {
        IsMapDockVisible = true;
        await _location.LocateOnceAsync();
    }

    [RelayCommand]
    public async Task DockToggleTrackingAsync()
    {
        if (_location.CurrentSnapshot.IsTracking)
        {
            _location.StopTracking();
        }
        else
        {
            IsMapDockVisible = true;
            await _location.StartTrackingAsync();
        }
    }

    [RelayCommand]
    public void DockCenterMap()
    {
        InlineMapCenterRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void HideMapDock()
    {
        IsMapDockVisible = false;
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
    public async Task OpenExportedFileAsync(ExportedFileItemDto? item)
    {
        if (item is null) return;
        var localPath = await DownloadExportItemToCacheAsync(item);
        if (localPath is null) return;

        var readOnlyFile = string.IsNullOrWhiteSpace(item.ContentType)
            ? new ReadOnlyFile(localPath)
            : new ReadOnlyFile(localPath, item.ContentType);
        try
        {
            var opened = await Launcher.Default.OpenAsync(new OpenFileRequest(item.FileName, readOnlyFile));
            if (!opened)
            {
                await ShareCachedFileAsync(localPath, item);
            }
        }
        catch
        {
            await ShareCachedFileAsync(localPath, item);
        }
    }

    [RelayCommand]
    public async Task ShareExportedFileAsync(ExportedFileItemDto? item)
    {
        if (item is null) return;
        var localPath = await DownloadExportItemToCacheAsync(item);
        if (localPath is null) return;

        await ShareCachedFileAsync(localPath, item);
    }

    private async Task ShareCachedFileAsync(string localPath, ExportedFileItemDto item)
    {
        var shareFile = string.IsNullOrWhiteSpace(item.ContentType)
            ? new ShareFile(localPath)
            : new ShareFile(localPath, item.ContentType);
        try
        {
            await Share.Default.RequestAsync(new ShareFileRequest
            {
                Title = item.FileName,
                File = shareFile
            });
        }
        catch (Exception ex)
        {
            AddDownloadErrorBubble($"Could not share {item.FileName}: {ex.Message}");
        }
    }

    private async Task<string?> DownloadExportItemToCacheAsync(ExportedFileItemDto item)
    {
        if (string.IsNullOrWhiteSpace(item.DownloadUrl)) return null;
        IsBusy = true;
        try
        {
            var res = await _api.DownloadExportedFileAsync(item.DownloadUrl, item.FileName);
            if (!res.Success || string.IsNullOrWhiteSpace(res.Data))
            {
                AddDownloadErrorBubble(res.ErrorMessage ?? $"Could not download {item.FileName}.");
                return null;
            }

            return res.Data;
        }
        catch (Exception ex)
        {
            AddDownloadErrorBubble($"Could not download {item.FileName}: {ex.Message}");
            return null;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void AddDownloadErrorBubble(string message)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Add(new UiChatMessage
            {
                Role = "assistant",
                Text = message,
                IsError = true,
                TimestampText = DateTime.Now.ToString("h:mm tt")
            });
        });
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
                var isUser = string.Equals(m.Role, "user", StringComparison.OrdinalIgnoreCase);

                if (isUser)
                {
                    Messages.Add(new UiChatMessage
                    {
                        Role = m.Role,
                        Text = m.Content,
                        TimestampText = m.CreatedAtUtc.ToLocalTime().ToString("h:mm tt")
                    });
                }
                else
                {
                    var parsed = MobileMarkdownTableParser.Parse(m.Content, m.Table);
                    Messages.Add(new UiChatMessage
                    {
                        Role = m.Role,
                        Text = parsed.CleanText,
                        ActivitySummaryText = m.ActivitySummary.Count > 0 ? string.Join("  •  ", m.ActivitySummary) : string.Empty,
                        Tables = parsed.Tables,
                        Report = m.Report,
                        PendingConfirmation = isLastAssistant ? res.Data.PendingConfirmation : null,
                        TimestampText = m.CreatedAtUtc.ToLocalTime().ToString("h:mm tt")
                    });
                }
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

            var locAction = MobileLocationIntentParser.Parse(text);
            if (locAction != MobileLocationAction.None)
            {
                await HandleDeviceLocationCommandAsync(locAction);
                return;
            }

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

                var parsed = MobileMarkdownTableParser.Parse(payload.Message, payload.Table);

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!string.IsNullOrWhiteSpace(payload.SessionTitle))
                        SessionTitle = payload.SessionTitle;

                    CanReplayLastReply = !string.IsNullOrWhiteSpace(_lastSpokenReply);
                    Messages.Add(new UiChatMessage
                    {
                        Role = "assistant",
                        Text = parsed.CleanText,
                        ActivitySummaryText = activityText,
                        Tables = parsed.Tables,
                        Report = payload.Report,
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
            RefreshDynamicThemeColors();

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

    private async Task HandleDeviceLocationCommandAsync(MobileLocationAction action)
    {
        MobileLocationSnapshot snap = action switch
        {
            MobileLocationAction.StartTracking => await _location.StartTrackingAsync(),
            MobileLocationAction.StopTracking => _location.StopTracking(),
            MobileLocationAction.Center => _location.CurrentSnapshot.HasCoordinates
                ? _location.CurrentSnapshot
                : await _location.LocateOnceAsync(),
            _ => await _location.LocateOnceAsync()
        };

        var replyText = _location.FormatChatReply(action, snap);
        var spoken = _location.FormatSpokenReply(action, snap);
        _lastSpokenReply = spoken;

        bool showDock = action != MobileLocationAction.StopTracking;
        bool isErrorState = snap.State is MobileLocationState.Denied or MobileLocationState.Unavailable or MobileLocationState.Error;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            IsMapDockVisible = showDock;
            ApplyLocationSnapshot(snap);
            if (action == MobileLocationAction.Center)
            {
                InlineMapCenterRequested?.Invoke(this, EventArgs.Empty);
            }

            CanReplayLastReply = !string.IsNullOrWhiteSpace(spoken);
            Messages.Add(new UiChatMessage
            {
                Role = "assistant",
                Text = replyText,
                ActivitySummaryText = "Device-Only GPS  •  OpenStreetMap",
                IsError = isErrorState,
                TimestampText = DateTime.Now.ToString("h:mm tt")
            });
            IsBusy = false;
        });

        await _voice.CompleteTurnAndResumeAsync(spoken);
    }

    private void OnLocationSnapshotChanged(object? sender, MobileLocationSnapshot snap)
    {
        MainThread.BeginInvokeOnMainThread(() => ApplyLocationSnapshot(snap));
    }

    private void ApplyLocationSnapshot(MobileLocationSnapshot snap)
    {
        LocationStateBadge = snap.StateCode;
        IsLocationTracking = snap.IsTracking;
        LocationCoordsSummary = snap.HasCoordinates
            ? $"{snap.LatitudeDisplay}, {snap.LongitudeDisplay} ({snap.AccuracyDisplay})"
            : snap.ErrorMessage ?? "Coordinates stay device-only";

        if (snap.HasCoordinates)
        {
            InlineMapSnapshotReady?.Invoke(this, snap);
        }
    }

    public MobileLocationSnapshot GetCurrentLocationSnapshot() => _location.CurrentSnapshot;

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
