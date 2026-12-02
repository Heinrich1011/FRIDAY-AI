namespace FridayAI.Mobile.Services;

public sealed class AppSettingsService
{
    private const string BaseUrlKey = "friday_backend_base_url";
    private const string MobileApiKeyKey = "friday_mobile_api_key";
    private const string ActiveSessionKey = "friday_active_session_id";
    private const string ThemeKey = "friday_app_theme";

    public const string ThemeDark = "Dark";
    public const string ThemeLight = "Light";

    public const string DefaultCloudUrl = "https://friday-ai.onrender.com";
    public const string DefaultEmulatorUrl = "http://10.0.2.2:5200";
    public const string DefaultDesktopUrl = "http://localhost:5200";

    public string BackendBaseUrl
    {
        get
        {
            var saved = Preferences.Default.Get(BaseUrlKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(saved))
                return NormalizeBaseUrl(saved);

            if (DeviceInfo.Platform == DevicePlatform.Android)
            {
                return DeviceInfo.DeviceType == DeviceType.Virtual
                    ? DefaultEmulatorUrl
                    : DefaultCloudUrl;
            }

            return DefaultDesktopUrl;
        }
        set
        {
            Preferences.Default.Set(BaseUrlKey, NormalizeBaseUrl(value));
        }
    }

    public string MobileApiKey
    {
        get => Preferences.Default.Get(MobileApiKeyKey, string.Empty);
        set => Preferences.Default.Set(MobileApiKeyKey, value?.Trim() ?? string.Empty);
    }

    public bool IsLightMode
    {
        get => ReadSavedIsLightMode();
        set
        {
            Preferences.Default.Set(ThemeKey, value ? ThemeLight : ThemeDark);
            ApplyThemeToApp(value);
        }
    }

    public static bool ReadSavedIsLightMode()
    {
        var saved = Preferences.Default.Get(ThemeKey, ThemeDark);
        return string.Equals(saved, ThemeLight, StringComparison.OrdinalIgnoreCase);
    }

    public static void ApplyThemeToApp(bool isLight)
    {
        if (Application.Current is null) return;
        Application.Current.UserAppTheme = isLight ? AppTheme.Light : AppTheme.Dark;
    }

    public Guid? ActiveSessionId
    {
        get
        {
            var raw = Preferences.Default.Get(ActiveSessionKey, string.Empty);
            return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : null;
        }
        set
        {
            if (value.HasValue && value.Value != Guid.Empty)
                Preferences.Default.Set(ActiveSessionKey, value.Value.ToString());
            else
                Preferences.Default.Remove(ActiveSessionKey);
        }
    }

    public static string NormalizeBaseUrl(string? raw)
    {
        var trimmed = (raw ?? string.Empty).Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(trimmed))
            return DefaultEmulatorUrl;

        if (!trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = $"https://{trimmed}";
        }

        return trimmed;
    }

    public static bool TryValidateBaseUrl(string? raw, out string normalized, out string error)
    {
        normalized = NormalizeBaseUrl(raw);
        if (!Uri.TryCreate(normalized, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Enter a valid HTTP or HTTPS server URL (for example http://10.0.2.2:5200 or https://your-friday-host).";
            return false;
        }

        error = string.Empty;
        return true;
    }
}

