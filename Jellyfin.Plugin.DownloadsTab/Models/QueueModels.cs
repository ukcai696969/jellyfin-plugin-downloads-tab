using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.DownloadsTab.Models;

/// <summary>
/// One download: an in-progress, stuck, failed or finished item from
/// Sonarr, Radarr or qBittorrent.
/// </summary>
public sealed class DownloadItem
{
    /// <summary>Gets or sets where this item came from: Sonarr, Radarr or qBittorrent.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the id used for retry: Sonarr series id, Radarr movie id,
    /// or qBittorrent torrent hash.
    /// </summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display title (series + episode, movie + year, or torrent name).</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the display status: Downloading, Queued, Paused, Checking, Stuck, Failed, Completed.</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Gets or sets the download progress in percent (0-100).</summary>
    public double ProgressPercent { get; set; }

    /// <summary>Gets or sets the current download speed in bytes per second (qBittorrent only; 0 otherwise).</summary>
    public long DownloadSpeedBytes { get; set; }

    /// <summary>Gets or sets the estimated seconds until the download finishes, if known.</summary>
    public long? EtaSeconds { get; set; }

    /// <summary>Gets or sets the total size in bytes, if known.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Gets or sets the remaining bytes, if known.</summary>
    public long SizeLeftBytes { get; set; }

    /// <summary>Gets or sets the error/warning message attached to the item, if any.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Gets or sets a value indicating whether the item looks stuck (warning/delay/stalled).</summary>
    public bool IsStuck { get; set; }

    /// <summary>Gets or sets a value indicating whether the item failed.</summary>
    public bool IsFailed { get; set; }

    /// <summary>Gets or sets a value indicating whether the retry-search action is available for this item.</summary>
    public bool CanRetry { get; set; }
}

/// <summary>Reachability of one upstream service (Sonarr, Radarr, qBittorrent).</summary>
public sealed class ServiceStatus
{
    /// <summary>Gets or sets the service name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether a URL (and API key / login) is configured.</summary>
    public bool Configured { get; set; }

    /// <summary>Gets or sets a value indicating whether the service answered the last check.</summary>
    public bool Reachable { get; set; }

    /// <summary>Gets or sets the error message when the service is not reachable, if any.</summary>
    public string? Error { get; set; }
}

/// <summary>Combined queue status returned by GET Plugins/DownloadsTab/Status.</summary>
public sealed class QueueStatus
{
    /// <summary>Gets or sets when this snapshot was generated (UTC).</summary>
    public DateTime GeneratedAtUtc { get; set; }

    /// <summary>Gets or sets the per-service reachability.</summary>
    public List<ServiceStatus> Services { get; set; } = new();

    /// <summary>Gets or sets items currently downloading (or queued/paused/checking).</summary>
    public List<DownloadItem> Downloading { get; set; } = new();

    /// <summary>Gets or sets items that look stuck or failed.</summary>
    public List<DownloadItem> StuckOrFailed { get; set; } = new();

    /// <summary>Gets or sets items that finished downloading / were imported and are ready to watch.</summary>
    public List<DownloadItem> ReadyToWatch { get; set; } = new();
}

/// <summary>Result of a retry-search request.</summary>
/// <param name="Success">Whether the retry was accepted by the upstream service.</param>
/// <param name="Message">Human-readable outcome.</param>
public sealed record RetryOutcome(bool Success, string Message);
