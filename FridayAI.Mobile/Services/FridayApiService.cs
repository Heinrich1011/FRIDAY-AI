using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;

namespace FridayAI.Mobile.Services;

public sealed record ApiCallResult<T>(bool Success, T? Data, string? ErrorMessage, HttpStatusCode? StatusCode = null);

public sealed class FridayApiService
{
    private readonly HttpClient _http;
    private readonly AppSettingsService _settings;

    public FridayApiService(HttpClient http, AppSettingsService settings)
    {
        _http = http;
        _settings = settings;
    }

    public Task<ApiCallResult<MobileHealthResponse>> CheckHealthAsync(CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, "/api/mobile/health", FridayJsonContext.Default.MobileHealthResponse, ct);

    public Task<ApiCallResult<FridayChatResponseDto>> SendChatAsync(FridayChatRequestDto request, CancellationToken ct = default)
    {
        request.ClientTimezoneOffsetMinutes = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
        return SendAsync(HttpMethod.Post, "/api/mobile/chat/send", request, FridayJsonContext.Default.FridayChatRequestDto, FridayJsonContext.Default.FridayChatResponseDto, ct);
    }

    public Task<ApiCallResult<List<ChatSessionSummaryDto>>> GetSessionsAsync(CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, "/api/mobile/chat/sessions", FridayJsonContext.Default.ListChatSessionSummaryDto, ct);

    public Task<ApiCallResult<ChatSessionDetailDto>> GetSessionDetailAsync(Guid sessionId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, $"/api/mobile/chat/sessions/{sessionId}", FridayJsonContext.Default.ChatSessionDetailDto, ct);

    public Task<ApiCallResult<object>> DeleteSessionAsync(Guid sessionId, CancellationToken ct = default)
        => SendNoBodyResponseAsync(HttpMethod.Delete, $"/api/mobile/chat/sessions/{sessionId}", ct);

    public Task<ApiCallResult<TasksResponseDto>> GetTasksAsync(string filter = "all", CancellationToken ct = default)
    {
        int offset = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
        return SendAsync(HttpMethod.Get, $"/api/mobile/tasks?filter={Uri.EscapeDataString(filter)}&tzOffsetMinutes={offset}", FridayJsonContext.Default.TasksResponseDto, ct);
    }

    public Task<ApiCallResult<MobileTaskItemDto>> CreateTaskAsync(CreateTaskRequestDto request, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, "/api/mobile/tasks", request, FridayJsonContext.Default.CreateTaskRequestDto, FridayJsonContext.Default.MobileTaskItemDto, ct);

    public Task<ApiCallResult<MobileTaskItemDto>> ToggleTaskAsync(int taskId, CancellationToken ct = default)
    {
        int offset = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
        return SendAsync(HttpMethod.Post, $"/api/mobile/tasks/{taskId}/toggle?tzOffsetMinutes={offset}", FridayJsonContext.Default.MobileTaskItemDto, ct);
    }

    public Task<ApiCallResult<object>> DeleteTaskAsync(int taskId, CancellationToken ct = default)
        => SendNoBodyResponseAsync(HttpMethod.Delete, $"/api/mobile/tasks/{taskId}", ct);

    public Task<ApiCallResult<DashboardSummaryDto>> GetSummaryAsync(CancellationToken ct = default)
    {
        int offset = (int)TimeZoneInfo.Local.GetUtcOffset(DateTime.UtcNow).TotalMinutes;
        return SendAsync(HttpMethod.Get, $"/api/mobile/summary?tzOffsetMinutes={offset}", FridayJsonContext.Default.DashboardSummaryDto, ct);
    }

    private Task<ApiCallResult<TResponse>> SendAsync<TResponse>(
        HttpMethod method,
        string relativePath,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
        => SendCoreAsync<object, TResponse>(method, relativePath, null, null, responseTypeInfo, ct);

    private Task<ApiCallResult<TResponse>> SendAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest payload,
        JsonTypeInfo<TRequest> requestTypeInfo,
        JsonTypeInfo<TResponse> responseTypeInfo,
        CancellationToken ct)
        => SendCoreAsync(method, relativePath, payload, requestTypeInfo, responseTypeInfo, ct);

    private Task<ApiCallResult<object>> SendNoBodyResponseAsync(
        HttpMethod method,
        string relativePath,
        CancellationToken ct)
        => SendCoreAsync<object, object>(method, relativePath, null, null, null, ct);

    private async Task<ApiCallResult<TResponse>> SendCoreAsync<TRequest, TResponse>(
        HttpMethod method,
        string relativePath,
        TRequest? payload,
        JsonTypeInfo<TRequest>? requestTypeInfo,
        JsonTypeInfo<TResponse>? responseTypeInfo,
        CancellationToken ct)
    {
        var baseUrl = _settings.BackendBaseUrl;
        if (!Uri.TryCreate($"{baseUrl}{relativePath}", UriKind.Absolute, out var targetUri))
        {
            return new ApiCallResult<TResponse>(false, default, $"Invalid backend URL configured: {baseUrl}");
        }

        using var req = new HttpRequestMessage(method, targetUri);
        var key = _settings.MobileApiKey;
        if (!string.IsNullOrWhiteSpace(key))
        {
            req.Headers.TryAddWithoutValidation("X-Friday-Mobile-Key", key);
        }

        if (payload is not null && requestTypeInfo is not null)
        {
            req.Content = JsonContent.Create(payload, requestTypeInfo);
        }

        try
        {
            using var res = await _http.SendAsync(req, ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new ApiCallResult<TResponse>(false, default, "Unauthorized: configure the matching Mobile API Key in Settings.", res.StatusCode);
            }

            if (!res.IsSuccessStatusCode)
            {
                var body = await res.Content.ReadAsStringAsync(ct);
                var msg = string.IsNullOrWhiteSpace(body)
                    ? $"Server returned {(int)res.StatusCode} ({res.ReasonPhrase})."
                    : $"Server returned {(int)res.StatusCode}: {body}";
                return new ApiCallResult<TResponse>(false, default, msg, res.StatusCode);
            }

            if (responseTypeInfo is null)
            {
                return new ApiCallResult<TResponse>(true, default, null, res.StatusCode);
            }

            var data = await res.Content.ReadFromJsonAsync(responseTypeInfo, ct);
            return data is not null
                ? new ApiCallResult<TResponse>(true, data, null, res.StatusCode)
                : new ApiCallResult<TResponse>(false, default, "Empty response received from FRIDAY server.", res.StatusCode);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ApiCallResult<TResponse>(false, default, $"Timed out connecting to {baseUrl}. Check that FRIDAY is running.");
        }
        catch (HttpRequestException ex)
        {
            return new ApiCallResult<TResponse>(false, default, $"Cannot reach FRIDAY backend at {baseUrl}: {ex.Message}");
        }
        catch (Exception ex)
        {
            return new ApiCallResult<TResponse>(false, default, $"Unexpected client error: {ex.Message}");
        }
    }
}

