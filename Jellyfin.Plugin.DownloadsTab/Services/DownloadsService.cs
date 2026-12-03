using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DownloadsTab.Configuration;
using Jellyfin.Plugin.DownloadsTab.Models;

namespace Jellyfin.Plugin.DownloadsTab.Services;

/// <summary>
/// Talks to Sonarr, Radarr and qBittorrent and merges their queues into one
/// <see cref="QueueStatus"/> snapshot. Each service is fetched independently,
/// so one service being down never blocks the other two.
/// </summary>
public sealed class DownloadsService
{
    // Sonarr/Radarr need no cookies: one shared client is fine and avoids
    // socket churn. The X-Api-Key header is set per request.
    private static readonly HttpClient SharedClient = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    /// <summary>
    /// Gets the combined download status: active downloads, stuck/failed
    /// items and items imported / ready to watch.
    /// </summary>
    public async Task<QueueStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var result = new QueueStatus { GeneratedAtUtc = DateTime.UtcNow };

        await FetchArrQueueAsync("Sonarr", config.SonarrUrl, config.SonarrApiKey, isSonarr: true, result, cancellationToken).ConfigureAwait(false);
        await FetchArrQueueAsync("Radarr", config.RadarrUrl, config.RadarrApiKey, isSonarr: false, result, cancellationToken).ConfigureAwait(false);
        await FetchQBittorrentAsync(config, result, cancellationToken).ConfigureAwait(false);

        return result;
    }

    /// <summary>
    /// Retries a stuck/failed item: a new Sonarr series search, a new Radarr
    /// movie search, or a qBittorrent reannounce (ask trackers for peers again).
    /// </summary>
    /// <param name="source">Sonarr, Radarr or qBittorrent.</param>
    /// <param name="id">Sonarr series id, Radarr movie id, or torrent hash.</param>
    public async Task<RetryOutcome> RetrySearchAsync(string source, string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            return new RetryOutcome(false, "Source is required.");
        }

        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        return source.Trim().ToLowerInvariant() switch
        {
            "sonarr" => await RetrySonarrSearchAsync(config, id, cancellationToken).ConfigureAwait(false),
            "radarr" => await RetryRadarrSearchAsync(config, id, cancellationToken).ConfigureAwait(false),
            "qbittorrent" => await RetryQBittorrentAsync(config, id, cancellationToken).ConfigureAwait(false),
            _ => new RetryOutcome(false, "Unknown source '" + source + "'. Expected Sonarr, Radarr or qBittorrent."),
        };
    }

    private static string TrimUrl(string url) => url.Trim().TrimEnd('/');

    private static void Categorize(DownloadItem item, QueueStatus result)
    {
        if (item.Status == "Completed")
        {
            result.ReadyToWatch.Add(item);
        }
        else if (item.IsStuck || item.IsFailed)
        {
            result.StuckOrFailed.Add(item);
        }
        else
        {
            result.Downloading.Add(item);
        }
    }

    private static string GetString(JsonElement element, string name, string fallback = "")
    {
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? fallback
            : fallback;
    }

    private static long GetInt64(JsonElement element, string name, long fallback = 0)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }

        return value.TryGetInt64(out var number) ? number : fallback;
    }

    private static double GetDouble(JsonElement element, string name, double fallback = 0)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return fallback;
        }

        return value.TryGetDouble(out var number) ? number : fallback;
    }

    private async Task FetchArrQueueAsync(
        string label,
        string baseUrl,
        string apiKey,
        bool isSonarr,
        QueueStatus result,
        CancellationToken cancellationToken)
    {
        var service = new ServiceStatus { Name = label };
        result.Services.Add(service);

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiKey))
        {
            service.Configured = false;
            service.Error = "Not configured — set the URL and API key in the plugin settings.";
            return;
        }

        service.Configured = true;
        try
        {
            // First page only (200 items) — plenty for a solo user.
            var url = TrimUrl(baseUrl) + (isSonarr
                ? "/api/v3/queue?page=1&pageSize=200&includeUnknownSeriesItems=true"
                : "/api/v3/queue?page=1&pageSize=200&includeUnknownMovieItems=true");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("X-Api-Key", apiKey);
            using var response = await SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                service.Error = label + " returned HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase + ". Check the URL and API key.";
                return;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            service.Reachable = true;

            if (!doc.RootElement.TryGetProperty("records", out var records)
                || records.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var record in records.EnumerateArray())
            {
                var item = ParseArrRecord(record, label, isSonarr);
                if (item is not null)
                {
                    Categorize(item, result);
                }
            }
        }
        catch (TaskCanceledException)
        {
            service.Error = label + " timed out. Check the URL and that the service is running.";
        }
        catch (HttpRequestException ex)
        {
            service.Error = label + " could not be reached: " + ex.Message;
        }
        catch (JsonException ex)
        {
            service.Error = label + " returned an unexpected response: " + ex.Message;
        }
    }

    private static DownloadItem? ParseArrRecord(JsonElement record, string label, bool isSonarr)
    {
        string title;
        string id;
        if (isSonarr)
        {
            if (!record.TryGetProperty("series", out var series) || series.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var seriesTitle = GetString(series, "title", "Unknown series");
            var episodeTitle = string.Empty;
            var episodeCode = string.Empty;
            if (record.TryGetProperty("episode", out var episode) && episode.ValueKind == JsonValueKind.Object)
            {
                var season = GetInt64(episode, "seasonNumber", 0);
                var episodeNumber = GetInt64(episode, "episodeNumber", 0);
                episodeTitle = GetString(episode, "title");
                episodeCode = "S" + season.ToString("00", CultureInfo.InvariantCulture)
                    + "E" + episodeNumber.ToString("00", CultureInfo.InvariantCulture);
            }

            title = string.IsNullOrEmpty(episodeTitle)
                ? (seriesTitle + " " + episodeCode).Trim()
                : seriesTitle + " " + episodeCode + " — " + episodeTitle;
            id = GetInt64(series, "id", 0).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            if (!record.TryGetProperty("movie", out var movie) || movie.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var movieTitle = GetString(movie, "title", "Unknown movie");
            var year = GetInt64(movie, "year", 0);
            title = year > 0
                ? movieTitle + " (" + year.ToString(CultureInfo.InvariantCulture) + ")"
                : movieTitle;
            id = GetInt64(movie, "id", 0).ToString(CultureInfo.InvariantCulture);
        }

        var status = GetString(record, "status").ToLowerInvariant();
        var size = GetInt64(record, "size");
        var sizeLeft = GetInt64(record, "sizeleft");
        var progress = size > 0 ? Math.Round((double)(size - sizeLeft) * 100 / size, 1) : 0;

        long? etaSeconds = null;
        var timeLeft = GetString(record, "timeleft");
        if (TimeSpan.TryParse(timeLeft, CultureInfo.InvariantCulture, out var span) && span > TimeSpan.Zero)
        {
            etaSeconds = (long)span.TotalSeconds;
        }
        else
        {
            var etaText = GetString(record, "estimatedCompletionTime");
            if (DateTimeOffset.TryParse(etaText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var eta))
            {
                var remaining = eta - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero)
                {
                    etaSeconds = (long)remaining.TotalSeconds;
                }
            }
        }

        // Collect any error/warning messages Sonarr/Radarr attached to the item.
        string? error = null;
        if (record.TryGetProperty("statusMessages", out var messages) && messages.ValueKind == JsonValueKind.Array)
        {
            var parts = new List<string>();
            foreach (var message in messages.EnumerateArray())
            {
                if (message.TryGetProperty("messages", out var inner) && inner.ValueKind == JsonValueKind.Array)
                {
                    foreach (var innerMessage in inner.EnumerateArray())
                    {
                        if (innerMessage.ValueKind == JsonValueKind.String)
                        {
                            parts.Add(innerMessage.GetString() ?? string.Empty);
                        }
                    }
                }
            }

            if (parts.Count > 0)
            {
                error = string.Join("; ", parts);
            }
        }

        var item = new DownloadItem
        {
            Source = label,
            Id = id,
            Title = title.Trim(),
            ProgressPercent = progress,
            SizeBytes = size,
            SizeLeftBytes = sizeLeft,
            EtaSeconds = etaSeconds,
            ErrorMessage = error,
            CanRetry = true
        };

        switch (status)
        {
            case "completed":
                item.Status = "Completed";
                item.ProgressPercent = 100;
                break;
            case "failed":
                item.Status = "Failed";
                item.IsFailed = true;
                break;
            case "warning":
            case "delay":
                item.Status = "Stuck";
                item.IsStuck = true;
                break;
            case "paused":
                item.Status = "Paused";
                break;
            case "queued":
                item.Status = "Queued";
                break;
            default:
                item.Status = "Downloading";
                break;
        }

        // An item carrying error messages that is not already failed/completed is stuck.
        if (error is not null && !item.IsFailed && item.Status != "Completed")
        {
            item.Status = "Stuck";
            item.IsStuck = true;
        }

        return item;
    }

    private async Task FetchQBittorrentAsync(PluginConfiguration config, QueueStatus result, CancellationToken cancellationToken)
    {
        var service = new ServiceStatus { Name = "qBittorrent" };
        result.Services.Add(service);

        if (string.IsNullOrWhiteSpace(config.QBittorrentUrl)
            || string.IsNullOrWhiteSpace(config.QBittorrentUsername))
        {
            service.Configured = false;
            service.Error = "Not configured — set the URL, username and password in the plugin settings.";
            return;
        }

        service.Configured = true;
        try
        {
            var (client, loginError) = await LoginQBittorrentAsync(config, cancellationToken).ConfigureAwait(false);
            if (client is null)
            {
                service.Error = loginError;
                return;
            }

            service.Reachable = true;
            using (client)
            {
                try
                {
                    using var response = await client.GetAsync("/api/v2/torrents/info", cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        service.Error = "qBittorrent returned HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase + ".";
                        return;
                    }

                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                    if (doc.RootElement.ValueKind != JsonValueKind.Array)
                    {
                        return;
                    }

                    foreach (var torrent in doc.RootElement.EnumerateArray())
                    {
                        var item = ParseTorrent(torrent);
                        if (item is not null)
                        {
                            Categorize(item, result);
                        }
                    }
                }
                finally
                {
                    await LogoutQBittorrentAsync(client, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (TaskCanceledException)
        {
            service.Error = "qBittorrent timed out. Check the URL and that the service is running.";
        }
        catch (HttpRequestException ex)
        {
            service.Error = "qBittorrent could not be reached: " + ex.Message;
        }
        catch (UriFormatException ex)
        {
            service.Error = "qBittorrent URL is not valid: " + ex.Message;
        }
        catch (JsonException ex)
        {
            service.Error = "qBittorrent returned an unexpected response: " + ex.Message;
        }
    }

    private static DownloadItem? ParseTorrent(JsonElement torrent)
    {
        var name = GetString(torrent, "name");
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        var state = GetString(torrent, "state").ToLowerInvariant();
        var progress = GetDouble(torrent, "progress") * 100;
        var eta = GetInt64(torrent, "eta", -1);

        var item = new DownloadItem
        {
            Source = "qBittorrent",
            Id = GetString(torrent, "hash"),
            Title = name,
            ProgressPercent = Math.Round(progress, 1),
            DownloadSpeedBytes = GetInt64(torrent, "dlspeed"),
            // qBittorrent uses 8640000s for "unknown" ETA.
            EtaSeconds = eta is > 0 and < 8640000 ? eta : null,
            SizeBytes = GetInt64(torrent, "size"),
            SizeLeftBytes = GetInt64(torrent, "amount_left"),
            CanRetry = true
        };

        switch (state)
        {
            case "error":
            case "missingfiles":
                item.Status = "Failed";
                item.IsFailed = true;
                item.ErrorMessage = state == "missingfiles"
                    ? "Files missing — the downloaded data is gone."
                    : "qBittorrent reports an error for this torrent.";
                break;
            case "stalleddl":
                item.Status = "Stuck";
                item.IsStuck = true;
                item.ErrorMessage = "Stalled — no peers are sending data.";
                break;
            case "uploading":
            case "stalledup":
            case "pausedup":
            case "checkingup":
            case "forcedup":
                item.Status = "Completed";
                item.ProgressPercent = 100;
                break;
            case "pauseddl":
                item.Status = "Paused";
                break;
            case "queueddl":
                item.Status = "Queued";
                break;
            case "checkingdl":
            case "metadl":
                item.Status = "Checking";
                break;
            default:
                item.Status = "Downloading";
                break;
        }

        return item;
    }

    /// <summary>
    /// Logs in to the qBittorrent Web API. Returns the authenticated client,
    /// or null + an error message when login fails. The caller owns the client.
    /// </summary>
    private static async Task<(HttpClient? Client, string? Error)> LoginQBittorrentAsync(
        PluginConfiguration config,
        CancellationToken cancellationToken)
    {
        var handler = new HttpClientHandler { CookieContainer = new CookieContainer() };
        var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(TrimUrl(config.QBittorrentUrl)),
            Timeout = TimeSpan.FromSeconds(20)
        };

        try
        {
            using var loginContent = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = config.QBittorrentUsername,
                ["password"] = config.QBittorrentPassword
            });
            using var loginResponse = await client.PostAsync("/api/v2/auth/login", loginContent, cancellationToken).ConfigureAwait(false);
            var loginBody = await loginResponse.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!loginResponse.IsSuccessStatusCode || !string.Equals(loginBody.Trim(), "Ok.", StringComparison.Ordinal))
            {
                client.Dispose();
                return (null, "qBittorrent login failed (" + (int)loginResponse.StatusCode + "). Check the URL, username and password, and that the Web UI is enabled.");
            }

            return (client, null);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static async Task LogoutQBittorrentAsync(HttpClient client, CancellationToken cancellationToken)
    {
        try
        {
            using var logoutResponse = await client.PostAsync("/api/v2/auth/logout", null, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // Logout is best-effort; the session cookie expires on its own.
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Same — ignore logout failures.
        }
    }

    private async Task<RetryOutcome> RetrySonarrSearchAsync(PluginConfiguration config, string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.SonarrUrl) || string.IsNullOrWhiteSpace(config.SonarrApiKey))
        {
            return new RetryOutcome(false, "Sonarr is not configured in the plugin settings.");
        }

        if (!int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seriesId))
        {
            return new RetryOutcome(false, "Invalid Sonarr series id '" + id + "'.");
        }

        try
        {
            var body = JsonSerializer.Serialize(new { name = "SeriesSearch", seriesId });
            using var request = new HttpRequestMessage(HttpMethod.Post, TrimUrl(config.SonarrUrl) + "/api/v3/command");
            request.Headers.Add("X-Api-Key", config.SonarrApiKey);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new RetryOutcome(false, "Sonarr returned HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase + ".");
            }

            return new RetryOutcome(true, "Sonarr search started for series " + seriesId + ".");
        }
        catch (TaskCanceledException)
        {
            return new RetryOutcome(false, "Sonarr timed out.");
        }
        catch (HttpRequestException ex)
        {
            return new RetryOutcome(false, "Sonarr could not be reached: " + ex.Message);
        }
    }

    private async Task<RetryOutcome> RetryRadarrSearchAsync(PluginConfiguration config, string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.RadarrUrl) || string.IsNullOrWhiteSpace(config.RadarrApiKey))
        {
            return new RetryOutcome(false, "Radarr is not configured in the plugin settings.");
        }

        if (!int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var movieId))
        {
            return new RetryOutcome(false, "Invalid Radarr movie id '" + id + "'.");
        }

        try
        {
            var body = JsonSerializer.Serialize(new { name = "MoviesSearch", movieIds = new[] { movieId } });
            using var request = new HttpRequestMessage(HttpMethod.Post, TrimUrl(config.RadarrUrl) + "/api/v3/command");
            request.Headers.Add("X-Api-Key", config.RadarrApiKey);
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await SharedClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new RetryOutcome(false, "Radarr returned HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase + ".");
            }

            return new RetryOutcome(true, "Radarr search started for movie " + movieId + ".");
        }
        catch (TaskCanceledException)
        {
            return new RetryOutcome(false, "Radarr timed out.");
        }
        catch (HttpRequestException ex)
        {
            return new RetryOutcome(false, "Radarr could not be reached: " + ex.Message);
        }
    }

    private async Task<RetryOutcome> RetryQBittorrentAsync(PluginConfiguration config, string hash, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(config.QBittorrentUrl) || string.IsNullOrWhiteSpace(config.QBittorrentUsername))
        {
            return new RetryOutcome(false, "qBittorrent is not configured in the plugin settings.");
        }

        if (string.IsNullOrWhiteSpace(hash))
        {
            return new RetryOutcome(false, "Missing torrent hash.");
        }

        try
        {
            var (client, loginError) = await LoginQBittorrentAsync(config, cancellationToken).ConfigureAwait(false);
            if (client is null)
            {
                return new RetryOutcome(false, loginError ?? "qBittorrent login failed.");
            }

            using (client)
            {
                try
                {
                    using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["hashes"] = hash
                    });
                    using var response = await client.PostAsync("/api/v2/torrents/reannounce", content, cancellationToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                    {
                        return new RetryOutcome(false, "qBittorrent returned HTTP " + (int)response.StatusCode + " " + response.ReasonPhrase + ".");
                    }

                    return new RetryOutcome(true, "Reannounced torrent — qBittorrent is asking the trackers for peers again.");
                }
                finally
                {
                    await LogoutQBittorrentAsync(client, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (TaskCanceledException)
        {
            return new RetryOutcome(false, "qBittorrent timed out.");
        }
        catch (HttpRequestException ex)
        {
            return new RetryOutcome(false, "qBittorrent could not be reached: " + ex.Message);
        }
        catch (UriFormatException ex)
        {
            return new RetryOutcome(false, "qBittorrent URL is not valid: " + ex.Message);
        }
    }
}
