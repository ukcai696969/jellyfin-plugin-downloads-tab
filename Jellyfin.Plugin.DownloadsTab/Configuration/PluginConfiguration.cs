using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.DownloadsTab.Configuration;

/// <summary>
/// Plugin settings. All connection details live here — nothing is hardcoded.
/// Fill these in on the plugin's config page (Dashboard &gt; Plugins &gt; Downloads Tab).
/// Placeholder defaults only; no real server address, key or password is stored here.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the Sonarr base URL, e.g. http://192.168.1.10:8989 (no trailing slash).
    /// </summary>
    public string SonarrUrl { get; set; } = "http://localhost:8989";

    /// <summary>
    /// Gets or sets the Sonarr API key (Sonarr &gt; Settings &gt; General &gt; Security &gt; API Key).
    /// </summary>
    public string SonarrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Radarr base URL, e.g. http://192.168.1.10:7878 (no trailing slash).
    /// </summary>
    public string RadarrUrl { get; set; } = "http://localhost:7878";

    /// <summary>
    /// Gets or sets the Radarr API key (Radarr &gt; Settings &gt; General &gt; Security &gt; API Key).
    /// </summary>
    public string RadarrApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the qBittorrent Web UI base URL, e.g. http://192.168.1.10:8080 (no trailing slash).
    /// </summary>
    public string QBittorrentUrl { get; set; } = "http://localhost:8080";

    /// <summary>
    /// Gets or sets the qBittorrent Web UI username.
    /// </summary>
    public string QBittorrentUsername { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the qBittorrent Web UI password.
    /// Note: Jellyfin stores plugin configuration as plain XML, so this is
    /// stored unencrypted in the plugin's config file, like any other
    /// Jellyfin plugin setting. Only use it on a trusted local network.
    /// </summary>
    public string QBittorrentPassword { get; set; } = string.Empty;
}
