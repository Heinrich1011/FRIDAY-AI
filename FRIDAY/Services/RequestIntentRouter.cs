using System.Text.RegularExpressions;
using Friday.Core.Models;

namespace FRIDAY.Services;

public enum FridayRouteKind
{
    PersonalMcp = 0,
    GeneralKnowledge = 1,
    CurrentWebInfo = 2,
    HybridProjectAndGeneral = 3
}

/// <summary>
/// Intelligently routes user requests so general knowledge goes straight to Groq,
/// time-sensitive questions trigger live web search, personal actions/records use MCP,
/// and blended project questions combine both seamlessly.
/// </summary>
public class RequestIntentRouter
{
    public FridayRouteKind Classify(string userMessage, ConversationTurnContext? turnContext)
    {
        var msg = (userMessage ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(msg))
        {
            return FridayRouteKind.GeneralKnowledge;
        }

        var lower = msg.ToLowerInvariant();

        bool hasPersonalPossessive = ContainsAnyWord(lower,
            "my", "mine", "me", "i", "myself")
            || lower.Contains("my project")
            || lower.Contains("friday project")
            || lower.Contains("this project");

        bool hasWorkspaceEntitySignal = ContainsAnyWord(lower,
            "task", "tasks", "todo", "to-do", "checklist", "overdue", "backlog",
            "schedule", "scheduled", "calendar", "event", "events", "appointment", "appointments",
            "meeting", "meetings", "agenda", "remind", "reminder", "reminders",
            "note", "notes", "memo", "memos", "journal",
            "expense", "expenses", "spend", "spent", "spending", "budget", "budgets", "transaction", "transactions",
            "health", "wellness", "sleep", "slept", "workout", "workouts", "weight", "hydration",
            "file", "files", "document", "documents", "folder", "folders", "approved",
            "report", "pdf", "docx", "profile", "occupation", "currency", "timezone")
            || lower.Contains("who am i")
            || lower.Contains("my name")
            || lower.Contains("about me");

        bool hasCrudActionVerb = ContainsAnyWord(lower,
            "add", "create", "delete", "remove", "erase", "update", "rename", "edit",
            "mark", "complete", "finish", "reschedule", "log", "record", "export")
            && (hasWorkspaceEntitySignal || hasPersonalPossessive || turnContext?.RecentItems.Count > 0);

        bool hasPersonalPlanningSignal = lower.Contains("what should i")
            || lower.Contains("what do i need")
            || lower.Contains("what's on my plate")
            || lower.Contains("prioritize")
            || lower.Contains("focus today")
            || lower.Contains("summarize my week")
            || lower.Contains("weekly summary")
            || lower.Contains("productivity");

        bool hasExplicitExportPhrase = ContainsAnyWord(lower, "export", "exportable", "download", "downloadable")
            || lower.Contains("give me a file")
            || lower.Contains("give me the file")
            || lower.Contains("create a file")
            || lower.Contains("generate a file")
            || lower.Contains("save as ")
            || lower.Contains("export as ")
            || lower.Contains("export to ")
            || lower.Contains("convert to ");

        bool mentionsExportFormat = ContainsAnyWord(lower,
            "pdf", "docx", "xlsx", "xls", "excel", "spreadsheet",
            "pptx", "ppt", "powerpoint", "slides", "presentation",
            "csv", "tsv", "json", "xml", "yaml", "yml",
            "html", "rtf", "ics", "ical", "svg", "sql", "zip", "txt", "markdown")
            || Regex.IsMatch(lower, @"\.(pdf|docx|xlsx|xls|pptx|ppt|csv|tsv|json|xml|ya?ml|md|txt|html?|rtf|ics|svg|sql|zip|py|cs|js|ts|ps1|sh)\b", RegexOptions.CultureInvariant);

        bool hasExportCreationVerb = ContainsAnyWord(lower,
            "export", "exportable", "download", "downloadable", "give", "create",
            "make", "generate", "save", "build", "prepare", "convert", "turn", "produce", "send", "write");

        bool hasExportFileIntent = hasExplicitExportPhrase
            || (mentionsExportFormat && hasExportCreationVerb && !lower.StartsWith("what is ", StringComparison.Ordinal) && !lower.StartsWith("explain ", StringComparison.Ordinal));

        bool hasTimeSensitiveWebSignal =
            lower.Contains("latest news")
            || lower.Contains("current weather")
            || lower.Contains("weather forecast")
            || lower.Contains("weather in ")
            || lower.Contains("weather today")
            || lower.Contains("current president")
            || lower.Contains("current prime minister")
            || lower.Contains("current ceo")
            || lower.Contains("latest version")
            || lower.Contains("newest version")
            || lower.Contains("latest release")
            || lower.Contains("current price")
            || lower.Contains("stock price")
            || lower.Contains("exchange rate")
            || lower.Contains("happened today")
            || lower.Contains("news today")
            || lower.Contains("current trends")
            || lower.Contains("trending now")
            || (ContainsAnyWord(lower, "weather", "forecast", "news") && !hasWorkspaceEntitySignal && !hasPersonalPossessive)
            || (ContainsAnyWord(lower, "latest", "newest", "current", "currently", "live", "recent", "today")
                && ContainsAnyWord(lower, "news", "weather", "version", "release", "president", "leader", "price", "score", "rate", "winner", "election", "update", "trends")
                && !hasWorkspaceEntitySignal
                && !hasPersonalPossessive);

        bool hasGeneralExplanationCue =
            lower.StartsWith("what is ")
            || lower.StartsWith("what's ")
            || lower.StartsWith("what are ")
            || lower.StartsWith("who was ")
            || lower.StartsWith("who is ")
            || lower.StartsWith("explain ")
            || lower.StartsWith("teach me")
            || lower.StartsWith("help me understand")
            || lower.StartsWith("how does ")
            || lower.StartsWith("how do ")
            || lower.StartsWith("why does ")
            || lower.StartsWith("why do ")
            || lower.StartsWith("what causes ")
            || lower.StartsWith("give me an explanation")
            || lower.StartsWith("define ")
            || ContainsAnyWord(lower, "difference between", "compare", "simpler terms", "in simple terms", "eli5")
            || lower.Contains("difference between");

        bool isProjectTieIn = lower.Contains("friday project")
            || lower.Contains("my project")
            || lower.Contains("our project")
            || lower.Contains("using my")
            || lower.Contains("in my workspace")
            || lower.Contains("for my project")
            || lower.Contains("from my notes")
            || lower.Contains("my projects")
            || lower.Contains("my goals");

        // 1. Live time-sensitive external web info (when not asking about user's personal SQLite records or exportable files)
        if (hasTimeSensitiveWebSignal && !hasWorkspaceEntitySignal && !hasPersonalPlanningSignal && !hasCrudActionVerb && !hasExportFileIntent)
        {
            return FridayRouteKind.CurrentWebInfo;
        }

        // 2. Hybrid personal + general knowledge (including general-knowledge exportable file requests!)
        if ((hasGeneralExplanationCue || ContainsAnyWord(lower, "recommend", "suggest", "apply", "example")) && isProjectTieIn)
        {
            return FridayRouteKind.HybridProjectAndGeneral;
        }

        if (hasExportFileIntent)
        {
            return (hasWorkspaceEntitySignal || hasPersonalPlanningSignal || hasPersonalPossessive)
                ? FridayRouteKind.PersonalMcp
                : FridayRouteKind.HybridProjectAndGeneral;
        }

        // 3. Explicit personal data / MCP actions / planning
        if (hasCrudActionVerb || hasWorkspaceEntitySignal || hasPersonalPlanningSignal)
        {
            return FridayRouteKind.PersonalMcp;
        }

        // 4. Follow-up turn resolution: preserve GeneralKnowledge if previous turn was GeneralKnowledge and no personal signal exists
        bool isFollowUpQuestion = ContainsAnyWord(lower, "it", "that", "those", "this", "them", "they", "which one", "why", "how", "more", "simpler", "simple", "example", "examples");
        if (isFollowUpQuestion && turnContext is not null)
        {
            if (isProjectTieIn)
            {
                return FridayRouteKind.HybridProjectAndGeneral;
            }

            if (string.Equals(turnContext.LastRouteKind, nameof(FridayRouteKind.GeneralKnowledge), StringComparison.OrdinalIgnoreCase)
                || string.Equals(turnContext.LastRouteKind, nameof(FridayRouteKind.CurrentWebInfo), StringComparison.OrdinalIgnoreCase))
            {
                return FridayRouteKind.GeneralKnowledge;
            }

            if (turnContext.RecentModules.Count > 0 || turnContext.LastTask is not null || turnContext.LastProject is not null || turnContext.LastEvent is not null || turnContext.LastNote is not null)
            {
                return FridayRouteKind.PersonalMcp;
            }
        }

        // 5. Default conversational / greetings / general knowledge questions directly to Groq!
        return FridayRouteKind.GeneralKnowledge;
    }

    private static bool ContainsAnyWord(string lowerText, params string[] keywords)
    {
        foreach (var kw in keywords)
        {
            if (Regex.IsMatch(lowerText, $@"\b{Regex.Escape(kw)}\b", RegexOptions.CultureInvariant))
                return true;
        }
        return false;
    }
}
