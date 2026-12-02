namespace FridayAI.Mobile.Services;

public static class MobileThemeColors
{
    public static bool IsLight => Application.Current?.RequestedTheme == AppTheme.Light;

    public static Color TextPrimary => IsLight ? Color.FromArgb("#0F172A") : Color.FromArgb("#F1F5F9");
    public static Color TextMuted => IsLight ? Color.FromArgb("#475569") : Color.FromArgb("#94A3B8");
    public static Color CyanAccent => IsLight ? Color.FromArgb("#0369A1") : Color.FromArgb("#22D3EE");
    public static Color Surface => IsLight ? Color.FromArgb("#FFFFFF") : Color.FromArgb("#111827");
    public static Color Surface2 => IsLight ? Color.FromArgb("#E9EFF7") : Color.FromArgb("#1E293B");
    public static Color Border => IsLight ? Color.FromArgb("#CBD5E1") : Color.FromArgb("#2D3B52");

    public static Color StatusSuccess => IsLight ? Color.FromArgb("#047857") : Color.FromArgb("#10B981");
    public static Color StatusWarning => IsLight ? Color.FromArgb("#B45309") : Color.FromArgb("#F59E0B");
    public static Color StatusError => IsLight ? Color.FromArgb("#B91C1C") : Color.FromArgb("#EF4444");
    public static Color StatusErrorSoft => IsLight ? Color.FromArgb("#B91C1C") : Color.FromArgb("#FCA5A5");

    public static Color VoiceToggleBg(bool enabled) => enabled
        ? (IsLight ? Color.FromArgb("#E0F2FE") : Color.FromArgb("#083344"))
        : (IsLight ? Color.FromArgb("#E9EFF7") : Color.FromArgb("#1E293B"));

    public static Color VoiceToggleBorder(bool enabled) => enabled
        ? (IsLight ? Color.FromArgb("#0284C7") : Color.FromArgb("#22D3EE"))
        : (IsLight ? Color.FromArgb("#94A3B8") : Color.FromArgb("#475569"));

    public static Color VoiceDot(bool enabled) => enabled
        ? (IsLight ? Color.FromArgb("#0284C7") : Color.FromArgb("#22D3EE"))
        : (IsLight ? Color.FromArgb("#64748B") : Color.FromArgb("#64748B"));

    public static (Color Bg, Color Border, Color Text) LocationBadge(MobileLocationState state)
    {
        if (IsLight)
        {
            return state switch
            {
                MobileLocationState.Tracking => (Color.FromArgb("#DCFCE7"), Color.FromArgb("#16A34A"), Color.FromArgb("#166534")),
                MobileLocationState.Active => (Color.FromArgb("#E0F2FE"), Color.FromArgb("#0284C7"), Color.FromArgb("#0369A1")),
                MobileLocationState.Requesting => (Color.FromArgb("#EEF2FF"), Color.FromArgb("#4F46E5"), Color.FromArgb("#3730A3")),
                MobileLocationState.Denied or MobileLocationState.Unavailable or MobileLocationState.Error
                    => (Color.FromArgb("#FEF2F2"), Color.FromArgb("#EF4444"), Color.FromArgb("#991B1B")),
                _ => (Color.FromArgb("#E9EFF7"), Color.FromArgb("#CBD5E1"), Color.FromArgb("#334155"))
            };
        }

        return state switch
        {
            MobileLocationState.Tracking => (Color.FromArgb("#064E3B"), Color.FromArgb("#10B981"), Color.FromArgb("#6EE7B7")),
            MobileLocationState.Active => (Color.FromArgb("#083344"), Color.FromArgb("#22D3EE"), Color.FromArgb("#67E8F9")),
            MobileLocationState.Requesting => (Color.FromArgb("#1E1B4B"), Color.FromArgb("#6366F1"), Color.FromArgb("#C7D2FE")),
            MobileLocationState.Denied or MobileLocationState.Unavailable or MobileLocationState.Error
                => (Color.FromArgb("#450A0A"), Color.FromArgb("#EF4444"), Color.FromArgb("#FCA5A5")),
            _ => (Color.FromArgb("#1E293B"), Color.FromArgb("#475569"), Color.FromArgb("#CBD5E1"))
        };
    }
}

