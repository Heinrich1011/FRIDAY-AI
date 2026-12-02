using System.Text;
using System.Text.RegularExpressions;

namespace FridayAI.Mobile.Services;

public sealed record VoiceSpeechSegment(string Text, float Pitch, float Rate, int PauseAfterMs);

/// <summary>
/// Transforms flat AI replies into expressive, matured, emotionally attentive speech segments.
/// Uses a slightly deeper, warmer baseline pitch and calm unhurried cadence with per-sentence
/// emotional inflection and natural breathing pauses.
/// </summary>
public static partial class MobileVoiceProsody
{
    public const float MatureBasePitch = 0.92f;
    public const float MatureBaseRate = 0.91f;

    [GeneratedRegex(@"(?<=[\.!\?])\s+|\n+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"\b(sorry|apolog|unfortunately|couldn't|cannot|unable|overdue|late|missed|stress|overwhelm|careful|issue|error|problem|worry|tough|hard|concern|hope|remember|breathe|take care|denied|offline)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmpatheticCueRegex();

    [GeneratedRegex(@"\b(great|glad|happy|wonderful|awesome|proud|congrat|well done|completed|finished|saved|welcome|good morning|good afternoon|good evening|thank|pleasure|ready|excited|nice)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WarmEncouragementRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();

    public static IReadOnlyList<VoiceSpeechSegment> BuildSegments(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return Array.Empty<VoiceSpeechSegment>();

        var prepared = PrepareForNaturalSpeech(rawText);
        if (string.IsNullOrWhiteSpace(prepared))
            return Array.Empty<VoiceSpeechSegment>();

        var rawParts = SentenceSplitRegex().Split(prepared);
        var result = new List<VoiceSpeechSegment>();

        foreach (var rawPart in rawParts)
        {
            var sentence = rawPart.Trim();
            if (string.IsNullOrWhiteSpace(sentence))
                continue;

            var (pitch, rate, pauseMs) = AnalyzeSentenceProsody(sentence);
            result.Add(new VoiceSpeechSegment(sentence, pitch, rate, pauseMs));
        }

        if (result.Count > 0)
        {
            // No trailing wait needed on the final spoken sentence
            var last = result[^1];
            result[^1] = last with { PauseAfterMs = 0 };
        }

        return result;
    }

    private static (float Pitch, float Rate, int PauseMs) AnalyzeSentenceProsody(string sentence)
    {
        float pitch = MatureBasePitch;
        float rate = MatureBaseRate;
        int pauseMs = 175;

        bool isQuestion = sentence.EndsWith('?');
        bool hasEllipsis = sentence.Contains("...", StringComparison.Ordinal);
        bool isExclamation = sentence.EndsWith('!');
        bool isEmpathetic = EmpatheticCueRegex().IsMatch(sentence);
        bool isWarmPositive = WarmEncouragementRegex().IsMatch(sentence);

        if (isEmpathetic)
        {
            // Calm, empathetic alto resonance & unhurried reassuring pacing
            pitch -= 0.025f;
            rate -= 0.045f;
            pauseMs = 230;
        }
        else if (isWarmPositive)
        {
            // Sincere quiet warmth without sounding sharp or juvenile
            pitch += 0.02f;
            rate += 0.01f;
            pauseMs = 170;
        }

        if (isQuestion)
        {
            // Gentle conversational lift at question cues
            pitch += 0.035f;
            rate -= 0.01f;
            pauseMs = Math.Max(pauseMs, 210);
        }
        else if (isExclamation)
        {
            // Controlled, mature warmth rather than high squeaky exclamation
            pitch += 0.015f;
            pauseMs = Math.Max(pauseMs, 185);
        }

        if (hasEllipsis)
        {
            rate -= 0.025f;
            pauseMs = Math.Max(pauseMs, 260);
        }

        return (
            Pitch: Math.Clamp(pitch, 0.85f, 0.98f),
            Rate: Math.Clamp(rate, 0.83f, 0.96f),
            PauseMs: pauseMs);
    }

    private static string PrepareForNaturalSpeech(string input)
    {
        var s = input.Replace("\r\n", "\n").Replace('\r', '\n');
        s = Regex.Replace(s, @"\s*(?:—|–)\s*", ", ", RegexOptions.CultureInvariant);
        s = Regex.Replace(s, @"\s+--?\s+", ", ", RegexOptions.CultureInvariant);
        s = s.Replace(";", ", ");

        var lines = s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(MultiSpaceRegex().Replace(line, " ").Trim());
        }

        return sb.ToString().Trim();
    }
}

