# Adaptive Bitrate for Jellyfin

Share your server's upload fairly between people watching **from outside your home network**.

Each remote stream gets a maximum quality based on its **device type** (TV, tablet, phone, web browser)
and on **how much of your upload is still free** when it starts. A TV gets great quality when nobody
else is watching; when three friends start watching at once, nobody starves the others. Playback on
your local network is never touched.

> Requires **Jellyfin 12.0** or newer.

---

## What it does

- **Per-device caps.** A phone doesn't need 25 Mbps. You set a maximum and a guaranteed minimum for
  each device type.
- **Live upload headroom.** When a remote stream starts, the plugin looks at what the other remote
  streams are already using and gives the new one what fits, never below its minimum.
- **Observe-only mode.** See exactly what it *would* cap before you turn enforcement on.
- **Live status view** on the plugin page: upload in use, every remote stream with its cap and its
  real bitrate, recent decisions in plain language, and warnings when something needs your attention.
- **Respects Jellyfin's own settings.** "Remote" means outside the LAN networks you configured in
  Jellyfin. Jellyfin's server-wide and per-user *Internet streaming bitrate limits* still apply. The
  plugin only ever lowers quality, so it can't push a viewer above those limits.
- **Optional extras (off by default):** viewer priorities with *preemption*, where a lower-priority
  stream is stopped to make room for a higher-priority one, and a local diagnostics log.

## What it doesn't do (please read)

- **It relies on the app cooperating.** The plugin adjusts the bitrate limit the app sends when
  playback starts, and Jellyfin's official apps follow it. Some third-party players (for example
  **Infuse**) choose their own quality and ignore server limits. Set quality in those apps
  directly. The status view flags streams that run clearly above their cap ("app may ignore server
  limits").
- **It acts when playback starts, not continuously.** A stream that's already playing keeps its cap
  until the viewer seeks, pauses and resumes, or starts the next episode. Jellyfin offers no way to
  lower a running transcode without interrupting it. Preemption is the only exception, and it does
  interrupt.
- **It can't raise quality.** If an app is set to 4 Mbps, it gets at most 4 Mbps.
- **It doesn't shape traffic.** It sets Jellyfin's quality decisions. It's not a network QoS tool.

## Install

1. In Jellyfin go to **Dashboard → Plugins → Repositories** (or **Catalog → ⚙**) and add:
   - Name: `Adaptive Bitrate`
   - URL: `https://raw.githubusercontent.com/adiberk/jellyfin-plugin-adaptive-bitrate/manifest/manifest.json`
2. Open **Catalog**, find **Adaptive Bitrate** (category *General*) and install it.
3. Restart Jellyfin.
4. Open **Dashboard → Plugins → Adaptive Bitrate** (also linked in the dashboard menu).

Manual install: download the zip from the
[releases page](https://github.com/adiberk/jellyfin-plugin-adaptive-bitrate/releases), extract it into
`<jellyfin config>/plugins/Adaptive Bitrate_1.0.0.0/` and restart Jellyfin.

## Set up in two minutes

After installing, **nothing is capped** until you enter your upload bandwidth. The status view shows
*Setup needed*, and "Recent decisions" lists what would happen.

1. **Upload bandwidth (Mbps).** Run any internet speed test from a device on the same network as
   the server and enter the **upload** figure, or your plan's upload speed if that's lower. The page
   also shows the highest remote streaming it has seen since the server started; your upload is at
   least that.
2. **Keep free for other traffic (%).** This share is never handed out, so video calls, backups and
   browsing at home keep working. 15% suits most homes.
3. **Mode.** Not sure yet? Pick **Observe only (dry run)**, watch "Recent decisions" for a few days,
   then switch to **Enforce caps**.
4. **Quality per device type.** Click the preset the page highlights for your upload, then
   fine-tune if you like:

| Preset | Suits uploads of | TV max / min | Tablet | Phone | Web | Keep free |
|---|---|---|---|---|---|---|
| Conservative | up to ~15 Mbps | 8 / 3 | 5 / 2 | 3 / 1 | 5 / 1.5 | 20% |
| **Balanced** (default) | 15–40 Mbps | 15 / 4 | 8 / 3 | 5 / 1.5 | 8 / 2 | 15% |
| Quality | 40 Mbps or more | 25 / 6 | 12 / 4 | 8 / 2 | 15 / 3 | 10% |

All values are in Mbps.

### How a cap is chosen

```
shareable = upload × (100% − keep free %)
free      = shareable − Σ(current bitrate of the other remote streams)
cap       = clamp(free, device minimum, device maximum)
cap       = min(cap, Jellyfin's remote limit for this user/server, what the app asked for)
```

The status view shows the reason for each decision: *device maximum*, *limited by remaining
upload*, *upload full, given the minimum*, or *Jellyfin's own remote bitrate limit*.

### How headroom is measured

"Used" is the sum of the current bitrate of every other **remote** stream that is playing video:

- a transcoding stream counts at its transcode bitrate;
- a direct-play or direct-stream counts at the source file's video bitrate.

This is a deliberately conservative estimate based on what Jellyfin reports. It doesn't measure
real network throughput, and it doesn't see other traffic in your home. That's what the "keep free"
reserve is for.

## Settings reference

**Main settings**

| Setting | Default | Meaning |
|---|---|---|
| Enable Adaptive Bitrate | on | Off = every request passes through untouched. |
| Upload bandwidth | 0 (not set) | Your connection's upload. Nothing is enforced while it's 0. |
| Keep free for other traffic | 15% | Share of the upload never given to remote streams (0–90%). |
| Mode | Enforce caps | *Observe only* records decisions without applying them. |
| Maximum / minimum per device type | Balanced preset | Best quality when upload is free / guaranteed quality when it's busy. A minimum above its maximum is treated as the maximum. |

**Advanced settings**

| Setting | Default | Meaning |
|---|---|---|
| Give unrecognised apps the web-browser limits | on | Off = unrecognised apps have no per-device maximum. |
| Force over-budget videos to transcode when upload is full | on | Stops a cooperating app from direct-playing a file larger than its share. Costs CPU/GPU. |
| Stop forcing transcodes above this many | 5 | Protects your CPU/GPU. 0 = no limit. |
| Default priority / per-user priority | 0 / everyone default | Only used by preemption. |
| Enable preemption | **off** | Stops a lower-priority viewer's stream when the upload is full and a higher-priority viewer starts. Use as a last resort. |
| Required priority difference | 1 | How much higher the newcomer's priority must be. |
| Preemption cooldown | 300 s | Don't stop the same device again within this window. |
| Keep a local diagnostics log | **off** | See *Privacy*. |
| Keep log files for | 14 days | 0 = forever. |
| Check actual bitrate after | 10 s | When to compare a stream's real bitrate with its cap (for the log). |

### Device types

The type comes from the app name and device name the client reports:

| Type | Recognised by (case-insensitive) |
|---|---|
| TV | Android TV, Apple TV / tvOS, Fire TV, Google TV, Chromecast, Roku, Kodi, Tizen, webOS, Shield, Xbox, PlayStation, "TV", LG |
| Tablet | iPad, "tablet" |
| Phone | iPhone, iOS, Jellyfin Android, Findroid, Streamyfin, "mobile" |
| Web | Jellyfin Web, Chrome, Firefox, Edge, Safari, Opera |
| Unrecognised | anything else (gets the web limits by default) |

## Privacy

- **Nothing leaves your server.** The plugin makes no outbound connections.
- The live status view keeps the last 100 decisions in memory only, and is visible to administrators
  only (`GET /AdaptiveBitrate/Stats` requires an admin token).
- The **diagnostics log** is **off by default**. When enabled, it writes daily JSON-lines files to
  `<jellyfin config>/data/adaptive-bitrate/events-YYYY-MM-DD.jsonl`. They contain user names, device
  ids, device types and bitrates (no IP addresses), and are deleted after the retention period
  (14 days by default). Summarise them with [`tools/analyze.py`](tools/README.md).
- The plugin logs one line per decision to the normal Jellyfin log at *Information* level.

## Safety

- **Fail-safe.** If anything goes wrong while evaluating a request, the request continues to
  Jellyfin unchanged and playback works as if the plugin weren't installed. The status view shows
  an error banner with the count and the last message.
- **Invalid settings are clamped** at runtime (for example a minimum above its maximum) and listed
  on the status view.
- Local playback is never modified. Only `GET`/`POST /Items/{id}/PlaybackInfo` requests are
  examined.

## Troubleshooting

**Remote viewers aren't being capped / "0 remote requests".**
Jellyfin thinks they're local. The usual cause is a reverse proxy (nginx, Caddy, Traefik,
Cloudflare Tunnel…) on your LAN: every request then comes from the proxy's LAN address. Add the
proxy's IP to **Dashboard → Networking → Known proxies**. The plugin shows a *Reverse proxy not
trusted* banner when it detects this. Also check **LAN networks** on the same page.

**Status says "Setup needed".** Enter your upload bandwidth.

**A stream runs above its cap ("app may ignore server limits").** The app isn't following the
server's limit (common with Infuse and some other third-party players). Lower the quality in the app.

**The cap is lower than I expected.** Look at the decision's reason. *Jellyfin's own remote bitrate
limit* means the server-wide limit (Dashboard → Playback → Streaming) or the user's limit (Users →
user → *Internet streaming bitrate limit*) is lower. *The app asked for this or less* means the
app's own quality setting is lower.

**The settings page looks old after an update.** Browsers cache plugin pages. Hard-refresh
(Ctrl/Cmd + Shift + R) or clear the site data.

**Something else.** Search the Jellyfin log for `AdaptiveBitrate`. Every decision and every
swallowed error is logged there.

## FAQ

**Should I set Jellyfin's server-wide remote bitrate limit to 0?**
You don't have to. The plugin respects it. If it's lower than your per-device maximums it simply
wins.

**Does it work with Live TV?** Live TV channels are negotiated through the same PlaybackInfo request, so they are capped the same way.

**Does it affect music?** It caps the request like any other, but music bitrates are far below
typical device minimums, so in practice it changes nothing. Music doesn't count toward "used".

**What does preemption actually do?** It sends a *Stop* command to the lower-priority session. That
viewer's player halts. When they press play again they start at the then-available (lower) cap.
It's limited to one stop per device per cooldown and never targets someone with equal or higher
priority.

**Will it fight with other bandwidth plugins?** It only lowers PlaybackInfo bitrate fields. Another
plugin that also lowers them combines fine (the lowest wins).

## Uninstall

**Dashboard → Plugins → Adaptive Bitrate → Uninstall**, then restart Jellyfin. To remove all traces,
delete `<jellyfin config>/plugins/configurations/Jellyfin.Plugin.AdaptiveBitrate.xml` and the
`<jellyfin config>/data/adaptive-bitrate/` folder (only present if the diagnostics log was enabled).

## Building from source

```sh
dotnet build Jellyfin.Plugin.AdaptiveBitrate.slnx -c Release   # warnings are errors
dotnet test  Jellyfin.Plugin.AdaptiveBitrate.slnx -c Release
```

The plugin builds against the official `Jellyfin.Controller` / `Jellyfin.Model` 12.0.0 NuGet packages
and .NET 10. Output: `src/Jellyfin.Plugin.AdaptiveBitrate/bin/Release/net10.0/Jellyfin.Plugin.AdaptiveBitrate.dll`.
Releases are built by `.github/workflows/release.yaml` when a `v<version>` tag is pushed. That workflow
also updates `manifest.json` on the `manifest` branch.

Design history: [`docs/`](docs/).

## License

GPL-3.0-or-later. See [LICENSE](LICENSE). Jellyfin plugins link against GPL-licensed Jellyfin server
libraries.
