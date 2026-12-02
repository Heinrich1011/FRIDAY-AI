using System.Text;
using System.Text.RegularExpressions;

namespace FridayAI.Mobile.Services;

public sealed record VoiceSpeechSegment(string Text, float Pitch, float Rate, int PauseAfterMs);

/// <summary>
/// Transforms flat AI replies into a lively, humanized, expressive woman's conversational voice.
/// Keeps natural feminine timbre (without robotic pitch drop) and brisk fluid pacing with minimal gaps.
/// </summary>
public static partial class MobileVoiceProsody
{
    public const float MatureBasePitch = 1.03f;
    public const float MatureBaseRate = 1.16f;

    [GeneratedRegex(@"(?<=[\.!\?])\s+|\n+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplitRegex();

    [GeneratedRegex(@"\b(sorry|apolog|unfortunately|couldn't|cannot|unable|overdue|late|missed|stress|overwhelm|careful|issue|error|problem|worry|tough|hard|concern|hope|remember|breathe|take care|denied|offline)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EmpatheticCueRegex();

    [GeneratedRegex(@"\b(great|glad|happy|wonderful|awesome|proud|congrat|well done|completed|finished|saved|welcome|good morning|good afternoon|good evening|thank|pleasure|ready|excited|nice|awesome|hey|hi)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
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
        int pauseMs = 55;

        bool isQuestion = sentence.EndsWith('?');
        bool hasEllipsis = sentence.Contains("...", StringComparison.Ordinal);
        bool isExclamation = sentence.EndsWith('!');
        bool isEmpathetic = EmpatheticCueRegex().IsMatch(sentence);
        bool isWarmPositive = WarmEncouragementRegex().IsMatch(sentence);

        if (isEmpathetic)
        {
            // Gentle, caring female warmth without sounding slow or masculine
            pitch -= 0.025f;
            rate -= 0.05f;
            pauseMs = 80;
        }
        else if (isWarmPositive)
        {
            // Bright, genuine feminine smile and lively rhythm
            pitch += 0.025f;
            rate += 0.03f;
            pauseMs = 50;
        }

        if (isQuestion)
        {
            // Natural rising conversational inflection on questions
            pitch += 0.035f;
            rate -= 0.01f;
            pauseMs = Math.Max(pauseMs, 75);
        }
        else if (isExclamation)
        {
            pitch += 0.02f;
            rate += 0.02f;
            pauseMs = Math.Max(pauseMs, 55);
        }

        if (hasEllipsis)
        {
            rate -= 0.03f;
            pauseMs = Math.Max(pauseMs, 95);
        }

        return (
            Pitch: Math.Clamp(pitch, 0.99f, 1.08f),
            Rate: Math.Clamp(rate, 1.06f, 1.26f),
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
