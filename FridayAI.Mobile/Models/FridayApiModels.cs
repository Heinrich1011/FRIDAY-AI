using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace FridayAI.Mobile.Models;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(MobileHealthResponse))]
[JsonSerializable(typeof(FridayChatRequestDto))]
[JsonSerializable(typeof(FridayChatResponseDto))]
[JsonSerializable(typeof(List<ChatSessionSummaryDto>))]
[JsonSerializable(typeof(ChatSessionDetailDto))]
[JsonSerializable(typeof(TasksResponseDto))]
[JsonSerializable(typeof(CreateTaskRequestDto))]
[JsonSerializable(typeof(MobileTaskItemDto))]
[JsonSerializable(typeof(DashboardSummaryDto))]
[JsonSerializable(typeof(MobileProfileDto))]
[JsonSerializable(typeof(SaveMobileProfileRequestDto))]
[JsonSerializable(typeof(ExportedFileItemDto))]
[JsonSerializable(typeof(ReportArtifactInfoDto))]
public sealed partial class FridayJsonContext : JsonSerializerContext
{
}

public sealed class MobileHealthResponse
{
    public string Status { get; set; } = string.Empty;
    public bool GroqConfigured { get; set; }
    public string GroqModel { get; set; } = string.Empty;
    public int McpToolCount { get; set; }
    public bool RequiresMobileKey { get; set; }
    public DateTime ServerUtc { get; set; }
}

public sealed class FridayChatRequestDto
{
    public Guid? SessionId { get; set; }
    public string Message { get; set; } = string.Empty;
    public int ClientTimezoneOffsetMinutes { get; set; }
    public bool DebugMode { get; set; }
    public string InputMode { get; set; } = "text";
}

public sealed class FridayChatResponseDto
{
    public Guid SessionId { get; set; }
    public string SessionTitle { get; set; } = "Conversation";
    public string Message { get; set; } = string.Empty;
    public string? SpokenSummary { get; set; }
    public string InputMode { get; set; } = "text";
    public TableResultDto? Table { get; set; }
    public ChartConfigurationDto? Chart { get; set; }
    public ReportArtifactInfoDto? Report { get; set; }
    public PendingConfirmationDto? PendingConfirmation { get; set; }
    public List<string> ActivitySummary { get; set; } = new();
    public List<string>? DebugToolsCalled { get; set; }
    public string CorrelationId { get; set; } = string.Empty;
    public bool IsError { get; set; }
    public DateTime TimestampUtc { get; set; }
}

public sealed class PendingConfirmationDto
{
    public Guid ConfirmationId { get; set; }
    public string ToolName { get; set; } = string.Empty;
    public string TargetSummary { get; set; } = string.Empty;
    public string PromptMessage { get; set; } = string.Empty;
}

public sealed class TableResultDto
{
    public string Title { get; set; } = string.Empty;
    public List<string> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
    public string? FooterSummary { get; set; }
    public string? SourceDescription { get; set; }
}

public sealed class ChartConfigurationDto
{
    public string ChartType { get; set; } = "bar";
    public string Title { get; set; } = string.Empty;
    public List<string> Labels { get; set; } = new();
    public string SourceDescription { get; set; } = string.Empty;
}

public sealed class ExportedFileItemDto
{
    public string ExportId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public long SizeBytes { get; set; }
    public string DownloadUrl { get; set; } = string.Empty;

    public string FormatBadge => string.IsNullOrWhiteSpace(Format) ? "FILE" : Format.Trim().ToUpperInvariant();
    public string SizeDisplay => SizeBytes < 1024
        ? $"{SizeBytes} B"
        : SizeBytes < 1024 * 1024
            ? $"{SizeBytes / 1024.0:0.0} KB"
            : $"{SizeBytes / (1024.0 * 1024.0):0.00} MB";
}

public sealed class ReportArtifactInfoDto
{
    public string ReportId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public string PdfDownloadUrl { get; set; } = string.Empty;
    public string DocxDownloadUrl { get; set; } = string.Empty;
    public List<ExportedFileItemDto> Files { get; set; } = new();

    public List<ExportedFileItemDto> GetDownloadableFiles()
    {
        if (Files.Count > 0) return Files;
        var list = new List<ExportedFileItemDto>();
        if (!string.IsNullOrWhiteSpace(PdfDownloadUrl))
        {
            list.Add(new ExportedFileItemDto
            {
                ExportId = ReportId,
                FileName = $"{(string.IsNullOrWhiteSpace(ReportId) ? "friday_report" : ReportId)}.pdf",
                Format = "pdf",
                ContentType = "application/pdf",
                DownloadUrl = PdfDownloadUrl
            });
        }

        if (!string.IsNullOrWhiteSpace(DocxDownloadUrl))
        {
            list.Add(new ExportedFileItemDto
            {
                ExportId = ReportId,
                FileName = $"{(string.IsNullOrWhiteSpace(ReportId) ? "friday_report" : ReportId)}.docx",
                Format = "docx",
                ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                DownloadUrl = DocxDownloadUrl
            });
        }

        return list;
    }
}

public sealed class ChatSessionSummaryDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public int MessageCount { get; set; }
    public string LastPreview { get; set; } = string.Empty;

    public string UpdatedDisplay => UpdatedAtUtc.ToLocalTime().ToString("MMM d, h:mm tt");
    public string MetaDisplay => $"{MessageCount} msg{(MessageCount == 1 ? "" : "s")} • {UpdatedDisplay}";
}

public sealed class ChatSessionDetailDto
{
    public Guid SessionId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
    public List<ChatMessageDto> Messages { get; set; } = new();
    public PendingConfirmationDto? PendingConfirmation { get; set; }
}

public sealed class ChatMessageDto
{
    public long Id { get; set; }
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    public List<string> ActivitySummary { get; set; } = new();
    public TableResultDto? Table { get; set; }
    public ReportArtifactInfoDto? Report { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class TasksResponseDto
{
    public int PendingCount { get; set; }
    public int OverdueCount { get; set; }
    public int TodayCount { get; set; }
    public int CompletedCount { get; set; }
    public int HighPriorityCount { get; set; }
    public List<MobileTaskItemDto> Tasks { get; set; } = new();
}

public sealed class MobileTaskItemDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Status { get; set; } = "Pending";
    public string Priority { get; set; } = "Medium";
    public bool IsCompleted { get; set; }
    public bool IsOverdue { get; set; }
    public bool IsDueToday { get; set; }
    public DateTime? DueDateUtc { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? Category { get; set; }
    public string? Notes { get; set; }
    public string? ProjectName { get; set; }

    public string CompleteButtonText => IsCompleted ? "✓" : "○";
    public Color CompleteButtonColor => IsCompleted ? Color.FromArgb("#10B981") : Color.FromArgb("#475569");
    public TextDecorations TitleDecorations => IsCompleted ? TextDecorations.Strikethrough : TextDecorations.None;
    public Color TitleColor => IsCompleted ? Color.FromArgb("#94A3B8") : Color.FromArgb("#F1F5F9");

    public string PriorityLabel => Priority.ToUpperInvariant();

    public Color PriorityColor => Priority switch
    {
        "Critical" => Color.FromArgb("#EF4444"),
        "High" => Color.FromArgb("#F59E0B"),
        "Medium" => Color.FromArgb("#06B6D4"),
        _ => Color.FromArgb("#64748B")
    };

    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (IsOverdue) parts.Add("OVERDUE");
            else if (IsDueToday) parts.Add("DUE TODAY");

            if (DueDateUtc.HasValue)
                parts.Add($"Due {DueDateUtc.Value.ToLocalTime():MMM d}");

            if (!string.IsNullOrWhiteSpace(Category))
                parts.Add(Category);

            if (!string.IsNullOrWhiteSpace(ProjectName))
                parts.Add(ProjectName);

            return parts.Count > 0 ? string.Join(" • ", parts) : Status;
        }
    }

    public Color MetaColor => IsOverdue ? Color.FromArgb("#FCA5A5") : Color.FromArgb("#94A3B8");
}

public sealed class CreateTaskRequestDto
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string Priority { get; set; } = "Medium";
    public DateTime? DueDateUtc { get; set; }
    public string? Category { get; set; }
    public string? Notes { get; set; }
}

public sealed class DashboardSummaryDto
{
    public string GreetingName { get; set; } = string.Empty;
    public int TodayTasksCount { get; set; }
    public int CompletedTasksThisWeekCount { get; set; }
    public int OverdueTasksCount { get; set; }
    public int UpcomingEventsCount { get; set; }
    public int ActiveProjectsCount { get; set; }
    public decimal MonthlyExpensesTotal { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public bool IsGroqConfigured { get; set; }
    public int RegisteredMcpToolsCount { get; set; }
    public List<DashboardTaskSummaryDto> TodayAndOverdueTasks { get; set; } = new();
    public List<DashboardEventSummaryDto> UpcomingEvents { get; set; } = new();
    public List<DashboardProjectSummaryDto> ActiveProjects { get; set; } = new();
}

public sealed class DashboardTaskSummaryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTime? DueDateUtc { get; set; }
    public bool IsOverdue { get; set; }
    public string? ProjectName { get; set; }
}

public sealed class DashboardEventSummaryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime StartDateTimeUtc { get; set; }
    public string? Location { get; set; }
    public string? Category { get; set; }

    public string TimeDisplay => StartDateTimeUtc.ToLocalTime().ToString("ddd MMM d, h:mm tt");
}

public sealed class DashboardProjectSummaryDto
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public int TotalTasks { get; set; }
    public int CompletedTasks { get; set; }

    public string ProgressDisplay => $"{CompletedTasks}/{TotalTasks} tasks";
}

public sealed class MobileProfileDto
{
    public string? FullName { get; set; }
    public string? PreferredName { get; set; }
    public string? BirthDate { get; set; }
    public string? Location { get; set; }
    public string? Occupation { get; set; }
    public string? Education { get; set; }
    public string? Skills { get; set; }
    public string? Interests { get; set; }
    public string? Goals { get; set; }
    public string? Preferences { get; set; }
    public string? TimeZoneId { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public bool AllowFinanceContextInAi { get; set; } = true;
    public bool AllowHealthContextInAi { get; set; } = true;
    public bool IsGroqConfigured { get; set; }
    public string ConfiguredModel { get; set; } = string.Empty;
    public DateTime? UpdatedAtUtc { get; set; }
}

public sealed class SaveMobileProfileRequestDto
{
    public string? FullName { get; set; }
    public string? PreferredName { get; set; }
    public string? BirthDate { get; set; }
    public string? Location { get; set; }
    public string? Occupation { get; set; }
    public string? Education { get; set; }
    public string? Skills { get; set; }
    public string? Interests { get; set; }
    public string? Goals { get; set; }
    public string? Preferences { get; set; }
    public string? TimeZoneId { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public bool AllowFinanceContextInAi { get; set; } = true;
    public bool AllowHealthContextInAi { get; set; } = true;
}

public partial class UiChatMessage : ObservableObject
{
    [ObservableProperty]
    public partial string Role { get; set; } = "assistant";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    public partial string Text { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ActivitySummaryText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTables))]
    public partial List<TableResultDto> Tables { get; set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReport), nameof(ExportFiles))]
    public partial ReportArtifactInfoDto? Report { get; set; }

    [ObservableProperty]
    public partial PendingConfirmationDto? PendingConfirmation { get; set; }

    [ObservableProperty]
    public partial string TimestampText { get; set; } = DateTime.Now.ToString("h:mm tt");

    [ObservableProperty]
    public partial bool IsError { get; set; }

    public bool IsUser => string.Equals(Role, "user", StringComparison.OrdinalIgnoreCase);
    public bool IsAssistant => !IsUser;
    public bool HasText => !string.IsNullOrWhiteSpace(Text);
    public bool HasActivitySummary => !string.IsNullOrWhiteSpace(ActivitySummaryText);
    public bool HasTables => Tables.Count > 0;
    public List<ExportedFileItemDto> ExportFiles => Report?.GetDownloadableFiles() ?? new();
    public bool HasReport => ExportFiles.Count > 0;
    public bool HasPendingConfirmation => PendingConfirmation is not null;
}

