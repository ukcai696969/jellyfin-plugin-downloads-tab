using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.DownloadsTab.Models;
using Jellyfin.Plugin.DownloadsTab.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.DownloadsTab.Api;

/// <summary>
/// Admin-only API for the Downloads tab. All endpoints require an
/// administrator (RequiresElevation policy) — this is a solo-admin plugin,
/// there is no per-user or request-system surface here.
/// </summary>
[ApiController]
[Route("Plugins/DownloadsTab")]
[Authorize(Policy = "RequiresElevation")]
public class DownloadsTabController : ControllerBase
{
    private readonly DownloadsService _downloadsService;

    /// <summary>
    /// Initializes a new instance of the <see cref="DownloadsTabController"/> class.
    /// </summary>
    public DownloadsTabController(DownloadsService downloadsService)
    {
        _downloadsService = downloadsService;
    }

    /// <summary>
    /// Combined queue status from Sonarr, Radarr and qBittorrent:
    /// downloading, stuck/failed, and ready-to-watch items.
    /// </summary>
    [HttpGet("Status")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<QueueStatus>> GetStatus(CancellationToken cancellationToken)
    {
        var status = await _downloadsService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        return Ok(status);
    }

    /// <summary>
    /// Retries a stuck/failed item: a new search in Sonarr (series) or
    /// Radarr (movie), or a reannounce for a qBittorrent torrent.
    /// Body: { "source": "Sonarr|Radarr|qBittorrent", "id": "&lt;series/movie id or torrent hash&gt;" }.
    /// </summary>
    [HttpPost("RetrySearch")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<RetryOutcome>> RetrySearch([FromBody] RetryRequest request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Source) || string.IsNullOrWhiteSpace(request.Id))
        {
            return BadRequest(new RetryOutcome(false, "Source and Id are required."));
        }

        var outcome = await _downloadsService.RetrySearchAsync(request.Source, request.Id, cancellationToken).ConfigureAwait(false);
        return outcome.Success ? Ok(outcome) : BadRequest(outcome);
    }
}

/// <summary>Retry-search request body.</summary>
public sealed class RetryRequest
{
    /// <summary>Gets or sets the source: Sonarr, Radarr or qBittorrent.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>Gets or sets the item id: Sonarr series id, Radarr movie id, or torrent hash.</summary>
    public string Id { get; set; } = string.Empty;
}
