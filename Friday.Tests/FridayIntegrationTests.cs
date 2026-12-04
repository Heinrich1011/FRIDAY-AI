using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Friday.Core.Configuration;
using Friday.Core.Enums;
using Friday.Core.Interfaces;
using Friday.Core.Models;
using Friday.Infrastructure.Data;
using Friday.Infrastructure.Services;
using Friday.Mcp.Client;
using FRIDAY.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Razor;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Friday.Tests;

public class FridayIntegrationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _approvedDocsDir;
    private readonly string _outsideSecretFile;
    private readonly ServiceProvider _provider;
    private readonly ScriptedGroqClient _fakeGroq;
    private readonly FakeWebSearchService _fakeWebSearch;

    public FridayIntegrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"friday_tests_{Guid.NewGuid():N}");
        _approvedDocsDir = Path.Combine(_tempRoot, "ApprovedDocs");
        Directory.CreateDirectory(_approvedDocsDir);

        File.WriteAllText(Path.Combine(_approvedDocsDir, "mcp-notes.md"), "# MCP Project Overview\nFriday uses Model Context Protocol cleanly.");
        _outsideSecretFile = Path.Combine(_tempRoot, "outside-secret.txt");
        File.WriteAllText(_outsideSecretFile, "TOP_SECRET_OUTSIDE_SANDBOX");

        var dbPath = Path.Combine(_tempRoot, "friday_test.db");

        _fakeGroq = new ScriptedGroqClient();
        _fakeWebSearch = new FakeWebSearchService();

        var services = new ServiceCollection();
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Warning));
        services.AddDbContext<FridayDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
        services.Configure<GroqOptions>(o =>
        {
            o.ApiKey = "test-only-in-memory";
            o.Model = "llama-3.3-70b-versatile";
        });
        services.Configure<FileMcpOptions>(o =>
        {
            o.AllowedDirectories = new List<string> { _approvedDocsDir };
        });
        services.Configure<List<ExternalMcpServerOptions>>(_ => { });

        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(_tempRoot));
        services.AddScoped<IGroqLlmClient>(_ => _fakeGroq);
        services.AddScoped<IWebSearchService>(_ => _fakeWebSearch);
        services.AddScoped<IAuditLogger, AuditLoggerService>();
        services.AddScoped<IReportGeneratorService>(sp =>
            new ReportGeneratorService(sp.GetRequiredService<FridayDbContext>(), _tempRoot));
        services.AddScoped<IDashboardService, DashboardService>();
        services.AddScoped<PrivacyAndDataManagementService>();
        services.AddFridayMcpModules();
        services.AddSingleton<McpToolRelevanceSelector>();
        services.AddSingleton<RequestIntentRouter>();
        services.AddScoped<IFridayOrchestrator, FridayOrchestrator>();

        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();
        db.Database.Migrate();
    }

    [Fact]
    public async Task SqliteMigrations_CreateSchemaCleanly_WithZeroFictionalData()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        Assert.Equal(0, await db.UserProfiles.CountAsync());
        Assert.Equal(0, await db.Tasks.CountAsync());
        Assert.Equal(0, await db.Projects.CountAsync());
        Assert.Equal(0, await db.ScheduleEvents.CountAsync());
        Assert.Equal(0, await db.Notes.CountAsync());
        Assert.Equal(0, await db.Expenses.CountAsync());
        Assert.Equal(0, await db.HealthRecords.CountAsync());
    }

    [Fact]
    public async Task McpRegistry_DiscoversAllModules_AndClassifiesSafetyCorrectly()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var tools = await mcp.ListToolsAsync();

        Assert.True(tools.Count >= 40, $"Expected >= 40 MCP tools across 9 modules, found {tools.Count}");

        var deleteTask = Assert.Single(tools, t => t.Name == "delete_task");
        Assert.Equal(McpToolSafety.Destructive, deleteTask.Safety);

        var createTask = Assert.Single(tools, t => t.Name == "create_task");
        Assert.Equal(McpToolSafety.Write, createTask.Safety);

        var getToday = Assert.Single(tools, t => t.Name == "get_today_tasks");
        Assert.Equal(McpToolSafety.Read, getToday.Safety);
    }

    [Fact]
    public async Task DestructiveTool_EnforcesServerSideConfirmation_BeforeDeletingRecord()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        // Create a real task via MCP
        using var createArgs = JsonDocument.Parse("""{"title":"Old Test Task","priority":"Low"}""");
        var created = await mcp.CallToolAsync("create_task", createArgs.RootElement, new McpToolCallContext());
        Assert.True(created.Success);
        Assert.Equal(1, await db.Tasks.CountAsync());

        // Script Groq to call delete_task when user says "Delete my Old Test Task"
        _fakeGroq.EnqueueToolCall("delete_task", """{"title_match":"Old Test Task"}""");

        var firstTurn = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "Delete my Old Test Task"
        });

        // Must NOT have deleted yet! Must return PendingConfirmation!
        Assert.NotNull(firstTurn.PendingConfirmation);
        Assert.Contains("Are you sure you want me to delete", firstTurn.Message);
        Assert.Equal(1, await db.Tasks.CountAsync());

        // Now user confirms with "Yes"
        var confirmTurn = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = firstTurn.SessionId,
            Message = "Yes"
        });

        Assert.False(confirmTurn.IsError);
        Assert.Contains("deleted", confirmTurn.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await db.Tasks.CountAsync());
    }

    [Fact]
    public async Task FileMcp_AllowsApprovedFiles_AndBlocksPathTraversal()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();

        // 1. Read approved file
        using var okArgs = JsonDocument.Parse("""{"file_path":"mcp-notes.md"}""");
        var okRes = await mcp.CallToolAsync("read_document", okArgs.RootElement, new McpToolCallContext());
        Assert.True(okRes.Success);

        // 2. Attempt relative path traversal ../outside-secret.txt
        using var traversalArgs = JsonDocument.Parse("""{"file_path":"../outside-secret.txt"}""");
        var blockedTraversal = await mcp.CallToolAsync("read_document", traversalArgs.RootElement, new McpToolCallContext());
        Assert.False(blockedTraversal.Success);
        Assert.Contains("Access denied", blockedTraversal.ErrorMessage);

        // 3. Attempt absolute path outside approved roots
        var escapedAbs = JsonSerializer.Serialize(new { file_path = _outsideSecretFile });
        using var absDoc = JsonDocument.Parse(escapedAbs);
        var blockedAbs = await mcp.CallToolAsync("read_document", absDoc.RootElement, new McpToolCallContext());
        Assert.False(blockedAbs.Success);
        Assert.Contains("Access denied", blockedAbs.ErrorMessage);
    }

    [Fact]
    public async Task CrossModuleFlow_ExpensesAndReports_ProduceVerifiedChartTableAndPdfDocx()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var reports = scope.ServiceProvider.GetRequiredService<IReportGeneratorService>();

        using var exp1 = JsonDocument.Parse("""{"amount":25.50,"category":"Transportation","description":"Train fare","date":"today"}""");
        using var exp2 = JsonDocument.Parse("""{"amount":60.00,"category":"Food","description":"Groceries","date":"today"}""");
        Assert.True((await mcp.CallToolAsync("add_expense", exp1.RootElement, new McpToolCallContext())).Success);
        Assert.True((await mcp.CallToolAsync("add_expense", exp2.RootElement, new McpToolCallContext())).Success);

        using var byCatArgs = JsonDocument.Parse("""{"timeframe":"this_month","chart_type":"doughnut"}""");
        var catRes = await mcp.CallToolAsync("get_expenses_by_category", byCatArgs.RootElement, new McpToolCallContext());

        Assert.True(catRes.Success);
        Assert.NotNull(catRes.SuggestedTable);
        Assert.Equal(2, catRes.SuggestedTable!.Rows.Count);
        Assert.NotNull(catRes.SuggestedChart);
        Assert.Equal("doughnut", catRes.SuggestedChart!.ChartType);

        // Generate real PDF + DOCX reports
        using var repArgs = JsonDocument.Parse("""{"report_type":"expenses","timeframe":"this_month"}""");
        var repRes = await mcp.CallToolAsync("generate_report", repArgs.RootElement, new McpToolCallContext());
        Assert.True(repRes.Success);
        Assert.NotNull(repRes.GeneratedReport);

        var pdfFile = await reports.GetReportFileAsync(repRes.GeneratedReport!.ReportId, "pdf");
        var docxFile = await reports.GetReportFileAsync(repRes.GeneratedReport!.ReportId, "docx");

        Assert.NotNull(pdfFile);
        Assert.True(pdfFile!.Bytes.Length > 200);
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdfFile.Bytes, 0, 4));

        Assert.NotNull(docxFile);
        Assert.True(docxFile!.Bytes.Length > 200);
        Assert.Equal("PK", Encoding.ASCII.GetString(docxFile.Bytes, 0, 2));
    }

    [Fact]
    public async Task ChatHistoryManagement_ClearSessionAndClearAll_DeletesOnlyChatRecords()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();

        var s1 = new Friday.Core.Entities.ChatSession { Title = "Chat 1" };
        var s2 = new Friday.Core.Entities.ChatSession { Title = "Chat 2" };
        db.ChatSessions.AddRange(s1, s2);
        db.ChatMessages.AddRange(
            new Friday.Core.Entities.ChatMessageRecord { ChatSessionId = s1.Id, Role = "user", Content = "Hello 1" },
            new Friday.Core.Entities.ChatMessageRecord { ChatSessionId = s2.Id, Role = "user", Content = "Hello 2" });
        db.Tasks.Add(new Friday.Core.Entities.TaskItem { Title = "Keep this task" });
        await db.SaveChangesAsync();

        Assert.True(await orchestrator.ClearSessionAsync(s1.Id));
        Assert.Equal(1, await db.ChatSessions.CountAsync());
        Assert.Equal(1, await db.ChatMessages.CountAsync());

        int clearedRest = await orchestrator.ClearAllSessionsAsync();
        Assert.Equal(1, clearedRest);
        Assert.Equal(0, await db.ChatSessions.CountAsync());
        Assert.Equal(0, await db.ChatMessages.CountAsync());
        Assert.Equal(1, await db.Tasks.CountAsync());
    }

    [Fact]
    public async Task GroqFailure_ReturnsSafeFriendlyErrorMessage()
    {
        using var scope = _provider.CreateScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();

        _fakeGroq.EnqueueFailure();
        var res = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "What do I need to do today?"
        });

        Assert.True(res.IsError);
        Assert.Equal("Friday is temporarily unable to process that request.", res.Message);
    }

    [Fact]
    public async Task McpToolRelevanceSelector_FiltersSchemasPerIntent_AndFollowUpContext()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var selector = scope.ServiceProvider.GetRequiredService<McpToolRelevanceSelector>();
        var allTools = await mcp.ListToolsAsync();

        Assert.True(allTools.Count >= 52, $"Expected >= 52 MCP tools after intelligence upgrade, found {allTools.Count}");

        var financeTools = selector.SelectRelevantTools("How much did I spend this month?", null, allTools);
        Assert.True(financeTools.Count < 20, $"Expected compact finance tool subset, got {financeTools.Count}");
        Assert.Contains(financeTools, t => t.Name == "get_monthly_expenses");
        Assert.Contains(financeTools, t => t.Name == "get_spending_statistics");

        var focusTools = selector.SelectRelevantTools("What should I focus on today?", null, allTools);
        Assert.True(focusTools.Count < 30, $"Expected pruned focus tool subset, got {focusTools.Count}");
        Assert.Contains(focusTools, t => t.Name == "get_daily_focus_context");
        Assert.Contains(focusTools, t => t.Name == "get_today_tasks");
        Assert.Contains(focusTools, t => t.Name == "get_today_events");
        Assert.Contains(focusTools, t => t.Name == "get_projects");
        Assert.DoesNotContain(focusTools, t => t.Safety == McpToolSafety.Destructive);

        var weeklyTools = selector.SelectRelevantTools("Summarize my week.", null, allTools);
        Assert.Contains(weeklyTools, t => t.Name == "get_weekly_summary");

        var followUpContext = new ConversationTurnContext
        {
            RecentModules = new List<string> { "tasks" },
            LastTask = new RecentEntityRef { Type = "Task", Id = 7, Title = "Prepare Demo" }
        };
        var followUpTools = selector.SelectRelevantTools("Rename that one to Demo v2", followUpContext, allTools);
        Assert.Contains(followUpTools, t => t.Name == "update_task");
    }

    [Fact]
    public async Task AmbiguousTargets_PreventSilentUpdateOrDeleteConfirmation()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        using var t1 = JsonDocument.Parse("""{"title":"Weekly Report Draft","priority":"High"}""");
        using var t2 = JsonDocument.Parse("""{"title":"Weekly Report Final","priority":"Critical"}""");
        Assert.True((await mcp.CallToolAsync("create_task", t1.RootElement, new McpToolCallContext())).Success);
        Assert.True((await mcp.CallToolAsync("create_task", t2.RootElement, new McpToolCallContext())).Success);

        using var updateArgs = JsonDocument.Parse("""{"title_match":"Weekly Report","new_title":"Changed"}""");
        var updateRes = await mcp.CallToolAsync("update_task", updateArgs.RootElement, new McpToolCallContext());
        Assert.False(updateRes.Success);
        Assert.True(updateRes.IsAmbiguous);

        var session = new Friday.Core.Entities.ChatSession { Title = "Ambiguity Test" };
        db.ChatSessions.Add(session);
        await db.SaveChangesAsync();

        using var delArgs = JsonDocument.Parse("""{"title_match":"Weekly Report"}""");
        var delRes = await mcp.CallToolAsync("delete_task", delArgs.RootElement, new McpToolCallContext { SessionId = session.Id });
        Assert.True(delRes.IsAmbiguous);
        Assert.False(delRes.RequiresConfirmation);
        Assert.Equal(0, await db.PendingConfirmations.CountAsync());

        // Specific ID must queue explicit confirmation
        var specificId = await db.Tasks.Where(x => x.Title == "Weekly Report Draft").Select(x => x.Id).FirstAsync();
        using var delByIdArgs = JsonDocument.Parse($$"""{"id":{{specificId}}}""");
        var delByIdRes = await mcp.CallToolAsync("delete_task", delByIdArgs.RootElement, new McpToolCallContext { SessionId = session.Id });
        Assert.True(delByIdRes.RequiresConfirmation);
        Assert.Equal(1, await db.PendingConfirmations.CountAsync());
    }

    [Fact]
    public async Task UpgradedIntelligenceTools_ReturnScoredFocusWeeklySummaryTaskStatsAndMonthlyFinance()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();

        using var pArgs = JsonDocument.Parse("""{"name":"FRIDAY Core","priority":"High"}""");
        Assert.True((await mcp.CallToolAsync("create_project", pArgs.RootElement, new McpToolCallContext())).Success);

        using var tDone = JsonDocument.Parse("""{"title":"Audit DB","priority":"Medium","category":"Engineering","project_name":"FRIDAY Core"}""");
        Assert.True((await mcp.CallToolAsync("create_task", tDone.RootElement, new McpToolCallContext())).Success);
        using var completeArgs = JsonDocument.Parse("""{"title_match":"Audit DB"}""");
        Assert.True((await mcp.CallToolAsync("complete_task", completeArgs.RootElement, new McpToolCallContext())).Success);

        var yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyy-MM-dd");
        using var tOverdue = JsonDocument.Parse($$"""{"title":"Ship Upgrade","priority":"Critical","category":"Engineering","due_date":"{{yesterday}}","project_name":"FRIDAY Core"}""");
        Assert.True((await mcp.CallToolAsync("create_task", tOverdue.RootElement, new McpToolCallContext())).Success);

        using var exp1 = JsonDocument.Parse("""{"amount":500,"category":"Food","description":"Lunch","date":"today"}""");
        Assert.True((await mcp.CallToolAsync("add_expense", exp1.RootElement, new McpToolCallContext())).Success);

        var focusRes = await mcp.CallToolAsync("get_daily_focus_context", JsonDocument.Parse("{}").RootElement, new McpToolCallContext());
        Assert.True(focusRes.Success);
        var focusJson = JsonSerializer.Serialize(focusRes.Data);
        Assert.Contains("priority_score", focusJson);
        Assert.Contains("Ship Upgrade", focusJson);

        var weekRes = await mcp.CallToolAsync("get_weekly_summary", JsonDocument.Parse("""{"timeframe":"this_week"}""").RootElement, new McpToolCallContext());
        Assert.True(weekRes.Success);
        Assert.NotNull(weekRes.SuggestedTable);
        var weekJson = JsonSerializer.Serialize(weekRes.Data);
        Assert.Contains("\"completed_count\":1", weekJson);
        Assert.Contains("FRIDAY Core", weekJson);

        var statsRes = await mcp.CallToolAsync("get_task_statistics", JsonDocument.Parse("""{"timeframe":"all","include_chart":true}""").RootElement, new McpToolCallContext());
        Assert.True(statsRes.Success);
        Assert.NotNull(statsRes.SuggestedChart);
        Assert.Equal("bar", statsRes.SuggestedChart!.ChartType);

        var searchRes = await mcp.CallToolAsync("universal_search", JsonDocument.Parse("""{"query":"FRIDAY Core"}""").RootElement, new McpToolCallContext());
        Assert.True(searchRes.Success);
        Assert.Contains("ranked_results", JsonSerializer.Serialize(searchRes.Data));

        var financeCompareRes = await mcp.CallToolAsync("get_monthly_expenses", JsonDocument.Parse("""{"month_scope":"compare_months"}""").RootElement, new McpToolCallContext());
        Assert.True(financeCompareRes.Success);
        Assert.Contains("highest_spending_month", JsonSerializer.Serialize(financeCompareRes.Data));
    }

    [Fact]
    public async Task OrchestratorTurnContext_PersistsEntityMemoryAcrossTurns()
    {
        using var scope = _provider.CreateScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        _fakeGroq.EnqueueToolCall("create_task", """{"title":"Context Memory Task","priority":"High"}""");
        var resp = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "Add a task called Context Memory Task"
        });

        Assert.False(resp.IsError);
        var session = await db.ChatSessions.AsNoTracking().FirstAsync(s => s.Id == resp.SessionId);
        Assert.False(string.IsNullOrWhiteSpace(session.LastContextJson));

        var turnCtx = JsonSerializer.Deserialize<ConversationTurnContext>(session.LastContextJson!);
        Assert.NotNull(turnCtx);
        Assert.NotNull(turnCtx!.LastTask);
        Assert.Equal("Context Memory Task", turnCtx.LastTask!.Title);
        Assert.Contains("tasks", turnCtx.RecentModules);
    }

    [Fact]
    public void SpeechResponseCleaner_StripsMarkdownTablesJsonAndInternalDiagnostics()
    {
        var raw = """
            ### **Today's Tasks** (ID #7, Status: Pending)
            Checked via `get_today_tasks` with CorrelationId abc123 and gsk_secretTokenValue999.
            {"debug":"internal"}

            | Task | Status |
            |------|--------|
            | Weekly Report | Pending |
            | Study MCP | Completed |

            Download [PDF Report](https://localhost:7235/api/reports/rep1?format=pdf).
            """;

        var table = new TableResult
        {
            Title = "Today's Tasks",
            Columns = new List<string> { "Task", "Status" },
            Rows = new List<List<string>>
            {
                new() { "Weekly Report", "Pending" },
                new() { "Study MCP", "Completed" }
            }
        };

        var spoken = SpeechResponseCleaner.CleanForSpeech(raw, table: table);

        Assert.DoesNotContain("|", spoken);
        Assert.DoesNotContain("**", spoken);
        Assert.DoesNotContain("###", spoken);
        Assert.DoesNotContain("get_today_tasks", spoken);
        Assert.DoesNotContain("CorrelationId", spoken);
        Assert.DoesNotContain("gsk_secretTokenValue999", spoken);
        Assert.DoesNotContain("ID #7", spoken);
        Assert.DoesNotContain("{\"debug\"", spoken);
        Assert.Contains("Weekly Report", spoken);
        Assert.Contains("Pending", spoken);
        Assert.Contains("Study MCP", spoken);
    }

    [Fact]
    public async Task VoiceMode_ReusesSameOrchestratorPipelineSessionAndConfirmationSafety()
    {
        using var scope = _provider.CreateScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        // 1. Start session in Text Mode creating a task
        _fakeGroq.EnqueueToolCall("create_task", """{"title":"Study MCP","priority":"High"}""");
        var turn1 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "Add Study MCP as a task tomorrow.",
            InputMode = "text"
        });
        Assert.False(turn1.IsError);
        Assert.Equal("text", turn1.InputMode);
        Assert.Equal(1, await db.Tasks.CountAsync());

        // 2. Continue same conversation in Voice Mode
        _fakeGroq.EnqueueToolCall("complete_task", """{"title_match":"Study MCP"}""");
        var turn2 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "Mark Study MCP as completed.",
            InputMode = "voice"
        });
        Assert.False(turn2.IsError);
        Assert.Equal(turn1.SessionId, turn2.SessionId);
        Assert.Equal("voice", turn2.InputMode);
        Assert.False(string.IsNullOrWhiteSpace(turn2.SpokenSummary));

        // 3. Delete in Voice Mode MUST enforce confirmation gatekeeper
        _fakeGroq.EnqueueToolCall("delete_task", """{"title_match":"Study MCP"}""");
        var turn3 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "Delete Study MCP.",
            InputMode = "voice"
        });
        Assert.NotNull(turn3.PendingConfirmation);
        Assert.Contains("Say Yes to confirm", turn3.SpokenSummary);
        Assert.Equal(1, await db.Tasks.CountAsync());

        // 4. Confirm verbally ("Yes confirm") in same session
        var turn4 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "Yes confirm",
            InputMode = "voice"
        });
        Assert.False(turn4.IsError);
        Assert.Equal("voice", turn4.InputMode);
        Assert.Equal(0, await db.Tasks.CountAsync());
    }

    [Fact]
    public void GroqLlmClient_ReadsGroqEnvConfiguration_AndKeepsDefaultModel()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Groq:ApiKey"] = "gsk_envConfiguredSyntheticTestValue",
                ["Groq:Model"] = "openai/gpt-oss-120b"
            })
            .Build();

        var groqOptions = Options.Create(new GroqOptions());
        var env = new TestHostEnvironment(_tempRoot) { EnvironmentName = Environments.Production };
        using var http = new HttpClient();
        using var loggerFactory = LoggerFactory.Create(_ => { });

        var client = new GroqLlmClient(http, groqOptions, config, env, loggerFactory.CreateLogger<GroqLlmClient>());

        Assert.True(client.IsConfigured);
        Assert.Equal("openai/gpt-oss-120b", client.ConfiguredModel);
    }

    [Fact]
    public void MapConfiguration_UsesOpenStreetMapDefaults_AndLocationControllerBindsCleanly()
    {
        var mapOpts = new MapOptions();
        Assert.Equal("https://tile.openstreetmap.org/{z}/{x}/{y}.png", mapOpts.TileUrl);
        Assert.Equal("© OpenStreetMap contributors", mapOpts.Attribution);
        Assert.Equal(16, mapOpts.DefaultZoom);
        Assert.Equal(19, mapOpts.MaxZoom);

        var controller = new FRIDAY.Controllers.LocationController(Options.Create(mapOpts));
        var result = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(controller.Index("locate"));
        var vm = Assert.IsType<FRIDAY.Models.LocationViewModel>(result.Model);

        Assert.Equal("https://tile.openstreetmap.org/{z}/{x}/{y}.png", vm.TileUrl);
        Assert.Equal("© OpenStreetMap contributors", vm.Attribution);
        Assert.Equal("locate", vm.InitialAction);
    }

    [Fact]
    public async Task HomeController_SkipsWelcomeOverlay_OnNewChat_AndShowsOnRootEntry()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();
        var groq = scope.ServiceProvider.GetRequiredService<IGroqLlmClient>();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var controller = new FRIDAY.Controllers.HomeController(db, groq, mcp);

        var rootResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(null, false, CancellationToken.None));
        var rootVm = Assert.IsType<FRIDAY.Models.ChatWorkspaceViewModel>(rootResult.Model);
        Assert.False(rootVm.SkipWelcomeOverlay);

        var newChatResult = Assert.IsType<Microsoft.AspNetCore.Mvc.ViewResult>(await controller.Index(null, true, CancellationToken.None));
        var newChatVm = Assert.IsType<FRIDAY.Models.ChatWorkspaceViewModel>(newChatResult.Model);
        Assert.True(newChatVm.SkipWelcomeOverlay);
        Assert.Null(newChatVm.ActiveSessionId);
    }

    [Fact]
    public void RequestIntentRouter_RoutesGeneralCurrentHybridAndPersonalCleanly()
    {
        var router = new RequestIntentRouter();

        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("Hello FRIDAY.", null));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("What is quantum computing?", null));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("Explain how neural networks work.", null));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("What is the difference between REST and GraphQL?", null));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("What is MCP?", null));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("Who was Albert Einstein?", null));

        // Conversational general follow-up stays GeneralKnowledge even if earlier session touched a workspace module
        var generalFollowCtx = new ConversationTurnContext
        {
            LastRouteKind = nameof(FridayRouteKind.GeneralKnowledge),
            RecentModules = new List<string> { "tasks" }
        };
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("How is it different from PHP?", generalFollowCtx));
        Assert.Equal(FridayRouteKind.GeneralKnowledge, router.Classify("Explain that in simpler terms.", generalFollowCtx));

        // Time-sensitive web questions
        Assert.Equal(FridayRouteKind.CurrentWebInfo, router.Classify("What's the latest version of .NET?", null));
        Assert.Equal(FridayRouteKind.CurrentWebInfo, router.Classify("What is the current weather in Manila?", null));
        Assert.Equal(FridayRouteKind.CurrentWebInfo, router.Classify("What's the latest news?", null));
        Assert.Equal(FridayRouteKind.CurrentWebInfo, router.Classify("Who is the current president of Japan?", null));

        // Personal MCP requests must NOT fall into web search
        Assert.Equal(FridayRouteKind.PersonalMcp, router.Classify("What's my task today?", null));
        Assert.Equal(FridayRouteKind.PersonalMcp, router.Classify("Add Study MCP to my tasks.", null));
        Assert.Equal(FridayRouteKind.PersonalMcp, router.Classify("Find the note where I wrote about MCP.", null));
        Assert.Equal(FridayRouteKind.PersonalMcp, router.Classify("What are my expenses this month?", null));

        // Hybrid general + personal project context
        Assert.Equal(FridayRouteKind.HybridProjectAndGeneral, router.Classify("Explain MCP to me using my FRIDAY project as an example.", null));
        Assert.Equal(FridayRouteKind.HybridProjectAndGeneral, router.Classify("Which one would you recommend for my project?", generalFollowCtx));
    }

    [Fact]
    public async Task Orchestrator_GeneralKnowledgeAndWebSearch_BypassMcpSchemasAndPreserveContext()
    {
        using var scope = _provider.CreateScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();

        // 1. General knowledge question -> MUST send 0 MCP tool schemas to Groq
        _fakeGroq.EnqueueText("ASP.NET Core is a cross-platform .NET web framework for building modern APIs and MVC apps.");
        var turn1 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "What is ASP.NET Core?"
        });
        Assert.False(turn1.IsError);
        Assert.Equal(0, _fakeGroq.LastToolSchemaCount);

        // 2. Follow-up turn -> preserves prior history & stays on GeneralKnowledge with 0 MCP schemas
        _fakeGroq.EnqueueText("Compared to PHP, ASP.NET Core uses statically typed C# and compiled IL performance.");
        var turn2 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "How is it different from PHP?"
        });
        Assert.False(turn2.IsError);
        Assert.Equal(0, _fakeGroq.LastToolSchemaCount);
        Assert.Contains(_fakeGroq.LastMessages, m => m.Role == "user" && (m.Content ?? "").Contains("What is ASP.NET Core?"));

        // 3. Time-sensitive current web query -> invokes IWebSearchService & includes attribution activity
        _fakeWebSearch.NextResult = new WebSearchResult
        {
            Success = true,
            Query = "What's the latest version of .NET?",
            ProviderName = "DuckDuckGo Web Search",
            Hits = new List<WebSearchHit>
            {
                new()
                {
                    Title = "Download .NET 10",
                    Url = "https://dotnet.microsoft.com/en-us/download",
                    Source = "dotnet.microsoft.com",
                    Snippet = ".NET 10 is the latest LTS release."
                }
            }
        };
        _fakeGroq.EnqueueText("The latest LTS version is .NET 10 according to [Microsoft .NET](https://dotnet.microsoft.com/en-us/download).");
        var turn3 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "What's the latest version of .NET?",
            InputMode = "voice"
        });
        Assert.False(turn3.IsError);
        Assert.Equal(1, _fakeWebSearch.CallCount);
        Assert.Contains(turn3.ActivitySummary, a => a.Contains("Checked live web sources"));
        Assert.DoesNotContain("https://", turn3.SpokenSummary); // Voice output must not read raw URLs aloud

        // 4. Hybrid personal project + general question -> loads relevant project/notes/files MCP tools
        _fakeGroq.EnqueueText("In your FRIDAY project, MCP connects Groq reasoning to SQLite modules cleanly.");
        var turn4 = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            SessionId = turn1.SessionId,
            Message = "Explain MCP to me using my FRIDAY project as an example."
        });
        Assert.False(turn4.IsError);
        Assert.True(_fakeGroq.LastToolSchemaCount > 0);
    }

    [Fact]
    public void SpeechResponseCleaner_SummarizesLongTechnicalAnswerConversationallyForVoice()
    {
        var longMarkdown = """
            ## Understanding Neural Networks

            Neural networks are computing systems inspired by biological neurons that learn patterns directly from data. Each layer transforms input numbers through weighted connections and activation functions to make predictions. Training adjusts these weights automatically by minimizing prediction error.

            Here is a quick code snippet from [PyTorch Docs](https://pytorch.org/docs/stable/index.html):
            ```python
            import torch
            layer = torch.nn.Linear(4, 2)
            ```

            - Input layer receives features
            - Hidden layers extract representations
            - Output layer produces final classes
            """;

        var spoken = SpeechResponseCleaner.CleanForSpeech(longMarkdown);

        Assert.DoesNotContain("```", spoken);
        Assert.DoesNotContain("import torch", spoken);
        Assert.DoesNotContain("https://", spoken);
        Assert.DoesNotContain("##", spoken);
        Assert.Contains("Neural networks are computing systems", spoken);
        Assert.True(spoken.Length <= 500, $"Expected concise conversational voice summary, got {spoken.Length} chars.");
    }

    [Fact]
    public void ApkDownloadService_ReflectsRealFileAvailability_WithoutFakeVersionOrSize()
    {
        var webRoot = Path.Combine(_tempRoot, "wwwroot");
        Directory.CreateDirectory(Path.Combine(webRoot, "downloads"));
        var env = new TestWebHostEnvironment(_tempRoot, webRoot);
        var config = new ConfigurationBuilder().Build();
        var service = new ApkDownloadService(env, config);

        // When no APK file exists, no fake version or size is invented
        var missingMeta = service.GetMetadata();
        Assert.False(missingMeta.IsAvailable);
        Assert.Equal("/downloads/friday-ai.apk", missingMeta.PublicUrl);
        Assert.Null(missingMeta.FileSizeBytes);
        Assert.Null(missingMeta.FormattedFileSize);
        Assert.Null(missingMeta.Version);

        // When a real APK binary is placed under /downloads/friday-ai.apk, real size appears
        var tempApk = Path.Combine(webRoot, "downloads", "friday-ai.apk");
        File.WriteAllBytes(tempApk, new byte[2048]);
        var configWithVersion = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MobileApp:ApkVersion"] = "1.0.0" })
            .Build();
        var presentService = new ApkDownloadService(env, configWithVersion);
        var presentMeta = presentService.GetMetadata();

        Assert.True(presentMeta.IsAvailable);
        Assert.Equal(2048, presentMeta.FileSizeBytes);
        Assert.Equal("2 KB", presentMeta.FormattedFileSize);
        Assert.Equal("1.0.0", presentMeta.Version);
    }

    [Fact]
    public async Task StaticFilesPipeline_ServesApkWithAndroidMimeAndAttachmentDisposition()
    {
        var webRoot = Path.Combine(_tempRoot, "wwwroot_static");
        var downloadsDir = Path.Combine(webRoot, "downloads");
        Directory.CreateDirectory(downloadsDir);
        byte[] payload = Encoding.ASCII.GetBytes("PK\x03\x04FRIDAY_SYNTHETIC_APK_PAYLOAD");
        File.WriteAllBytes(Path.Combine(downloadsDir, "friday-ai.apk"), payload);

        var env = new TestWebHostEnvironment(_tempRoot, webRoot);
        var opts = Options.Create(ApkDownloadService.BuildStaticFileOptions());
        using var loggerFactory = LoggerFactory.Create(_ => { });
        var middleware = new StaticFileMiddleware(
            _ => Task.CompletedTask,
            env,
            opts,
            loggerFactory);

        var ctx = new DefaultHttpContext();
        ctx.Request.Method = "GET";
        ctx.Request.Path = "/downloads/friday-ai.apk";
        ctx.Response.Body = new MemoryStream();

        await middleware.Invoke(ctx);

        Assert.Equal(StatusCodes.Status200OK, ctx.Response.StatusCode);
        Assert.Equal("application/vnd.android.package-archive", ctx.Response.ContentType);
        Assert.Contains("attachment", ctx.Response.Headers.ContentDisposition.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("friday-ai.apk", ctx.Response.Headers.ContentDisposition.ToString(), StringComparison.Ordinal);

        ctx.Response.Body.Position = 0;
        var returnedBytes = ((MemoryStream)ctx.Response.Body).ToArray();
        Assert.Equal(payload, returnedBytes);
    }

    [Fact]
    public async Task HomeViews_RenderDownloadApkButtonResponsively_WithoutBrokenLinkWhenMissing()
    {
        var webRoot = Path.Combine(_tempRoot, "wwwroot_views");
        var downloadsDir = Path.Combine(webRoot, "downloads");
        Directory.CreateDirectory(downloadsDir);
        var env = new TestWebHostEnvironment(_tempRoot, webRoot);

        using var mvcServices = BuildMvcRenderServices(env, new ConfigurationBuilder().Build());
        using var scope = mvcServices.CreateScope();

        // Case 1: APK absent -> visible disabled button, NO broken href="/downloads/friday-ai.apk" anchor
        var missingHtml = await RenderPartialAsync(scope.ServiceProvider, "_DownloadApkBlock", "hero");
        Assert.Contains("Download Friday AI APK", missingHtml);
        Assert.Contains("Platform: Android", missingHtml);
        Assert.Contains("File type: APK", missingHtml);
        Assert.DoesNotContain("href=\"/downloads/friday-ai.apk\"", missingHtml);
        Assert.Contains("is-unavailable", missingHtml);

        // Case 2: APK present -> direct download anchor pointing to /downloads/friday-ai.apk with download attr + actual size
        File.WriteAllBytes(Path.Combine(downloadsDir, "friday-ai.apk"), new byte[4096]);
        var presentHtml = await RenderPartialAsync(scope.ServiceProvider, "_DownloadApkBlock", "hero");
        Assert.Contains("href=\"/downloads/friday-ai.apk\"", presentHtml);
        Assert.Contains("download=\"friday-ai.apk\"", presentHtml);
        Assert.Contains("Download Friday AI APK", presentHtml);
        Assert.Contains("Size: 4 KB", presentHtml);
        Assert.DoesNotContain("is-unavailable", presentHtml);
    }

    [Fact]
    public async Task MobileApiController_ChatAndSessions_ReuseOrchestratorAndPersistHistory()
    {
        using var scope = _provider.CreateScope();
        var controller = BuildMobileApiController(scope, new ConfigurationBuilder().Build());

        var healthRes = await controller.GetHealth(CancellationToken.None);
        var healthOk = Assert.IsType<OkObjectResult>(healthRes.Result);
        var health = Assert.IsType<FRIDAY.Controllers.MobileHealthResponse>(healthOk.Value);
        Assert.Equal("healthy", health.Status);
        Assert.True(health.GroqConfigured);
        Assert.True(health.McpToolCount > 10);
        Assert.False(health.RequiresMobileKey);

        _fakeGroq.EnqueueText("A neural network is a layered mathematical function that learns patterns from examples.");
        var sendRes = await controller.SendChat(new FridayChatRequest
        {
            Message = "What is a neural network?",
            InputMode = "voice"
        }, CancellationToken.None);
        var sendOk = Assert.IsType<OkObjectResult>(sendRes.Result);
        var chat = Assert.IsType<FridayChatResponse>(sendOk.Value);

        Assert.False(chat.IsError);
        Assert.NotEqual(Guid.Empty, chat.SessionId);
        Assert.Equal("voice", chat.InputMode);
        Assert.Contains("neural network", chat.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(string.IsNullOrWhiteSpace(chat.SpokenSummary));

        var sessionsRes = await controller.GetSessions(CancellationToken.None);
        var sessionsOk = Assert.IsType<OkObjectResult>(sessionsRes.Result);
        var sessions = Assert.IsType<List<FRIDAY.Controllers.MobileChatSessionSummaryDto>>(sessionsOk.Value);
        Assert.Contains(sessions, s => s.Id == chat.SessionId && s.MessageCount >= 2);

        var detailRes = await controller.GetSessionDetail(chat.SessionId, CancellationToken.None);
        var detailOk = Assert.IsType<OkObjectResult>(detailRes.Result);
        var detail = Assert.IsType<FRIDAY.Controllers.MobileChatSessionDetailDto>(detailOk.Value);
        Assert.Equal(2, detail.Messages.Count);

        var deleteRes = await controller.DeleteSession(chat.SessionId, CancellationToken.None);
        Assert.IsType<OkObjectResult>(deleteRes.Result);

        var afterDelete = await controller.GetSessionDetail(chat.SessionId, CancellationToken.None);
        Assert.IsType<NotFoundObjectResult>(afterDelete.Result);
    }

    [Fact]
    public async Task MobileApiController_TasksAndSummary_SupportCreateOverdueToggleAndDelete()
    {
        using var scope = _provider.CreateScope();
        var controller = BuildMobileApiController(scope, new ConfigurationBuilder().Build());

        var overdueCreate = await controller.CreateTask(new FRIDAY.Controllers.MobileCreateTaskRequest
        {
            Title = "Pay electricity bill",
            Priority = "High",
            Category = "Finance",
            DueDateUtc = DateTime.UtcNow.AddDays(-2)
        }, CancellationToken.None);
        var createdOverdue = Assert.IsType<FRIDAY.Controllers.MobileTaskDto>(
            Assert.IsType<CreatedAtActionResult>(overdueCreate.Result).Value);
        Assert.True(createdOverdue.IsOverdue);
        Assert.Equal("High", createdOverdue.Priority);

        await controller.CreateTask(new FRIDAY.Controllers.MobileCreateTaskRequest
        {
            Title = "Read clean architecture notes",
            Priority = "Low",
            DueDateUtc = DateTime.UtcNow.AddDays(2)
        }, CancellationToken.None);

        var overdueListRes = await controller.GetTasks("overdue", 0, CancellationToken.None);
        var overdueList = Assert.IsType<FRIDAY.Controllers.MobileTasksResponse>(
            Assert.IsType<OkObjectResult>(overdueListRes.Result).Value);
        Assert.Single(overdueList.Tasks);
        Assert.Equal(1, overdueList.OverdueCount);
        Assert.Equal(2, overdueList.PendingCount);

        var toggleRes = await controller.ToggleTask(createdOverdue.Id, 0, CancellationToken.None);
        var toggled = Assert.IsType<FRIDAY.Controllers.MobileTaskDto>(
            Assert.IsType<OkObjectResult>(toggleRes.Result).Value);
        Assert.True(toggled.IsCompleted);
        Assert.False(toggled.IsOverdue);

        var summaryRes = await controller.GetSummary(0, CancellationToken.None);
        var summary = Assert.IsType<DashboardViewModel>(
            Assert.IsType<OkObjectResult>(summaryRes.Result).Value);
        Assert.Equal(1, summary.CompletedTasksThisWeekCount);
        Assert.Equal(0, summary.OverdueTasksCount);

        var deleteRes = await controller.DeleteTask(createdOverdue.Id, CancellationToken.None);
        Assert.IsType<OkObjectResult>(deleteRes.Result);
    }

    [Fact]
    public async Task MobileApiController_EnforcesOptionalMobileApiKey_WhenConfigured()
    {
        using var scope = _provider.CreateScope();
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["MobileApi:ApiKey"] = "friday-mobile-secret-token"
            })
            .Build();

        var controller = BuildMobileApiController(scope, config);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var unauth = await controller.GetTasks("all", 0, CancellationToken.None);
        Assert.IsType<UnauthorizedResult>(unauth.Result);

        controller.ControllerContext.HttpContext.Request.Headers["X-Friday-Mobile-Key"] = "friday-mobile-secret-token";
        var authorized = await controller.GetTasks("all", 0, CancellationToken.None);
        Assert.IsType<OkObjectResult>(authorized.Result);
    }

    [Fact]
    public async Task MobileApiController_ProfileAndSessionTable_RoundTripCleanly()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FridayDbContext>();
        var controller = BuildMobileApiController(scope, new ConfigurationBuilder().Build());

        var saveRes = await controller.SaveProfile(new FRIDAY.Controllers.SaveMobileProfileRequest
        {
            FullName = "  Heinrich Corpuz  ",
            PreferredName = "Heinrich",
            BirthDate = "2001-05-14",
            Location = "Manila, PH",
            Occupation = "Software Engineer",
            Education = "BS Computer Science",
            Skills = "C#, .NET MAUI, ASP.NET Core",
            Interests = "AI assistants, robotics",
            Goals = "Ship FRIDAY Mobile v1.0.3",
            Preferences = "Concise bullet and table answers",
            CurrencyCode = "php",
            AllowFinanceContextInAi = true,
            AllowHealthContextInAi = false
        }, CancellationToken.None);

        var saved = Assert.IsType<FRIDAY.Controllers.MobileProfileDto>(
            Assert.IsType<OkObjectResult>(saveRes.Result).Value);
        Assert.Equal("Heinrich Corpuz", saved.FullName);
        Assert.Equal("2001-05-14", saved.BirthDate);
        Assert.Equal("PHP", saved.CurrencyCode);
        Assert.False(saved.AllowHealthContextInAi);

        var getRes = await controller.GetProfile(CancellationToken.None);
        var fetched = Assert.IsType<FRIDAY.Controllers.MobileProfileDto>(
            Assert.IsType<OkObjectResult>(getRes.Result).Value);
        Assert.Equal("Manila, PH", fetched.Location);
        Assert.Equal("C#, .NET MAUI, ASP.NET Core", fetched.Skills);

        _fakeGroq.EnqueueText("Here is the schedule table.");
        var chatRes = await controller.SendChat(new FridayChatRequest { Message = "Show table" }, CancellationToken.None);
        var chat = Assert.IsType<FridayChatResponse>(Assert.IsType<OkObjectResult>(chatRes.Result).Value);

        var assistantMsg = await db.ChatMessages
            .Where(m => m.ChatSessionId == chat.SessionId && m.Role == "assistant")
            .OrderByDescending(m => m.Id)
            .FirstAsync();
        assistantMsg.TableJson = JsonSerializer.Serialize(new TableResult
        {
            Title = "Weekly Tasks",
            Columns = new List<string> { "Day", "Focus" },
            Rows = new List<List<string>>
            {
                new() { "Monday", "Ship APK" },
                new() { "Tuesday", "Verify GPS" }
            },
            FooterSummary = "2 planned items"
        });
        await db.SaveChangesAsync();

        var detailRes = await controller.GetSessionDetail(chat.SessionId, CancellationToken.None);
        var detail = Assert.IsType<FRIDAY.Controllers.MobileChatSessionDetailDto>(
            Assert.IsType<OkObjectResult>(detailRes.Result).Value);
        var reloadedAssistant = Assert.Single(detail.Messages, m => m.Role == "assistant");
        Assert.NotNull(reloadedAssistant.Table);
        Assert.Equal("Weekly Tasks", reloadedAssistant.Table!.Title);
        Assert.Equal(2, reloadedAssistant.Table.Rows.Count);
    }

    [Fact]
    public async Task SpeechResponseCleaner_NormalizesBreathPausesAndOrchestratorIncludesWarmVoicePersona()
    {
        var withEmDash = "Take a breath — you're doing better than you think.";
        var cleaned = SpeechResponseCleaner.CleanForSpeech(withEmDash);
        Assert.DoesNotContain("—", cleaned);
        Assert.Contains("Take a breath, you're doing better than you think.", cleaned);
        Assert.Equal("All taken care of.", SpeechResponseCleaner.CleanForSpeech(string.Empty));

        using var scope = _provider.CreateScope();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        _fakeGroq.EnqueueText("Take your time tonight, I've already lined up what matters most for tomorrow.");

        var reply = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "I feel pretty tired with all these deadlines.",
            InputMode = "voice"
        }, CancellationToken.None);

        Assert.False(reply.IsError);
        Assert.True(_fakeGroq.LastMessages.Count >= 2);
        var sysPrompt = _fakeGroq.LastMessages[0].Content ?? string.Empty;
        Assert.Contains("emotionally perceptive", sysPrompt);
        Assert.Contains("woman", sysPrompt);
        Assert.Contains("ACTIVE VOICE CONVERSATION", sysPrompt);
    }

    [Fact]
    public void WebUi_IncludesAccessibleDarkAndLightThemeSwitcherAndLightTokens()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "FRIDAY.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        var fridayDir = Path.Combine(dir!.FullName, "FRIDAY");
        var layout = File.ReadAllText(Path.Combine(fridayDir, "Views", "Shared", "_Layout.cshtml"));
        var css = File.ReadAllText(Path.Combine(fridayDir, "wwwroot", "css", "site.css"));
        var js = File.ReadAllText(Path.Combine(fridayDir, "wwwroot", "js", "site.js"));

        Assert.Contains("globalThemeToggleBtn", layout);
        Assert.Contains("data-friday-theme", layout);
        Assert.Contains("data-bs-theme", layout);
        Assert.Contains("html[data-friday-theme=\"light\"]", css);
        Assert.Contains("friday_theme", js);
        Assert.Contains("friday:themechange", js);
    }

    [Fact]
    public async Task FileExportService_GeneratesValidRealFilesAcrossFormats()
    {
        using var scope = _provider.CreateScope();
        var reports = scope.ServiceProvider.GetRequiredService<IReportGeneratorService>();

        var sampleColumns = new List<string> { "Item", "Status", "Hours" };
        var sampleRows = new List<List<string>>
        {
            new() { "API Architecture", "Done", "4.5" },
            new() { "Mobile Export UI", "In Progress", "3.0" }
        };

        var pdfArtifact = await reports.ExportFileAsync(new FileExportRequest
        {
            Format = "pdf",
            Title = "Sprint Summary",
            FileName = "sprint_summary",
            Content = "# Sprint Highlights\nEverything is on track.",
            Columns = sampleColumns,
            Rows = sampleRows
        });
        var pdfFile = Assert.Single(pdfArtifact.Files);
        var pdfBytes = await reports.GetExportedFileAsync(pdfFile.ExportId);
        Assert.NotNull(pdfBytes);
        Assert.Equal("pdf", pdfFile.Format);
        Assert.Equal("sprint_summary.pdf", pdfFile.FileName);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes!.Bytes, 0, 5));

        var docxArtifact = await reports.ExportFileAsync(new FileExportRequest
        {
            Format = "docx",
            Title = "Sprint Word Doc",
            Content = "Executive briefing paragraph.",
            Columns = sampleColumns,
            Rows = sampleRows
        });
        var docxFile = Assert.Single(docxArtifact.Files);
        var docxBytes = await reports.GetExportedFileAsync(docxFile.ExportId);
        Assert.NotNull(docxBytes);
        using (var ms = new MemoryStream(docxBytes!.Bytes))
        using (var wordDoc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(ms, false))
        {
            Assert.Contains("Executive briefing paragraph.", wordDoc.MainDocumentPart!.Document!.InnerText);
        }

        var xlsxArtifact = await reports.ExportFileAsync(new FileExportRequest
        {
            Format = "excel",
            Title = "Sprint Sheet",
            Columns = sampleColumns,
            Rows = sampleRows
        });
        var xlsxFile = Assert.Single(xlsxArtifact.Files);
        Assert.Equal("xlsx", xlsxFile.Format);
        Assert.EndsWith(".xlsx", xlsxFile.FileName);
        var xlsxBytes = await reports.GetExportedFileAsync(xlsxFile.ExportId);
        Assert.NotNull(xlsxBytes);
        using (var ms = new MemoryStream(xlsxBytes!.Bytes))
        using (var ssDoc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(ms, false))
        {
            var sheetPart = ssDoc.WorkbookPart!.WorksheetParts.First();
            Assert.Contains("API Architecture", sheetPart.Worksheet!.InnerText);
        }

        var pptxArtifact = await reports.ExportFileAsync(new FileExportRequest
        {
            Format = "powerpoint",
            Title = "Sprint Deck",
            Content = "Slide One Overview\n---\nSlide Two Roadmap\n* Milestone A\n* Milestone B",
            Columns = sampleColumns,
            Rows = sampleRows
        });
        var pptxFile = Assert.Single(pptxArtifact.Files);
        Assert.Equal("pptx", pptxFile.Format);
        Assert.EndsWith(".pptx", pptxFile.FileName);
        var pptxBytes = await reports.GetExportedFileAsync(pptxFile.ExportId);
        Assert.NotNull(pptxBytes);
        using (var ms = new MemoryStream(pptxBytes!.Bytes))
        using (var presDoc = DocumentFormat.OpenXml.Packaging.PresentationDocument.Open(ms, false))
        {
            Assert.True(presDoc.PresentationPart!.SlideParts.Count() >= 2);
        }

        var csv = await reports.ExportFileAsync(new FileExportRequest { Format = "csv", Title = "Data", Columns = sampleColumns, Rows = sampleRows });
        var csvText = Encoding.UTF8.GetString((await reports.GetExportedFileAsync(csv.Files[0].ExportId))!.Bytes);
        Assert.Contains("Item,Status,Hours", csvText);
        Assert.Contains("API Architecture,Done,4.5", csvText);

        var tsv = await reports.ExportFileAsync(new FileExportRequest { Format = "tsv", Title = "Data", Columns = sampleColumns, Rows = sampleRows });
        Assert.Contains("Item\tStatus\tHours", Encoding.UTF8.GetString((await reports.GetExportedFileAsync(tsv.Files[0].ExportId))!.Bytes));

        var json = await reports.ExportFileAsync(new FileExportRequest { Format = "json", Title = "Data", Columns = sampleColumns, Rows = sampleRows });
        var jsonText = Encoding.UTF8.GetString((await reports.GetExportedFileAsync(json.Files[0].ExportId))!.Bytes);
        using (var parsedJson = JsonDocument.Parse(jsonText))
        {
            Assert.Equal("Data", parsedJson.RootElement.GetProperty("title").GetString());
        }

        var xml = await reports.ExportFileAsync(new FileExportRequest { Format = "xml", Title = "Data", Columns = sampleColumns, Rows = sampleRows });
        var xmlText = Encoding.UTF8.GetString((await reports.GetExportedFileAsync(xml.Files[0].ExportId))!.Bytes);
        var xDoc = System.Xml.Linq.XDocument.Parse(xmlText);
        Assert.Equal("FridayExport", xDoc.Root!.Name.LocalName);

        foreach (var fmt in new[] { "yaml", "html", "md", "rtf", "ics", "svg", "py" })
        {
            var custom = await reports.ExportFileAsync(new FileExportRequest
            {
                Format = fmt,
                Title = $"Sample {fmt}",
                Content = fmt == "py" ? "def greet():\n    return 'hello friday'\n" : $"Content for {fmt}",
                Columns = sampleColumns,
                Rows = sampleRows
            });
            var customFile = Assert.Single(custom.Files);
            var loaded = await reports.GetExportedFileAsync(customFile.ExportId);
            Assert.NotNull(loaded);
            Assert.EndsWith($".{fmt}", customFile.FileName);
            Assert.True(loaded!.Bytes.Length > 10);
        }

        var zip = await reports.ExportFileAsync(new FileExportRequest
        {
            Format = "zip",
            Title = "Bundle",
            Content = "Bundle readme content",
            Columns = sampleColumns,
            Rows = sampleRows
        });
        var zipFile = Assert.Single(zip.Files);
        var zipBytes = await reports.GetExportedFileAsync(zipFile.ExportId);
        Assert.NotNull(zipBytes);
        using (var ms = new MemoryStream(zipBytes!.Bytes))
        using (var archive = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Read))
        {
            Assert.True(archive.Entries.Count >= 2);
        }

        Assert.Null(await reports.GetExportedFileAsync("../secret"));
        Assert.Null(await reports.GetExportedFileAsync("not-a-valid-guid"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reports.ExportFileAsync(new FileExportRequest { Format = "exe", Title = "Bad", Content = "nope" }));
    }

    [Fact]
    public async Task FileExport_WorkspaceSourceIntentAndMobileSession_WorkEndToEnd()
    {
        using var scope = _provider.CreateScope();
        var mcp = scope.ServiceProvider.GetRequiredService<IMcpClient>();
        var router = scope.ServiceProvider.GetRequiredService<RequestIntentRouter>();
        var selector = scope.ServiceProvider.GetRequiredService<McpToolRelevanceSelector>();
        var orchestrator = scope.ServiceProvider.GetRequiredService<IFridayOrchestrator>();
        var reports = scope.ServiceProvider.GetRequiredService<IReportGeneratorService>();

        using var taskArgs = JsonDocument.Parse("""{"title":"Prepare Q4 Export Demo","priority":"High","category":"Work"}""");
        var created = await mcp.CallToolAsync("create_task", taskArgs.RootElement, new McpToolCallContext());
        Assert.True(created.Success);

        Assert.Equal(FridayRouteKind.PersonalMcp, router.Classify("Export my tasks as an Excel spreadsheet", null));
        Assert.Equal(FridayRouteKind.HybridProjectAndGeneral, router.Classify("Export a PowerPoint deck comparing Python and C#", null));

        var allTools = await mcp.ListToolsAsync();
        var selectedTools = selector.SelectRelevantTools(
            "Give me a downloadable xlsx file of my tasks",
            null,
            allTools);
        Assert.Contains(selectedTools, t => t.Name == "export_file");

        _fakeGroq.EnqueueToolCall("export_file", """{"format":"xlsx","workspace_source":"tasks","title":"Tasks Workbook"}""");
        _fakeGroq.EnqueueText("Your Excel workbook of tasks is ready to download.");

        var turn = await orchestrator.ProcessMessageAsync(new FridayChatRequest
        {
            Message = "Give me an Excel file of my tasks",
            InputMode = "text"
        });

        Assert.False(turn.IsError);
        Assert.NotNull(turn.Report);
        Assert.Single(turn.Report!.Files);
        var file = turn.Report.Files[0];
        Assert.Equal("xlsx", file.Format);
        Assert.StartsWith("/api/exports/", file.DownloadUrl);
        Assert.Contains("Excel workbook of tasks is ready", turn.SpokenSummary);
        Assert.Contains("downloadable XLSX file is ready", SpeechResponseCleaner.CleanForSpeech("", report: turn.Report));

        var loaded = await reports.GetExportedFileAsync(file.ExportId);
        Assert.NotNull(loaded);
        using (var ms = new MemoryStream(loaded!.Bytes))
        using (var ssDoc = DocumentFormat.OpenXml.Packaging.SpreadsheetDocument.Open(ms, false))
        {
            var sheetPart = ssDoc.WorkbookPart!.WorksheetParts.First();
            Assert.Contains("Prepare Q4 Export Demo", sheetPart.Worksheet!.InnerText);
        }

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["MobileApp:ApkVersion"] = "1.0.7" })
            .Build();
        var mobileCtrl = BuildMobileApiController(scope, cfg);
        var sessionRes = await mobileCtrl.GetSessionDetail(turn.SessionId, CancellationToken.None);
        var okObj = Assert.IsType<OkObjectResult>(sessionRes.Result);
        var detail = Assert.IsType<FRIDAY.Controllers.MobileChatSessionDetailDto>(okObj.Value);
        var assistantMsg = detail.Messages.Last(m => m.Role == "assistant");
        Assert.NotNull(assistantMsg.Report);
        Assert.Single(assistantMsg.Report!.Files);
        Assert.Equal(file.ExportId, assistantMsg.Report.Files[0].ExportId);
    }

    private static FRIDAY.Controllers.MobileApiController BuildMobileApiController(IServiceScope scope, IConfiguration config)
    {
        var sp = scope.ServiceProvider;
        using var lf = LoggerFactory.Create(_ => { });
        return new FRIDAY.Controllers.MobileApiController(
            sp.GetRequiredService<IFridayOrchestrator>(),
            sp.GetRequiredService<IDashboardService>(),
            sp.GetRequiredService<FridayDbContext>(),
            sp.GetRequiredService<IGroqLlmClient>(),
            sp.GetRequiredService<IMcpClient>(),
            config,
            sp.GetRequiredService<IHostEnvironment>(),
            lf.CreateLogger<FRIDAY.Controllers.MobileApiController>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
    }

    private static ServiceProvider BuildMvcRenderServices(IWebHostEnvironment env, IConfiguration config)
    {
        var services = new ServiceCollection();
        env.ApplicationName = typeof(FRIDAY.Controllers.HomeController).Assembly.GetName().Name ?? "FRIDAY";
        var listener = new DiagnosticListener("Friday.Tests");
        services.AddSingleton<IWebHostEnvironment>(env);
        services.AddSingleton<IHostEnvironment>(env);
        services.AddSingleton<IConfiguration>(config);
        services.AddSingleton(listener);
        services.AddSingleton<DiagnosticSource>(listener);
        services.AddLogging();
        services.AddSingleton<ApkDownloadService>();
        services.AddControllersWithViews()
            .AddApplicationPart(typeof(FRIDAY.Controllers.HomeController).Assembly);
        return services.BuildServiceProvider();
    }

    private static async Task<string> RenderPartialAsync(IServiceProvider sp, string viewName, object model)
    {
        var viewEngine = sp.GetRequiredService<IRazorViewEngine>();
        var tempDataProvider = sp.GetRequiredService<ITempDataProvider>();
        var actionContext = new ActionContext(
            new DefaultHttpContext { RequestServices = sp },
            new RouteData(),
            new ActionDescriptor());

        var viewResult = viewEngine.FindView(actionContext, viewName, isMainPage: false);
        Assert.True(viewResult.Success, $"Could not find Razor view '{viewName}'.");

        await using var sw = new StringWriter();
        var viewData = new ViewDataDictionary(new EmptyModelMetadataProvider(), new ModelStateDictionary())
        {
            Model = model
        };
        var viewContext = new ViewContext(
            actionContext,
            viewResult.View,
            viewData,
            new TempDataDictionary(actionContext.HttpContext, tempDataProvider),
            sw,
            new HtmlHelperOptions());

        await viewResult.View.RenderAsync(viewContext);
        return sw.ToString();
    }

    public void Dispose()
    {
        _provider.Dispose();
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // Ignore temp file cleanup locks
        }
    }

    private sealed class FakeWebSearchService : IWebSearchService
    {
        public int CallCount { get; private set; }
        public WebSearchResult NextResult { get; set; } = new() { Success = false, ProviderName = "TestWebSearch" };

        public Task<WebSearchResult> SearchAsync(string query, CancellationToken ct = default)
        {
            CallCount++;
            return Task.FromResult(NextResult);
        }
    }

    private sealed class ScriptedGroqClient : IGroqLlmClient
    {
        private readonly Queue<LlmCompletionResult> _queue = new();

        public bool IsConfigured => true;
        public string ConfiguredModel => "test-scripted-model";
        public int LastToolSchemaCount { get; private set; }
        public IReadOnlyList<LlmChatMessage> LastMessages { get; private set; } = Array.Empty<LlmChatMessage>();

        public void EnqueueText(string text)
        {
            _queue.Enqueue(new LlmCompletionResult
            {
                Success = true,
                Content = text
            });
        }

        public void EnqueueToolCall(string toolName, string argsJson)
        {
            _queue.Enqueue(new LlmCompletionResult
            {
                Success = true,
                ToolCalls = new List<LlmToolCall>
                {
                    new() { Id = "call_1", Name = toolName, ArgumentsJson = argsJson }
                }
            });
        }

        public void EnqueueFailure()
        {
            _queue.Enqueue(new LlmCompletionResult
            {
                Success = false,
                ErrorCode = "HTTP_503"
            });
        }

        public Task<LlmCompletionResult> CompleteAsync(
            IReadOnlyList<LlmChatMessage> messages,
            IReadOnlyList<McpToolDescriptor> availableTools,
            CancellationToken ct = default)
        {
            LastMessages = messages;
            LastToolSchemaCount = availableTools.Count;

            if (_queue.Count > 0)
                return Task.FromResult(_queue.Dequeue());

            return Task.FromResult(new LlmCompletionResult
            {
                Success = true,
                Content = "Processed verified records."
            });
        }
    }

    private sealed class TestHostEnvironment : IHostEnvironment
    {
        public TestHostEnvironment(string contentRootPath) => ContentRootPath = contentRootPath;
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Friday.Tests";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public TestWebHostEnvironment(string contentRootPath, string webRootPath)
        {
            ContentRootPath = contentRootPath;
            WebRootPath = webRootPath;
            WebRootFileProvider = new PhysicalFileProvider(webRootPath);
        }

        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Friday.Tests";
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; }
        public IFileProvider WebRootFileProvider { get; set; }
    }
}

