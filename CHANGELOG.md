# Changelog

All notable changes to this project are documented here. Versions follow Jellyfin's four-part scheme.

## 1.0.0.0 — first public release

Shares a Jellyfin server's upload bandwidth between remote viewers: each remote stream gets a maximum
bitrate based on its device type and how much upload is still free. Local playback is never touched.

- **Modes:** Off, Observe only (dry run: decisions are recorded and shown as "would cap", never applied)
  and Enforce. After a fresh install nothing is capped until the upload bandwidth is entered.
- **Per-device maximum and minimum** for TVs, tablets, phones and browsers, with Conservative /
  Balanced / Quality presets and a suggestion based on the entered upload.
- **Reserve** a percentage of the upload for other household traffic (default 15%).
- **Live status view** on the plugin page: upload in use against the shareable budget, peak usage seen,
  live remote streams (cap vs. actual bitrate, "app may ignore server limits", possible buffering),
  recent decisions with plain-language reasons, preemptions, and LAN/remote request counts.
- **Respects Jellyfin's own limits:** grants never exceed the server-wide or per-user remote bitrate
  limits, and remote detection uses Jellyfin's LAN networks and Known proxies.
- **Warnings** for invalid or risky settings, internal errors (playback always continues), and a reverse
  proxy that sends `X-Forwarded-For` but isn't in Jellyfin's *Known proxies*.
- **Optional:** per-user priority, preemption of lower-priority streams, a transcode-slot ceiling, and a
  local diagnostics log (off by default, 14-day retention).
- Settings and input validation, both in the page and on the server.
- Builds against the official `Jellyfin.Controller` / `Jellyfin.Model` 12.0.0 packages.
