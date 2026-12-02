using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsService _settings;
    private readonly FridayApiService _api;
    private readonly ChatViewModel _chatVm;

    [ObservableProperty]
    public partial string BackendUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MobileApiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsTesting { get; set; }

    [ObservableProperty]
    public partial string TestResultText { get; set; } = "Configure your FRIDAY backend server URL, then tap Test Connection.";

    [ObservableProperty]
    public partial Color TestResultColor { get; set; } = MobileThemeColors.TextMuted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeStatusLabel))]
    public partial bool IsLightMode { get; set; }

    public string ThemeStatusLabel => IsLightMode ? "Active Theme: Light Mode" : "Active Theme: Dark Mode";

    public SettingsViewModel(AppSettingsService settings, FridayApiService api, ChatViewModel chatVm)
    {
        _settings = settings;
        _api = api;
        _chatVm = chatVm;

        BackendUrl = _settings.BackendBaseUrl;
        MobileApiKey = _settings.MobileApiKey;
        IsLightMode = _settings.IsLightMode;

        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += (_, e) =>
                MainThread.BeginInvokeOnMainThread(() => IsLightMode = e.RequestedTheme == AppTheme.Light);
        }
    }

    partial void OnIsLightModeChanged(bool value)
    {
        if (_settings.IsLightMode != value)
        {
            _settings.IsLightMode = value;
        }
    }

    [RelayCommand]
    public void SetThemeMode(string mode)
    {
        IsLightMode = string.Equals(mode, AppSettingsService.ThemeLight, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void ApplyPreset(string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
        {
            BackendUrl = url;
        }
    }

    [RelayCommand]
    public async Task SaveAndTestAsync()
    {
        if (!AppSettingsService.TryValidateBaseUrl(BackendUrl, out var normalized, out var err))
        {
            TestResultText = err;
            TestResultColor = MobileThemeColors.StatusError;
            return;
        }

        BackendUrl = normalized;
        _settings.BackendBaseUrl = normalized;
        _settings.MobileApiKey = MobileApiKey;

        IsTesting = true;
        TestResultText = $"Connecting to {normalized}...";
        TestResultColor = MobileThemeColors.CyanAccent;

        try
        {
            var res = await _api.CheckHealthAsync();
            if (res.Success && res.Data is not null)
            {
                TestResultText =
                    $"Connected! Status: {res.Data.Status} • Groq: {(res.Data.GroqConfigured ? res.Data.GroqModel : "Key missing")} • MCP Tools: {res.Data.McpToolCount}" +
                    (res.Data.RequiresMobileKey ? " • Mobile key required" : "");
                TestResultColor = MobileThemeColors.StatusSuccess;
                await _chatVm.RefreshConnectionBadgeAsync();
            }
            else
            {
                TestResultText = res.ErrorMessage ?? "Could not connect to FRIDAY backend.";
                TestResultColor = MobileThemeColors.StatusError;
            }
        }
        finally
        {
            IsTesting = false;
        }
    }
}

