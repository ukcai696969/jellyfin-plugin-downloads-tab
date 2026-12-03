# Downloads Tab — Jellyfin plugin

Admin-only Downloads tab for Jellyfin (solo user — Cai only). One page
(**Dashboard → Plugins → Downloads Tab**) showing:

- **Downloading** — the Sonarr and Radarr queues plus qBittorrent torrents,
  with progress %, download speed and ETA (speed/ETA come from qBittorrent;
  Sonarr/Radarr items show progress % and ETA from their queue).
- **Stuck / failed** — items Sonarr/Radarr flagged `warning` / `delay` /
  `failed`, items carrying error messages, and qBittorrent torrents that are
  stalled or in error. Each has a **Retry search** button.
- **Ready to watch** — items Sonarr/Radarr report as `completed`
  (imported), plus torrents qBittorrent reports as fully downloaded.

No request system, no multi-user features. Every API endpoint requires a
Jellyfin administrator.

## Requirements

- Jellyfin server **12.x** (built against Jellyfin 12.4.0, .NET 10).
  It will show as "Not Supported" on Jellyfin 10.11 or older — those need a
  separate build against the 10.11 packages.
- Sonarr and/or Radarr and qBittorrent reachable from the Jellyfin server
  (any of the three can be left unconfigured — the others still show).

## Build

```sh
dotnet build -c Release
```

The DLL lands in
`Jellyfin.Plugin.DownloadsTab/bin/Release/net10.0/Jellyfin.Plugin.DownloadsTab.dll`.

## Install

1. On the Jellyfin server, create the folder
   `<jellyfin-config>/plugins/DownloadsTab_1.0.0.0/` (next to the other plugin
   folders). In Docker this is usually `/config/plugins/DownloadsTab_1.0.0.0/`.
   The folder name must include the version (`_1.0.0.0`); that is the layout
   Jellyfin's plugin loader expects.
2. Copy `Jellyfin.Plugin.DownloadsTab.dll` **and** `meta.json` into it.
3. Restart Jellyfin.
4. Open **Dashboard → Plugins → Downloads Tab**.

## Settings Cai needs to fill in

On the plugin page itself (same page as the queue). Nothing is hardcoded;
the defaults below are placeholders only.

| Setting | Where to find it |
|---|---|
| Sonarr URL | Base URL of Sonarr, e.g. `http://192.168.1.10:8989` (no trailing slash) |
| Sonarr API key | Sonarr → Settings → General → Security → API Key |
| Radarr URL | Base URL of Radarr, e.g. `http://192.168.1.10:7878` (no trailing slash) |
| Radarr API key | Radarr → Settings → General → Security → API Key |
| qBittorrent URL | Base URL of the qBittorrent Web UI, e.g. `http://192.168.1.10:8080` (no trailing slash) |
| qBittorrent username | Web UI username (qBittorrent → Options → Web UI) |
| qBittorrent password | Web UI password. **Note:** Jellyfin stores plugin settings as plain XML, so this is stored unencrypted in the plugin config file — same as any other Jellyfin plugin setting. Local network only. |

If a service is left blank, its section shows "Not configured" and the
other services still load. If a service is down or the key/login is wrong,
its section shows the error instead of breaking the whole page.

## What Retry search does

- **Sonarr item** → `POST /api/v3/command { "name": "SeriesSearch", "seriesId": … }`
- **Radarr item** → `POST /api/v3/command { "name": "MoviesSearch", "movieIds": […] }`
- **qBittorrent torrent** → `POST /api/v2/torrents/reannounce` (asks the
  trackers for peers again — it does not re-search indexers; for a torrent
  that needs a new search, retry it from Sonarr/Radarr instead).

## API (admin only)

- `GET /Plugins/DownloadsTab/Status` → combined queue status as JSON
  (`Services[]`, `Downloading[]`, `StuckOrFailed[]`, `ReadyToWatch[]`).
- `POST /Plugins/DownloadsTab/RetrySearch`
  `{ "source": "Sonarr|Radarr|qBittorrent", "id": "<series/movie id or torrent hash>" }`.

## Project layout

```
build.yaml                          # repo-manifest metadata (jprm / jellyfin-plugin-manifest)
meta.json                           # plugin metadata; Jellyfin regenerates this on load
Jellyfin.Plugin.DownloadsTab.sln
Jellyfin.Plugin.DownloadsTab/
  Jellyfin.Plugin.DownloadsTab.csproj   # net10.0, Jellyfin.Controller/Model 12.4.0
  Plugin.cs                             # BasePlugin + IHasWebPages, GUID b8a20851-a527-4468-97ce-0274921851c6
  PluginServiceRegistrator.cs           # registers DownloadsService
  Configuration/
    PluginConfiguration.cs              # settings (URLs, API keys, qBittorrent login)
    downloadsTab.html                   # embedded admin page (settings + queue)
  Api/
    DownloadsTabController.cs           # GET Status / POST RetrySearch (admin only)
  Services/
    DownloadsService.cs                 # Sonarr/Radarr/qBittorrent clients + merge logic
  Models/
    QueueModels.cs                      # DownloadItem / ServiceStatus / QueueStatus / RetryOutcome
```

## Limitations (honest)

- **Compile-checked only, not live-tested against a Jellyfin server.**
  `dotnet build` passes; nobody has installed the DLL on a real Jellyfin
  12.x server yet, pointed it at real Sonarr/Radarr/qBittorrent, or clicked
  Retry. The `RequiresElevation` policy name, the config-page JavaScript
  (`ApiClient.getPluginConfiguration` / `ApiClient.ajax`), and the
  Sonarr/Radarr/qBittorrent response shapes are all per the documented APIs
  but unverified at runtime.
- **Stuck detection is heuristic.** A download that is slowly progressing
  looks the same as a stalled one in a single snapshot — only explicit
  signals are used (Sonarr/Radarr `warning`/`delay`/`failed` or error
  messages; qBittorrent `stalledDL`/`error`/`missingFiles`).
- **First page of the queue only** (200 items per service) — fine for solo
  use, but a huge queue would be truncated.
- **No auto-refresh.** Hit Refresh on the page; the status is fetched on
  demand each time.
- **Sonarr/Radarr queue items have no speed** — their API doesn't expose
  one, so speed is only shown for qBittorrent torrents.
- **qBittorrent password is stored in plain text** in Jellyfin's plugin
  config XML (see Settings note above).
- **"Ready to watch" is approximate.** Sonarr/Radarr `completed` means
  imported; a finished qBittorrent torrent means downloaded, not
  necessarily imported yet.
