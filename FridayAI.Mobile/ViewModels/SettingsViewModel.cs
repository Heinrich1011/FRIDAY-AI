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
    public partial Color TestResultColor { get; set; } = Color.FromArgb("#94A3B8");

    public SettingsViewModel(AppSettingsService settings, FridayApiService api, ChatViewModel chatVm)
    {
        _settings = settings;
        _api = api;
        _chatVm = chatVm;

        BackendUrl = _settings.BackendBaseUrl;
        MobileApiKey = _settings.MobileApiKey;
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
            TestResultColor = Color.FromArgb("#EF4444");
            return;
        }

        BackendUrl = normalized;
        _settings.BackendBaseUrl = normalized;
        _settings.MobileApiKey = MobileApiKey;

        IsTesting = true;
        TestResultText = $"Connecting to {normalized}...";
        TestResultColor = Color.FromArgb("#38BDF8");

        try
        {
            var res = await _api.CheckHealthAsync();
            if (res.Success && res.Data is not null)
            {
                TestResultText =
                    $"Connected! Status: {res.Data.Status} • Groq: {(res.Data.GroqConfigured ? res.Data.GroqModel : "Key missing")} • MCP Tools: {res.Data.McpToolCount}" +
                    (res.Data.RequiresMobileKey ? " • Mobile key required" : "");
                TestResultColor = Color.FromArgb("#10B981");
                await _chatVm.RefreshConnectionBadgeAsync();
            }
            else
            {
                TestResultText = res.ErrorMessage ?? "Could not connect to FRIDAY backend.";
                TestResultColor = Color.FromArgb("#EF4444");
            }
        }
        finally
        {
            IsTesting = false;
        }
    }
}

