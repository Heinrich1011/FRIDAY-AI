using System.Text.RegularExpressions;

namespace FridayAI.Mobile.Services;

public enum MobileLocationAction
{
    None = 0,
    Locate = 1,
    StartTracking = 2,
    StopTracking = 3,
    Center = 4
}

public static partial class MobileLocationIntentParser
{
    private static readonly Regex StopTrackingRegex = MyStopTrackingRegex();
    private static readonly Regex StartTrackingRegex = MyStartTrackingRegex();
    private static readonly Regex CenterMapRegex = MyCenterMapRegex();
    private static readonly Regex LocateRegex = MyLocateRegex();
    private static readonly Regex ExplicitSelfLocateRegex = MyExplicitSelfLocateRegex();
    private static readonly Regex ExcludedTermsRegex = MyExcludedTermsRegex();

    [GeneratedRegex(@"\b(stop|disable|end|pause|turn\s+off|hide)\b.*\b(tracking|live\s+location|location|gps|map)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyStopTrackingRegex();

    [GeneratedRegex(@"\b(start|enable|turn\s+on|begin|follow|keep|live|monitor)\b.*\b(tracking|live\s+location|location|gps)\b|\btrack\s+(my\s+)?location\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyStartTrackingRegex();

    [GeneratedRegex(@"\b(re-?center|center|focus|zoom)\b.*\b(map|my\s+location|position|me)\b|\bback\s+to\s+my\s+location\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyCenterMapRegex();

    [GeneratedRegex(@"\bwhere\s+am\s+i\b|\blocate\s+me\b|\b(show|find|get|check|open|what'?s|what\s+is)\b.*\b(my\s+)?(current\s+|live\s+)?(location|gps|coordinates|position|map)\b|\bshow\s+(the\s+)?map\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyLocateRegex();

    [GeneratedRegex(@"\bwhere\s+am\s+i\b|\bmy\s+(current\s+)?(location|gps|coordinates)\b|\blocate\s+me\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyExplicitSelfLocateRegex();

    [GeneratedRegex(@"\b(expense|income|budget|finance|workout|exercise|calorie|task|tasks|todo|project|milestone|translate|weather\s+forecast|tomorrow'?s\s+weather|news)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MyExcludedTermsRegex();

    public static MobileLocationAction Parse(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            return MobileLocationAction.None;

        var text = prompt.Trim();

        // Avoid hijacking non-location questions (unless user explicitly says "where am I" / "my location").
        if (ExcludedTermsRegex.IsMatch(text) && !ExplicitSelfLocateRegex.IsMatch(text))
            return MobileLocationAction.None;

        if (StopTrackingRegex.IsMatch(text))
            return MobileLocationAction.StopTracking;

        if (StartTrackingRegex.IsMatch(text))
            return MobileLocationAction.StartTracking;

        if (CenterMapRegex.IsMatch(text))
            return MobileLocationAction.Center;

        if (LocateRegex.IsMatch(text))
            return MobileLocationAction.Locate;

        return MobileLocationAction.None;
    }
}

