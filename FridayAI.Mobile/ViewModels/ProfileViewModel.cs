using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace FridayAI.Mobile.ViewModels;

public partial class ProfileViewModel : ObservableObject
{
    private readonly FridayApiService _api;
    private readonly AppSettingsService _settings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeStatusLabel))]
    public partial bool IsLightMode { get; set; }

    public string ThemeStatusLabel => IsLightMode ? "Active Theme: Light Mode" : "Active Theme: Dark Mode";

    [ObservableProperty]
    public partial string FullName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string PreferredName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string BirthDateText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Location { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrencyCode { get; set; } = "USD";

    [ObservableProperty]
    public partial string Occupation { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Education { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Skills { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Interests { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Goals { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Preferences { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool AllowFinanceContextInAi { get; set; } = true;

    [ObservableProperty]
    public partial bool AllowHealthContextInAi { get; set; } = true;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }

    [ObservableProperty]
    public partial string AiRuntimeSummary { get; set; } = "Connect to FRIDAY server to load profile.";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatusMessage))]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial Color StatusColor { get; set; } = Color.FromArgb("#94A3B8");

    public bool HasStatusMessage => !string.IsNullOrWhiteSpace(StatusMessage);

    public ProfileViewModel(FridayApiService api, AppSettingsService settings)
    {
        _api = api;
        _settings = settings;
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
    public async Task LoadProfileAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusMessage = string.Empty;

        try
        {
            var res = await _api.GetProfileAsync();
            if (res.Success && res.Data is not null)
            {
                ApplyDto(res.Data);
                StatusMessage = string.Empty;
            }
            else
            {
                StatusColor = MobileThemeColors.StatusErrorSoft;
                StatusMessage = res.ErrorMessage ?? "Could not load personal info from FRIDAY server.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SaveProfileAsync()
    {
        if (IsBusy) return;

        var birthTrimmed = (BirthDateText ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(birthTrimmed)
            && !DateOnly.TryParseExact(birthTrimmed, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
        {
            StatusColor = MobileThemeColors.StatusWarning;
            StatusMessage = "Birth date must use YYYY-MM-DD format (or leave blank).";
            return;
        }

        IsBusy = true;
        StatusMessage = string.Empty;

        try
        {
            var req = new SaveMobileProfileRequestDto
            {
                FullName = EmptyToNull(FullName),
                PreferredName = EmptyToNull(PreferredName),
                BirthDate = string.IsNullOrEmpty(birthTrimmed) ? null : birthTrimmed,
                Location = EmptyToNull(Location),
                CurrencyCode = string.IsNullOrWhiteSpace(CurrencyCode) ? "USD" : CurrencyCode.Trim().ToUpperInvariant(),
                Occupation = EmptyToNull(Occupation),
                Education = EmptyToNull(Education),
                Skills = EmptyToNull(Skills),
                Interests = EmptyToNull(Interests),
                Goals = EmptyToNull(Goals),
                Preferences = EmptyToNull(Preferences),
                AllowFinanceContextInAi = AllowFinanceContextInAi,
                AllowHealthContextInAi = AllowHealthContextInAi
            };

            var res = await _api.SaveProfileAsync(req);
            if (res.Success && res.Data is not null)
            {
                ApplyDto(res.Data);
                StatusColor = MobileThemeColors.StatusSuccess;
                StatusMessage = "Personal profile saved and synced for FRIDAY AI context.";
            }
            else
            {
                StatusColor = MobileThemeColors.StatusErrorSoft;
                StatusMessage = res.ErrorMessage ?? "Could not save profile to FRIDAY server.";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task OpenServerSettingsAsync()
    {
        await Shell.Current.GoToAsync("settings");
    }

    private void ApplyDto(MobileProfileDto dto)
    {
        FullName = dto.FullName ?? string.Empty;
        PreferredName = dto.PreferredName ?? string.Empty;
        BirthDateText = dto.BirthDate ?? string.Empty;
        Location = dto.Location ?? string.Empty;
        CurrencyCode = string.IsNullOrWhiteSpace(dto.CurrencyCode) ? "USD" : dto.CurrencyCode;
        Occupation = dto.Occupation ?? string.Empty;
        Education = dto.Education ?? string.Empty;
        Skills = dto.Skills ?? string.Empty;
        Interests = dto.Interests ?? string.Empty;
        Goals = dto.Goals ?? string.Empty;
        Preferences = dto.Preferences ?? string.Empty;
        AllowFinanceContextInAi = dto.AllowFinanceContextInAi;
        AllowHealthContextInAi = dto.AllowHealthContextInAi;

        AiRuntimeSummary = dto.IsGroqConfigured
            ? $"Groq Connected • Model: {dto.ConfiguredModel}"
            : "Groq API key not configured on server yet.";
    }

    private static string? EmptyToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

