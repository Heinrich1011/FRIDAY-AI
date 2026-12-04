using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Friday.Core.Entities;
using Friday.Core.Enums;
using Friday.Core.Interfaces;
using Friday.Core.Models;
using Friday.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace FRIDAY.Controllers;

/// <summary>
/// Stateless JSON API for FridayAI.Mobile Android/MAUI clients.
/// Reuses existing FRIDAY orchestrator, dashboard, MCP modules, Groq client, and SQLite database
/// without altering or weakening web browser CSRF-protected routes.
/// </summary>
[ApiController]
[Route("api/mobile")]
public sealed class MobileApiController : ControllerBase
{
    private readonly IFridayOrchestrator _orchestrator;
    private readonly IDashboardService _dashboardService;
    private readonly FridayDbContext _db;
    private readonly IGroqLlmClient _groq;
    private readonly IMcpClient _mcpClient;
    private readonly IConfiguration _config;
    private readonly IHostEnvironment _env;
    private readonly ILogger<MobileApiController> _logger;

    public MobileApiController(
        IFridayOrchestrator orchestrator,
        IDashboardService dashboardService,
        FridayDbContext db,
        IGroqLlmClient groq,
        IMcpClient mcpClient,
        IConfiguration config,
        IHostEnvironment env,
        ILogger<MobileApiController> logger)
    {
        _orchestrator = orchestrator;
        _dashboardService = dashboardService;
        _db = db;
        _groq = groq;
        _mcpClient = mcpClient;
        _config = config;
        _env = env;
        _logger = logger;
    }

    [HttpGet("health")]
    public async Task<ActionResult<MobileHealthResponse>> GetHealth(CancellationToken ct)
    {
        var tools = await _mcpClient.ListToolsAsync(ct);
        var configuredKey = _config["MobileApi:ApiKey"];
        return Ok(new MobileHealthResponse
        {
            Status = "healthy",
            GroqConfigured = _groq.IsConfigured,
            GroqModel = _groq.ConfiguredModel,
            McpToolCount = tools.Count,
            RequiresMobileKey = !string.IsNullOrWhiteSpace(configuredKey),
            ServerUtc = DateTime.UtcNow
        });
    }

    [HttpPost("chat/send")]
    public async Task<ActionResult<FridayChatResponse>> SendChat([FromBody] FridayChatRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
        {
            return Unauthorized(new FridayChatResponse
            {
                Message = "Unauthorized mobile client key.",
                IsError = true,
                TimestampUtc = DateTime.UtcNow
            });
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Message))
        {
            return BadRequest(new FridayChatResponse
            {
                Message = "Please enter or speak a message.",
                IsError = true,
                TimestampUtc = DateTime.UtcNow
            });
        }

        request.InputMode = string.Equals(request.InputMode, "voice", StringComparison.OrdinalIgnoreCase)
            ? "voice"
            : "text";

        try
        {
            var response = await _orchestrator.ProcessMessageAsync(request, ct);
            return Ok(response);
        }
        catch (Exception ex)
        {
            var correlationId = Guid.NewGuid().ToString("N")[..12];
            if (_env.IsDevelopment())
            {
                _logger.LogError(
                    ex,
                    "Unhandled exception in MobileApiController.SendChat | CorrelationId={CorrelationId} ExceptionType={ExceptionType}",
                    correlationId,
                    ex.GetType().Name);
            }
            else
            {
                _logger.LogError(
                    "Unhandled exception in MobileApiController.SendChat | CorrelationId={CorrelationId} ExceptionType={ExceptionType}",
                    correlationId,
                    ex.GetType().Name);
            }

            return Ok(new FridayChatResponse
            {
                Message = "Friday is temporarily unable to process that request.",
                SpokenSummary = "I am temporarily unable to process that request.",
                CorrelationId = correlationId,
                IsError = true,
                TimestampUtc = DateTime.UtcNow
            });
        }
    }

    [HttpGet("chat/sessions")]
    public async Task<ActionResult<List<MobileChatSessionSummaryDto>>> GetSessions(CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var sessions = await _db.ChatSessions
            .AsNoTracking()
            .OrderByDescending(s => s.UpdatedAt)
            .Take(30)
            .Select(s => new MobileChatSessionSummaryDto
            {
                Id = s.Id,
                Title = s.Title,
                UpdatedAtUtc = s.UpdatedAt,
                CreatedAtUtc = s.CreatedAt,
                MessageCount = s.Messages.Count,
                LastPreview = s.Messages
                    .OrderByDescending(m => m.CreatedAt)
                    .Select(m => m.Content)
                    .FirstOrDefault() ?? string.Empty
            })
            .ToListAsync(ct);

        foreach (var item in sessions)
        {
            if (item.LastPreview.Length > 110)
                item.LastPreview = item.LastPreview[..107] + "...";
        }

        return Ok(sessions);
    }

    [HttpGet("chat/sessions/{sessionId:guid}")]
    public async Task<ActionResult<MobileChatSessionDetailDto>> GetSessionDetail(Guid sessionId, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var session = await _db.ChatSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, ct);

        if (session is null)
            return NotFound(new { error = "Conversation was not found." });

        var rawMessages = await _db.ChatMessages
            .AsNoTracking()
            .Where(m => m.ChatSessionId == sessionId)
            .OrderBy(m => m.CreatedAt)
            .Select(m => new
            {
                m.Id,
                m.Role,
                m.Content,
                m.ActivitySummaryJson,
                m.TableJson,
                m.ReportJson,
                m.CreatedAt
            })
            .ToListAsync(ct);

        var messages = rawMessages
            .Select(m => new MobileChatMessageDto
            {
                Id = m.Id,
                Role = m.Role,
                Content = m.Content,
                ActivitySummary = DeserializeSafe<List<string>>(m.ActivitySummaryJson) ?? new List<string>(),
                Table = DeserializeSafe<TableResult>(m.TableJson),
                Report = DeserializeSafe<ReportArtifactInfo>(m.ReportJson),
                CreatedAtUtc = m.CreatedAt
            })
            .ToList();

        var pending = await _db.PendingConfirmations
            .AsNoTracking()
            .Where(c => c.ChatSessionId == sessionId && !c.IsResolved && c.ExpiresAt > DateTime.UtcNow)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new PendingConfirmationDto
            {
                ConfirmationId = c.Id,
                ToolName = c.ToolName,
                TargetSummary = c.TargetSummary,
                PromptMessage = $"Please confirm action on {c.TargetSummary}."
            })
            .FirstOrDefaultAsync(ct);

        return Ok(new MobileChatSessionDetailDto
        {
            SessionId = session.Id,
            Title = session.Title,
            UpdatedAtUtc = session.UpdatedAt,
            Messages = messages,
            PendingConfirmation = pending
        });
    }

    [HttpDelete("chat/sessions/{sessionId:guid}")]
    public async Task<ActionResult<object>> DeleteSession(Guid sessionId, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        if (sessionId == Guid.Empty)
            return BadRequest(new { deleted = false });

        bool deleted = await _orchestrator.ClearSessionAsync(sessionId, ct);
        return Ok(new { deleted, sessionId });
    }

    [HttpGet("tasks")]
    public async Task<ActionResult<MobileTasksResponse>> GetTasks(
        [FromQuery] string filter = "all",
        [FromQuery] int? tzOffsetMinutes = null,
        CancellationToken ct = default)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var offset = TimeSpan.FromMinutes(Math.Clamp(tzOffsetMinutes ?? 0, -840, 840));
        var localTodayStart = (DateTime.UtcNow + offset).Date;
        var todayStartUtc = localTodayStart - offset;
        var tomorrowStartUtc = todayStartUtc.AddDays(1);

        var allTasks = await _db.Tasks
            .AsNoTracking()
            .Include(t => t.Project)
            .OrderBy(t => t.Status == TaskItemStatus.Completed ? 1 : 0)
            .ThenByDescending(t => t.Priority)
            .ThenBy(t => t.DueDate ?? DateTime.MaxValue)
            .Take(150)
            .ToListAsync(ct);

        var dtos = allTasks.Select(t => ToTaskDto(t, todayStartUtc, tomorrowStartUtc)).ToList();

        var normalizedFilter = (filter ?? "all").Trim().ToLowerInvariant();
        IEnumerable<MobileTaskDto> filtered = normalizedFilter switch
        {
            "open" or "pending" => dtos.Where(t => !t.IsCompleted && !string.Equals(t.Status, nameof(TaskItemStatus.Cancelled), StringComparison.OrdinalIgnoreCase)),
            "overdue" => dtos.Where(t => t.IsOverdue),
            "completed" => dtos.Where(t => t.IsCompleted),
            "high" => dtos.Where(t => !t.IsCompleted && (t.Priority == nameof(PriorityLevel.High) || t.Priority == nameof(PriorityLevel.Critical))),
            _ => dtos
        };

        return Ok(new MobileTasksResponse
        {
            PendingCount = dtos.Count(t => !t.IsCompleted && !string.Equals(t.Status, nameof(TaskItemStatus.Cancelled), StringComparison.OrdinalIgnoreCase)),
            OverdueCount = dtos.Count(t => t.IsOverdue),
            TodayCount = dtos.Count(t => t.IsDueToday && !t.IsCompleted),
            CompletedCount = dtos.Count(t => t.IsCompleted),
            HighPriorityCount = dtos.Count(t => !t.IsCompleted && (t.Priority == nameof(PriorityLevel.High) || t.Priority == nameof(PriorityLevel.Critical))),
            Tasks = filtered.ToList()
        });
    }

    [HttpPost("tasks")]
    public async Task<ActionResult<MobileTaskDto>> CreateTask([FromBody] MobileCreateTaskRequest request, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        if (request is null || string.IsNullOrWhiteSpace(request.Title))
            return BadRequest(new { error = "Task title is required." });

        var priority = Enum.TryParse<PriorityLevel>(request.Priority, ignoreCase: true, out var parsedPriority)
            ? parsedPriority
            : PriorityLevel.Medium;

        var now = DateTime.UtcNow;
        var entity = new TaskItem
        {
            Title = request.Title.Trim()[..Math.Min(250, request.Title.Trim().Length)],
            Description = TrimNull(request.Description, 2000),
            Priority = priority,
            Status = TaskItemStatus.Pending,
            DueDate = request.DueDateUtc?.ToUniversalTime(),
            Category = TrimNull(request.Category, 100),
            Notes = TrimNull(request.Notes, 2000),
            CreatedAt = now,
            UpdatedAt = now
        };

        _db.Tasks.Add(entity);
        await _db.SaveChangesAsync(ct);

        var localTodayStart = now.Date;
        var dto = ToTaskDto(entity, localTodayStart, localTodayStart.AddDays(1));
        return CreatedAtAction(nameof(GetTasks), new { id = entity.Id }, dto);
    }

    [HttpPost("tasks/{id:int}/toggle")]
    public async Task<ActionResult<MobileTaskDto>> ToggleTask(int id, [FromQuery] int? tzOffsetMinutes = null, CancellationToken ct = default)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var task = await _db.Tasks.Include(t => t.Project).FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
            return NotFound(new { error = "Task not found." });

        if (task.Status == TaskItemStatus.Completed)
        {
            task.Status = TaskItemStatus.Pending;
            task.CompletedAt = null;
        }
        else
        {
            task.Status = TaskItemStatus.Completed;
            task.CompletedAt = DateTime.UtcNow;
        }

        task.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var offset = TimeSpan.FromMinutes(Math.Clamp(tzOffsetMinutes ?? 0, -840, 840));
        var localTodayStart = (DateTime.UtcNow + offset).Date;
        var todayStartUtc = localTodayStart - offset;
        var tomorrowStartUtc = todayStartUtc.AddDays(1);

        return Ok(ToTaskDto(task, todayStartUtc, tomorrowStartUtc));
    }

    [HttpDelete("tasks/{id:int}")]
    public async Task<ActionResult<object>> DeleteTask(int id, CancellationToken ct)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var task = await _db.Tasks.FirstOrDefaultAsync(t => t.Id == id, ct);
        if (task is null)
            return NotFound(new { deleted = false, error = "Task not found." });

        _db.Tasks.Remove(task);
        await _db.SaveChangesAsync(ct);
        return Ok(new { deleted = true, id });
    }

    [HttpGet("summary")]
    public async Task<ActionResult<DashboardViewModel>> GetSummary([FromQuery] int? tzOffsetMinutes = null, CancellationToken ct = default)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var offset = TimeSpan.FromMinutes(Math.Clamp(tzOffsetMinutes ?? 0, -840, 840));
        var summary = await _dashboardService.GetDashboardAsync(offset, ct);
        return Ok(summary);
    }

    [HttpGet("profile")]
    public async Task<ActionResult<MobileProfileDto>> GetProfile(CancellationToken ct = default)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        var profile = await _db.UserProfiles
            .AsNoTracking()
            .OrderBy(p => p.Id)
            .FirstOrDefaultAsync(ct);

        return Ok(ToProfileDto(profile));
    }

    [HttpPost("profile")]
    public async Task<ActionResult<MobileProfileDto>> SaveProfile([FromBody] SaveMobileProfileRequest request, CancellationToken ct = default)
    {
        if (!IsAuthorizedRequest())
            return Unauthorized();

        if (request is null)
            return BadRequest(new { error = "Profile payload is required." });

        var profile = await _db.UserProfiles
            .OrderBy(p => p.Id)
            .FirstOrDefaultAsync(ct);

        if (profile is null)
        {
            profile = new UserProfile();
            _db.UserProfiles.Add(profile);
        }

        profile.FullName = TrimNull(request.FullName, 150);
        profile.PreferredName = TrimNull(request.PreferredName, 80);
        profile.Location = TrimNull(request.Location, 150);
        profile.Occupation = TrimNull(request.Occupation, 150);
        profile.Education = TrimNull(request.Education, 250);
        profile.Skills = TrimNull(request.Skills, 1000);
        profile.Interests = TrimNull(request.Interests, 1000);
        profile.Goals = TrimNull(request.Goals, 2000);
        profile.Preferences = TrimNull(request.Preferences, 2000);
        profile.TimeZoneId = TrimNull(request.TimeZoneId, 100);
        profile.CurrencyCode = (TrimNull(request.CurrencyCode, 10) ?? "USD").ToUpperInvariant();
        profile.AllowFinanceContextInAi = request.AllowFinanceContextInAi;
        profile.AllowHealthContextInAi = request.AllowHealthContextInAi;

        if (string.IsNullOrWhiteSpace(request.BirthDate))
        {
            profile.BirthDate = null;
        }
        else if (DateOnly.TryParse(request.BirthDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedBirthDate))
        {
            profile.BirthDate = parsedBirthDate;
        }
        else
        {
            return BadRequest(new { error = "BirthDate must use YYYY-MM-DD format." });
        }

        profile.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        return Ok(ToProfileDto(profile));
    }

    private MobileProfileDto ToProfileDto(UserProfile? profile)
    {
        return new MobileProfileDto
        {
            FullName = profile?.FullName,
            PreferredName = profile?.PreferredName,
            BirthDate = profile?.BirthDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            Location = profile?.Location,
            Occupation = profile?.Occupation,
            Education = profile?.Education,
            Skills = profile?.Skills,
            Interests = profile?.Interests,
            Goals = profile?.Goals,
            Preferences = profile?.Preferences,
            TimeZoneId = profile?.TimeZoneId,
            CurrencyCode = string.IsNullOrWhiteSpace(profile?.CurrencyCode) ? "USD" : profile.CurrencyCode,
            AllowFinanceContextInAi = profile?.AllowFinanceContextInAi ?? true,
            AllowHealthContextInAi = profile?.AllowHealthContextInAi ?? true,
            IsGroqConfigured = _groq.IsConfigured,
            ConfiguredModel = _groq.ConfiguredModel,
            UpdatedAtUtc = profile?.UpdatedAt
        };
    }

    private bool IsAuthorizedRequest()
    {
        var expected = _config["MobileApi:ApiKey"];
        if (string.IsNullOrWhiteSpace(expected))
            return true;

        if (!Request.Headers.TryGetValue("X-Friday-Mobile-Key", out var suppliedValues))
            return false;

        var supplied = suppliedValues.ToString();
        if (string.IsNullOrWhiteSpace(supplied))
            return false;

        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected.Trim()));
        var suppliedHash = SHA256.HashData(Encoding.UTF8.GetBytes(supplied.Trim()));
        return CryptographicOperations.FixedTimeEquals(expectedHash, suppliedHash);
    }

    private static MobileTaskDto ToTaskDto(TaskItem t, DateTime todayStartUtc, DateTime tomorrowStartUtc)
    {
        bool isCompleted = t.Status == TaskItemStatus.Completed;
        bool isCancelled = t.Status == TaskItemStatus.Cancelled;
        bool isOverdue = !isCompleted && !isCancelled && t.DueDate.HasValue && t.DueDate.Value < todayStartUtc;
        bool isDueToday = !isCompleted && !isCancelled && t.DueDate.HasValue && t.DueDate.Value >= todayStartUtc && t.DueDate.Value < tomorrowStartUtc;

        return new MobileTaskDto
        {
            Id = t.Id,
            Title = t.Title,
            Description = t.Description,
            Status = t.Status.ToString(),
            Priority = t.Priority.ToString(),
            IsCompleted = isCompleted,
            IsOverdue = isOverdue,
            IsDueToday = isDueToday,
            DueDateUtc = t.DueDate,
            CompletedAtUtc = t.CompletedAt,
            Category = t.Category,
            Notes = t.Notes,
            ProjectName = t.Project?.Name
        };
    }

    private static T? DeserializeSafe<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            return JsonSerializer.Deserialize<T>(json);
        }
        catch
        {
            return default;
        }
    }

    private static string? TrimNull(string? s, int max)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var trimmed = s.Trim();
        return trimmed.Length <= max ? trimmed : trimmed[..max];
    }
}

public sealed class MobileHealthResponse
{
    public string Status { get; set; } = "healthy";
    public bool GroqConfigured { get; set; }
    public string GroqModel { get; set; } = string.Empty;
    public int McpToolCount { get; set; }
    public bool RequiresMobileKey { get; set; }
    public DateTime ServerUtc { get; set; }
}

public sealed class MobileChatSessionSummaryDto
{
    public Guid Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
    public int MessageCount { get; set; }
    public string LastPreview { get; set; } = string.Empty;
}

public sealed class MobileChatSessionDetailDto
{
    public Guid SessionId { get; set; }
    public string Title { get; set; } = string.Empty;
    public DateTime UpdatedAtUtc { get; set; }
    public List<MobileChatMessageDto> Messages { get; set; } = new();
    public PendingConfirmationDto? PendingConfirmation { get; set; }
}

public sealed class MobileChatMessageDto
{
    public long Id { get; set; }
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
    public List<string> ActivitySummary { get; set; } = new();
    public TableResult? Table { get; set; }
    public ReportArtifactInfo? Report { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class MobileTasksResponse
{
    public int PendingCount { get; set; }
    public int OverdueCount { get; set; }
    public int TodayCount { get; set; }
    public int CompletedCount { get; set; }
    public int HighPriorityCount { get; set; }
    public List<MobileTaskDto> Tasks { get; set; } = new();
}

public sealed class MobileTaskDto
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
}

public sealed class MobileCreateTaskRequest
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string? Priority { get; set; }
    public DateTime? DueDateUtc { get; set; }
    public string? Category { get; set; }
    public string? Notes { get; set; }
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

public sealed class SaveMobileProfileRequest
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

