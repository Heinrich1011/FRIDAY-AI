using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Friday.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace FRIDAY.Services;

/// <summary>
/// Server-side live web search and real-time weather provider for time-sensitive questions.
/// Uses key-free public endpoints (Open-Meteo, DuckDuckGo, Wikipedia) without exposing internal keys.
/// </summary>
public partial class LiveWebSearchService : IWebSearchService
{
    private readonly HttpClient _http;
    private readonly ILogger<LiveWebSearchService> _logger;

    public LiveWebSearchService(HttpClient http, ILogger<LiveWebSearchService> logger)
    {
        _http = http;
        _logger = logger;
    }

    public async Task<WebSearchResult> SearchAsync(string query, CancellationToken ct = default)
    {
        var cleanQuery = (query ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanQuery))
        {
            return new WebSearchResult { Success = false, Query = cleanQuery, ErrorMessage = "Empty query." };
        }

        // 1. Live weather queries -> Open-Meteo (accurate current weather without API key)
        if (IsWeatherQuery(cleanQuery))
        {
            var weatherResult = await TryOpenMeteoWeatherAsync(cleanQuery, ct);
            if (weatherResult is not null && weatherResult.Success && weatherResult.Hits.Count > 0)
            {
                return weatherResult;
            }
        }

        // 2. Primary general web search -> DuckDuckGo HTML lightweight results
        var ddgHits = await TryDuckDuckGoHtmlAsync(cleanQuery, ct);
        if (ddgHits.Count > 0)
        {
            return new WebSearchResult
            {
                Success = true,
                Query = cleanQuery,
                ProviderName = "DuckDuckGo Web Search",
                Hits = ddgHits
            };
        }

        // 3. Fallback 1 -> DuckDuckGo Instant Answer API
        var instantHits = await TryDuckDuckGoInstantAsync(cleanQuery, ct);
        if (instantHits.Count > 0)
        {
            return new WebSearchResult
            {
                Success = true,
                Query = cleanQuery,
                ProviderName = "DuckDuckGo Instant Answer",
                Hits = instantHits
            };
        }

        // 4. Fallback 2 -> Wikipedia live search API
        var wikiHits = await TryWikipediaSearchAsync(cleanQuery, ct);
        if (wikiHits.Count > 0)
        {
            return new WebSearchResult
            {
                Success = true,
                Query = cleanQuery,
                ProviderName = "Wikipedia Live Search",
                Hits = wikiHits
            };
        }

        return new WebSearchResult
        {
            Success = false,
            Query = cleanQuery,
            ProviderName = "WebSearch",
            ErrorMessage = "No live web search results were returned or the search endpoints were unreachable."
        };
    }

    private async Task<WebSearchResult?> TryOpenMeteoWeatherAsync(string query, CancellationToken ct)
    {
        var place = ExtractWeatherLocation(query);
        if (string.IsNullOrWhiteSpace(place))
        {
            return null;
        }

        try
        {
            var geoUrl = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(place)}&count=1&language=en&format=json";
            using var geoResp = await _http.GetAsync(geoUrl, ct);
            if (!geoResp.IsSuccessStatusCode) return null;

            var geoJson = await geoResp.Content.ReadAsStringAsync(ct);
            using var geoDoc = JsonDocument.Parse(geoJson);
            if (!geoDoc.RootElement.TryGetProperty("results", out var results) || results.GetArrayLength() == 0)
                return null;

            var first = results[0];
            double lat = first.GetProperty("latitude").GetDouble();
            double lon = first.GetProperty("longitude").GetDouble();
            string name = first.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? place : place;
            string country = first.TryGetProperty("country", out var cEl) ? cEl.GetString() ?? "" : "";

            var weatherUrl = $"https://api.open-meteo.com/v1/forecast?latitude={lat.ToString(System.Globalization.CultureInfo.InvariantCulture)}&longitude={lon.ToString(System.Globalization.CultureInfo.InvariantCulture)}&current=temperature_2m,relative_humidity_2m,apparent_temperature,weather_code,wind_speed_10m&timezone=auto";
            using var wResp = await _http.GetAsync(weatherUrl, ct);
            if (!wResp.IsSuccessStatusCode) return null;

            var wJson = await wResp.Content.ReadAsStringAsync(ct);
            using var wDoc = JsonDocument.Parse(wJson);
            if (!wDoc.RootElement.TryGetProperty("current", out var cur)) return null;

            double tempC = cur.TryGetProperty("temperature_2m", out var tEl) ? tEl.GetDouble() : double.NaN;
            double feelsC = cur.TryGetProperty("apparent_temperature", out var fEl) ? fEl.GetDouble() : double.NaN;
            int humidity = cur.TryGetProperty("relative_humidity_2m", out var hEl) ? hEl.GetInt32() : -1;
            double windKmh = cur.TryGetProperty("wind_speed_10m", out var wsEl) ? wsEl.GetDouble() : double.NaN;
            int wmo = cur.TryGetProperty("weather_code", out var wcEl) ? wcEl.GetInt32() : -1;
            string observedAt = cur.TryGetProperty("time", out var timeEl) ? timeEl.GetString() ?? "" : "";

            var locLabel = string.IsNullOrWhiteSpace(country) ? name : $"{name}, {country}";
            var summary = $"Current weather in {locLabel} (observed {observedAt} local time): {DescribeWmoCode(wmo)}, temperature {tempC:0.#}°C (feels like {feelsC:0.#}°C), humidity {humidity}%, wind {windKmh:0.#} km/h.";

            return new WebSearchResult
            {
                Success = true,
                Query = query,
                ProviderName = "Open-Meteo Live Weather",
                Hits = new List<WebSearchHit>
                {
                    new()
                    {
                        Title = $"Current Weather for {locLabel}",
                        Url = "https://open-meteo.com/",
                        Source = "Open-Meteo",
                        Snippet = summary
                    }
                }
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Open-Meteo live weather lookup failed cleanly: {ErrorType}", ex.GetType().Name);
            return null;
        }
    }

    private async Task<List<WebSearchHit>> TryDuckDuckGoHtmlAsync(string query, CancellationToken ct)
    {
        var hits = new List<WebSearchHit>();
        try
        {
            var url = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; FRIDAY-Assistant/1.0)");

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return hits;
            }

            var html = await resp.Content.ReadAsStringAsync(ct);
            var linkMatches = DdgLinkRegex().Matches(html);
            var snippetMatches = DdgSnippetRegex().Matches(html);

            for (int i = 0; i < linkMatches.Count && hits.Count < 5; i++)
            {
                var rawHref = WebUtility.HtmlDecode(linkMatches[i].Groups[1].Value);
                var title = CleanHtmlText(linkMatches[i].Groups[2].Value);
                var snippet = i < snippetMatches.Count ? CleanHtmlText(snippetMatches[i].Groups[1].Value) : string.Empty;
                var resolvedUrl = UnwrapDdgUrl(rawHref);

                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(resolvedUrl))
                    continue;

                var host = Uri.TryCreate(resolvedUrl, UriKind.Absolute, out var uri) ? uri.Host : "web";
                hits.Add(new WebSearchHit
                {
                    Title = title,
                    Url = resolvedUrl,
                    Snippet = snippet,
                    Source = host
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("DuckDuckGo HTML search failed cleanly: {ErrorType}", ex.GetType().Name);
        }
        return hits;
    }

    private async Task<List<WebSearchHit>> TryDuckDuckGoInstantAsync(string query, CancellationToken ct)
    {
        var hits = new List<WebSearchHit>();
        try
        {
            var url = $"https://api.duckduckgo.com/?q={Uri.EscapeDataString(query)}&format=json&no_html=1&skip_disambig=1";
            using var resp = await _http.GetAsync(url, ct);
            if (!resp.IsSuccessStatusCode) return hits;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var absText = root.TryGetProperty("AbstractText", out var aEl) ? aEl.GetString() : null;
            var absUrl = root.TryGetProperty("AbstractURL", out var uEl) ? uEl.GetString() : null;
            var absSource = root.TryGetProperty("AbstractSource", out var sEl) ? sEl.GetString() : null;
            var heading = root.TryGetProperty("Heading", out var hEl) ? hEl.GetString() : null;

            if (!string.IsNullOrWhiteSpace(absText) && !string.IsNullOrWhiteSpace(absUrl))
            {
                hits.Add(new WebSearchHit
                {
                    Title = heading ?? query,
                    Url = absUrl,
                    Snippet = absText,
                    Source = absSource ?? "DuckDuckGo"
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("DuckDuckGo Instant Answer lookup failed cleanly: {ErrorType}", ex.GetType().Name);
        }
        return hits;
    }

    private async Task<List<WebSearchHit>> TryWikipediaSearchAsync(string query, CancellationToken ct)
    {
        var hits = new List<WebSearchHit>();
        try
        {
            var url = $"https://en.wikipedia.org/w/api.php?action=query&list=search&srsearch={Uri.EscapeDataString(query)}&utf8=1&format=json&srlimit=4";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("FRIDAY-Assistant/1.0 (https://localhost)");

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return hits;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("query", out var qEl)
                || !qEl.TryGetProperty("search", out var arr)
                || arr.ValueKind != JsonValueKind.Array)
            {
                return hits;
            }

            foreach (var item in arr.EnumerateArray())
            {
                var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() : null;
                var snippetRaw = item.TryGetProperty("snippet", out var sEl) ? sEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(title)) continue;

                var pageUrl = $"https://en.wikipedia.org/wiki/{Uri.EscapeDataString(title.Replace(' ', '_'))}";
                hits.Add(new WebSearchHit
                {
                    Title = title,
                    Url = pageUrl,
                    Snippet = CleanHtmlText(snippetRaw ?? string.Empty),
                    Source = "en.wikipedia.org"
                });
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Wikipedia live search failed cleanly: {ErrorType}", ex.GetType().Name);
        }
        return hits;
    }

    private static bool IsWeatherQuery(string query)
        => Regex.IsMatch(query, @"\b(weather|forecast|temperature|rain|humidity)\b", RegexOptions.IgnoreCase);

    private static string ExtractWeatherLocation(string query)
    {
        var m = WeatherCityRegex().Match(query);
        if (m.Success)
        {
            return m.Groups[1].Value.Trim(' ', '?', '.', '!');
        }
        return string.Empty;
    }

    private static string UnwrapDdgUrl(string href)
    {
        if (string.IsNullOrWhiteSpace(href)) return string.Empty;
        if (href.StartsWith("//")) href = "https:" + href;
        var uddgIdx = href.IndexOf("uddg=", StringComparison.OrdinalIgnoreCase);
        if (uddgIdx >= 0)
        {
            var encoded = href[(uddgIdx + 5)..];
            var ampIdx = encoded.IndexOf('&');
            if (ampIdx >= 0) encoded = encoded[..ampIdx];
            var decoded = Uri.UnescapeDataString(encoded);
            if (Uri.TryCreate(decoded, UriKind.Absolute, out _)) return decoded;
        }
        return Uri.TryCreate(href, UriKind.Absolute, out _) ? href : string.Empty;
    }

    private static string CleanHtmlText(string raw)
    {
        var noTags = HtmlTagRegex().Replace(raw ?? string.Empty, " ");
        var decoded = WebUtility.HtmlDecode(noTags);
        return WhitespaceRegex().Replace(decoded, " ").Trim();
    }

    private static string DescribeWmoCode(int code) => code switch
    {
        0 => "Clear sky",
        1 or 2 or 3 => "Partly cloudy",
        45 or 48 => "Foggy",
        51 or 53 or 55 => "Drizzle",
        61 or 63 or 65 => "Rain",
        66 or 67 => "Freezing rain",
        71 or 73 or 75 or 77 => "Snow",
        80 or 81 or 82 => "Rain showers",
        95 or 96 or 99 => "Thunderstorm",
        _ => "Mixed conditions"
    };

    [GeneratedRegex(@"class=""result__a""[^>]*href=""([^""]+)""[^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DdgLinkRegex();

    [GeneratedRegex(@"class=""result__snippet""[^>]*>([\s\S]*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex DdgSnippetRegex();

    [GeneratedRegex(@"\b(?:in|at|for|near)\s+([A-Za-z][A-Za-z\s,.-]{1,45})(?:\s+(?:today|now|tonight|right now))?[\?\.\!]*$", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex WeatherCityRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.Compiled)]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s{2,}", RegexOptions.Compiled)]
    private static partial Regex WhitespaceRegex();
}

