> **Historical design notes.** These specs record how the plugin evolved (v1 → v3, released as 1.x).
> Paths, numbers and deployment steps refer to the original development server and are illustrative only.
> For current behaviour see the README.

# Adaptive Bitrate — v2 Spec (allocation policy + live stats dashboard)

**Audience:** engineer/AI extending the working **v1** plugin (Jellyfin 12.0.0).
**Status of v1:** deployed and verified — per-device caps + headroom, config page works, live-tested with 3 concurrent clients. A known-good baseline is snapshotted at
a local backup folder (deployed DLL + source).
**Do NOT rewrite v1 from scratch.** This is an incremental change on top of it.

Two features:
- **Part A** — smarter bitrate allocation (perceptual ceilings + floor + priority + conservative admission).
- **Part B** — a live stats dashboard inside the plugin's config page.

---

## 0. Hard constraints (do not fight these — they are settled)
- The server can cap a stream **down only, at negotiation time** (PlaybackInfo on stream start / seek / episode change / pause-resume). It **cannot** shrink an already-playing transcode without disrupting it, and **cannot** force a client above what it requests. **No live preemption. Do not attempt it in v2.**
- Effective bitrate = `min(client_requested, our_injected_value, server_global_cap)`. Global `RemoteClientBitrateLimit` is set to 0 so the plugin is authoritative — keep it 0.

## 0.1 Config-page gotchas (learned the hard way in v1 — obey exactly)
Any config page MUST match the working plugins (Custom Tabs / TheTVDB / OMDb) or it silently does nothing:
1. The `<script>` MUST be **inside** the `data-role="page"` div (before its closing `</div>`). A script after `</div>` never executes.
2. Page div class MUST be `class="page type-interior pluginConfigurationPage"`.
3. Include `data-require="emby-input,emby-checkbox,emby-button,emby-select"` so form components load.
4. `<script type="text/javascript">`; load config/stats on the **`pageshow`** event (NOT `viewshow`).
5. configPage.html is an embedded resource → every change needs rebuild + redeploy + restart, and a browser **hard-refresh** (it caches the page).

## 0.2 Build / deploy / versioning
- Toolchain: `dotnet build src/AdaptiveBitrate/AdaptiveBitrate.csproj -c Release` (net10.0).
- Deploy: **`/bin/cp -f`** (plain `cp` is aliased to `cp -i` and silently declines overwrite with no tty) the dll + deps.json into `<jellyfin-config>/plugins/Adaptive Bitrate_1.1.0.0/`, then `sudo docker restart jellyfin`.
- **Version bump:** set `meta.json` + `AssemblyVersion` to **1.1.0.0**; deploy to a new `Adaptive Bitrate_1.1.0.0/` folder. Leave the backed-up 1.0.0.0 intact. Rollback = delete the 1.1 folder (or restore the 1.0 backup) and restart.
- Verify after deploy: `docker logs jellyfin | grep 'Loaded plugin: Adaptive'` shows 1.1.0.0; only one Adaptive Bitrate plugin loads (remove the old folder so two versions don't both load).

---

## PART A — Allocation policy

### Rationale
A device does not need the whole pipe: 4K HEVC is perceptually maxed ~20-25 Mbps. Sizing ceilings at the perceptual max (not the budget) means realistic concurrency fits the pipe, so the system never oversubscribes and **never needs to claw back bandwidth** (which is impossible anyway). Unused headroom is the reserve that lets the next stream join undisturbed.

### New config fields (add to `PluginConfiguration` + config page)
Per device class **Tv / Tablet / Phone / Web**, three numbers each:
- `Ceiling<Class>Bps` — already exists (keep). Recommended defaults: Tv 25M, Tablet 12M, Phone 8M, Web 15M.
- `Floor<Class>Bps` — NEW. Never go below. Defaults: Tv 6M, Tablet 4M, Phone 2M, Web 3M.
- `Weight<Class>` — NEW (int, priority). Defaults: Tv 4, Tablet 2, Web 2, Phone 1.
Global: `UploadBudgetBps` (keep, default 45M). Optional NEW `ReserveBps` (default 0) — keep this much free when admitting.

### Algorithm (replaces the simple ceiling-minus-used logic in `BitratePolicy`/`HeadroomCalculator`)
For an incoming PlaybackInfo of stream `S`, class `C`:
```
actives   = remote sessions with NowPlayingItem, excluding S.DeviceId   // from ISessionManager
used      = Σ currentBitrate(a) for a in actives
              currentBitrate = a.TranscodingInfo.Bitrate  (if transcoding)
                             else a.NowPlayingItem video stream BitRate  (direct play)
remaining = budget - used - ReserveBps
grant     = clamp( ceiling[C], floor[C], remaining )          // = max(floor[C], min(ceiling[C], remaining))
if remaining < floor[C]:            // pipe genuinely full (rare with perceptual ceilings)
     grant = floor[C]               // admit at floor; throttle/fail-safe absorbs minor overage
     record a "contention" event for stats (see Part B)
apply: DeviceProfile.MaxStreamingBitrate = MaxStaticBitrate = grant
```
Notes:
- Use **actual current** bitrate for `used` (conservative) so the pipe is never oversubscribed by optimistic math.
- `Weight` is **not** used to shrink live streams (can't). Store it, surface it in stats, and use it only to decide *which* streams to squeeze first if you later add an (optional, disruptive) preemption mode — **out of scope for v2.** Keeping weights in config now avoids a later config migration.
- Cap-down-only still holds: if the client already requests below `grant`, leave it (min wins) — no change needed, the server does that.
- Keep the v1 behavior: skip LAN (INetworkManager.IsInLocalNetwork), fail-safe (any exception → pass through unchanged), Enabled switch.

### Files touched (Part A)
- `PluginConfiguration.cs` + `IAdaptiveBitrateConfig.cs` — add Floor*/Weight*/ReserveBps.
- `Policy/BitratePolicy.cs` — implement the clamp/allocation above (pure function; unit-test it).
- `Headroom/HeadroomCalculator.cs` — already sums active remote usage; ensure it excludes the requesting DeviceId and returns per-stream detail for stats.
- `Configuration/configPage.html` — add Floor + Weight inputs per class (+ optional Reserve). Mind §0.1.
- `tests/` — extend `BitratePolicyTests` for: lone stream → ceiling; 2 streams → second gets budget−used; full pipe → floor; direct-play counted in `used`.

---

## PART B — Live stats dashboard (in the config page)

### B1. StatsService (in-memory singleton, DI-registered)
Holds:
- A bounded ring buffer (e.g. last 100) of **allocation decisions**: `{ tsUtc, deviceClass, remoteIp, deviceId, sourceBps, usedBps, remainingBps, grantBps, contention:bool }`. Written by the middleware each time it applies a cap.
- A **buffering incident** counter (best-effort — see B3).
Register in `PluginServiceRegistrator` as a singleton; inject into the middleware (to record) and the stats controller (to read).

### B2. Stats API endpoint
Add an `ApiController` (mirror how other plugins expose endpoints; admin-authorized):
`GET /AdaptiveBitrate/Stats` → JSON:
```
{
  "budgetBps": 45000000,
  "usedBps": <Σ current active remote>,
  "remainingBps": <budget-used>,
  "streams": [ { client, deviceName, deviceClass, remoteIp, playMethod,
                 currentBps, grantedBps, isPaused, itemName } ],   // live, from ISessionManager + last decision
  "recentDecisions": [ …ring buffer… ],
  "bufferingIncidents": <int>
}
```
Build `streams` by joining live `ISessionManager` sessions (remote, NowPlaying) with the most recent decision per deviceId.

### B3. Buffering signal (best-effort)
Subscribe to `ISessionManager.PlaybackProgress`. For each remote session, if `PositionTicks` does not advance across **N consecutive** progress events while `IsPaused == false`, count one buffering incident for that session (debounced). Expose the count + per-stream "stalled" flag. Document it as heuristic. (Do NOT try to read ffmpeg `speed=` from logs — brittle.)

### B4. Dashboard UI (append to configPage.html, INSIDE the page div — §0.1)
A section that on `pageshow` starts a `setInterval` (~4s) calling the stats endpoint and renders:
- A **budget bar**: used / remaining of budget (e.g. "19.6 / 45 Mbps").
- A **live streams table**: client, class, method (Transcode/DirectPlay), granted cap vs current bitrate, stalled? .
- A small **recent-decisions** list and the **buffering incidents** count.
Clear the interval on `viewhide`/`pagehide` to avoid leaked timers. Use `ApiClient.getUrl('AdaptiveBitrate/Stats')` + `ApiClient.getJSON(...)`. Keep it dependency-free (no external JS/CDN).

### Files touched (Part B)
- NEW `Stats/StatsService.cs`, NEW `Api/StatsController.cs`.
- `Middleware/BitrateMiddleware.cs` — record each decision into StatsService.
- `PluginServiceRegistrator.cs` — register StatsService (singleton) + hook PlaybackProgress.
- `Configuration/configPage.html` — add the dashboard section + polling script.

---

## Test / verify plan
1. Unit tests for BitratePolicy (Part A cases above) pass.
2. Deploy 1.1.0.0; confirm one plugin loads, jellyfin healthy.
3. Config page: hard-refresh → Floor/Weight fields populate and Save persists (check `AdaptiveBitrate.xml` timestamp + values).
4. Allocation: start 1 TV-class stream → granted ≈ Tv ceiling. Add a 2nd remote stream → its grant ≈ budget − (first's actual). Confirm `/AdaptiveBitrate/Stats` reflects both.
5. Dashboard: open config page → live table shows active streams, budget bar updates every ~4s.
6. Buffering: (optional) throttle a client / weak network → incident counter increments.
7. Rollback rehearsal: delete `Adaptive Bitrate_1.1.0.0/`, restart → 1.0.0.0 backup can be restored.

## Non-goals (v2)
- No live preemption / shrinking active streams.
- No forcing clients above their requested quality.
- No external charting libraries (CSP/offline) — render the dashboard with plain HTML/JS.
