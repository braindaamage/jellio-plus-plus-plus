using System;
using System.Collections.Concurrent;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Jellyfin.Plugin.Jellio.Helpers;
using Jellyfin.Plugin.Jellio.Models;
using Jellyfin.Plugin.Jellio.Services;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Jellio.Controllers;

[ApiController]
[ConfigAuthorize]
[Route("jelliopp/{config}/jellyseerr")]
public class RequestController : ControllerBase
{
    // Simple in-memory cache to prevent concurrent duplicate requests (userId:tmdbId:type -> timestamp)
    private static readonly ConcurrentDictionary<string, DateTime> _requestCache = new();
    private static readonly ConcurrentDictionary<string, object> _requestLocks = new();
    private static readonly TimeSpan _cacheDuration = TimeSpan.FromSeconds(30);

    // Outcome of the first call per cache key, so the player's repeated range requests get the same clip
    private static readonly ConcurrentDictionary<string, ConfirmationKind> _resultCache = new();

    private static string CacheKey(Guid userId, string identifier, string type) => $"{userId}:{identifier}:{type}";

    private FileContentResult Video(ConfirmationKind kind, string? cacheKey = null)
    {
        if (cacheKey is not null)
        {
            _resultCache[cacheKey] = kind;
        }

        var file = File(ConfirmationVideo.Get(kind), ConfirmationVideo.ContentType);
        file.EnableRangeProcessing = true;
        return file;
    }

    private static bool TryMarkAsProcessing(Guid userId, string identifier, string type)
    {
        var cacheKey = CacheKey(userId, identifier, type);
        var lockObj = _requestLocks.GetOrAdd(cacheKey, _ => new object());

        lock (lockObj)
        {
            if (_requestCache.TryGetValue(cacheKey, out var timestamp))
            {
                if (DateTime.UtcNow - timestamp < _cacheDuration)
                {
                    var msg = $"[Jellyseerr] Skipping duplicate request (cached {(DateTime.UtcNow - timestamp).TotalSeconds:F1}s ago)";
                    Console.WriteLine(msg);
                    LogBuffer.AddLog(msg, LogLevel.Info);
                    return false; // Already requested
                }
            }

            // Mark as being processed NOW
            _requestCache[cacheKey] = DateTime.UtcNow;
            return true; // OK to process
        }
    }

    private static HttpClient CreateHttpClient(string baseUrl, string? apiKey)
    {
        return JellyseerrHttpClient.Create(baseUrl, apiKey);
    }

    [HttpGet]
    public async Task<IActionResult> CreateRequest(
        [ConfigFromBase64Json] ConfigModel? config,
        [FromQuery] string type,
        [FromQuery] int? tmdbId,
        [FromQuery] string? imdbId,
        [FromQuery] string? title,
        [FromQuery] int? season,
        [FromQuery] int? episode
    )
    {
        try
        {
            var requestMsg = $"[Jellyseerr] Request received: type={type}, tmdbId={tmdbId}, imdbId={imdbId}, title={title}";
            Console.WriteLine(requestMsg);
            LogBuffer.AddLog(requestMsg, LogLevel.Info);

            if (config is null)
            {
                var errorMsg = "[Jellyseerr] ERROR: Config is null";
                Console.WriteLine(errorMsg);
                LogBuffer.AddLog(errorMsg, LogLevel.Error);
                return BadRequest("Invalid or missing configuration.");
            }

            // Get userId from context (set by ConfigAuthorize filter)
            var userId = (Guid?)HttpContext.Items["JellioUserId"];
            if (userId == null)
            {
                var errorMsg = "[Jellyseerr] ERROR: No user ID in context";
                Console.WriteLine(errorMsg);
                LogBuffer.AddLog(errorMsg, LogLevel.Error);
                return Unauthorized();
            }

            var configMsg = $"[Jellyseerr] Config loaded: Enabled={config.JellyseerrEnabled}, Url={config.JellyseerrUrl}, HasApiKey={!string.IsNullOrWhiteSpace(config.JellyseerrApiKey)}";
            Console.WriteLine(configMsg);
            LogBuffer.AddLog(configMsg, LogLevel.Info);

            if (!config.JellyseerrEnabled || string.IsNullOrWhiteSpace(config.JellyseerrUrl))
            {
                var errorMsg = "[Jellyseerr] ERROR: Jellyseerr not configured or disabled";
                Console.WriteLine(errorMsg);
                LogBuffer.AddLog(errorMsg, LogLevel.Error);
                return Video(ConfirmationKind.Error);
            }

            int? maybeTmdbId = tmdbId;

            using var client = CreateHttpClient(config.JellyseerrUrl!, config.JellyseerrApiKey);

            // Resolve TMDB ID via Jellyseerr search if not provided
            if (maybeTmdbId is null)
            {
                if (string.IsNullOrWhiteSpace(title))
                {
                    Console.WriteLine("[Jellyseerr] ERROR: No tmdbId or title provided");
                    return Video(ConfirmationKind.Error);
                }

                Console.WriteLine($"[Jellyseerr] Searching Jellyseerr for title: {title}");
                var searchUri = $"api/v1/search?query={Uri.EscapeDataString(title!)}";
                using var resp = await client.GetAsync(searchUri);
                Console.WriteLine($"[Jellyseerr] Search response status: {resp.StatusCode}");

                if (resp.IsSuccessStatusCode)
                {
                    using var doc = JsonDocument.Parse(await resp.Content.ReadAsStreamAsync());
                    if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
                    {
                        Console.WriteLine($"[Jellyseerr] Found {results.GetArrayLength()} search results");
                        foreach (var el in results.EnumerateArray())
                        {
                            var mediaType = el.TryGetProperty("mediaType", out var mt) ? mt.GetString() : null;
                            if (!string.IsNullOrEmpty(mediaType) && string.Equals(mediaType, type, StringComparison.OrdinalIgnoreCase))
                            {
                                if (el.TryGetProperty("id", out var idEl) && idEl.TryGetInt32(out var idVal))
                                {
                                    maybeTmdbId = idVal;
                                    Console.WriteLine($"[Jellyseerr] Matched TMDB ID: {idVal}");
                                    break;
                                }
                            }
                        }
                    }
                }
                else
                {
                    var errorContent = await resp.Content.ReadAsStringAsync();
                    Console.WriteLine($"[Jellyseerr] Search failed: {errorContent}");
                }
            }

            if (maybeTmdbId is null)
            {
                Console.WriteLine("[Jellyseerr] ERROR: Could not resolve TMDB ID");
                return Video(ConfirmationKind.Error);
            }

            int id = maybeTmdbId.Value;
            Console.WriteLine($"[Jellyseerr] Using TMDB ID: {id}");

            bool isTV = string.Equals(type, "tv", StringComparison.OrdinalIgnoreCase);

            // Check for duplicate request (with lock to prevent race condition)
            var identifier = $"{type}:{id.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
            var cacheKey = CacheKey(userId.Value, identifier, type);
            if (!TryMarkAsProcessing(userId.Value, identifier, type))
            {
                return Video(_resultCache.TryGetValue(cacheKey, out var previous) ? previous : ConfirmationKind.Sent);
            }

            var status = await JellyseerrStatusService.GetMediaStatus(client, id, type);
            if (JellyseerrStatusService.HasExistingRequestOrMedia(status))
            {
                var duplicateMsg = $"[Jellyseerr] Existing Jellyseerr media/request found for {type} TMDB {id}: {status}";
                Console.WriteLine(duplicateMsg);
                LogBuffer.AddLog(duplicateMsg, LogLevel.Info);
                return Video(ConfirmationKind.Exists, cacheKey);
            }

            // Build request body - only include seasons for TV shows
            object body;
            if (isTV)
            {
                int[]? seasons = null;
                if (season.HasValue)
                {
                    seasons = new[] { season.Value };
                    Console.WriteLine($"[Jellyseerr] Requesting TV season: {season.Value}");
                }

                body = new
                {
                    mediaType = "tv",
                    mediaId = id,
                    seasons
                };
            }
            else
            {
                // For movies, don't include seasons field at all
                body = new
                {
                    mediaType = "movie",
                    mediaId = id
                };
            }

            Console.WriteLine($"[Jellyseerr] Sending request to Jellyseerr: {config.JellyseerrUrl}/api/v1/request");
            using var createResp = await client.PostAsJsonAsync("api/v1/request", body);
            Console.WriteLine($"[Jellyseerr] Request response status: {createResp.StatusCode}");

            if (createResp.IsSuccessStatusCode)
            {
                Console.WriteLine("[Jellyseerr] ✓ Request successful!");
                JellyseerrStatusService.MarkLocalStatus(id, type, "pending");

                // Already marked in cache at the start, no need to mark again

                // Return a short confirmation clip so the player shows a message instead of an error
                return Video(ConfirmationKind.Sent, cacheKey);
            }

            var failContent = await createResp.Content.ReadAsStringAsync();
            Console.WriteLine($"[Jellyseerr] ERROR: Request failed with: {failContent}");
            return Video(ConfirmationKind.Error, cacheKey);
        }
        catch (Exception ex)
        {
            var errorMsg = $"[Jellyseerr] EXCEPTION: {ex.Message}";
            var stackMsg = $"[Jellyseerr] Stack trace: {ex.StackTrace}";
            Console.WriteLine(errorMsg);
            Console.WriteLine(stackMsg);
            LogBuffer.AddLog(errorMsg, LogLevel.Error);
            LogBuffer.AddLog(stackMsg, LogLevel.Error);
            return Video(ConfirmationKind.Error);
        }
    }
}
