> **Historical design notes.** These specs record how the plugin evolved (v1 → v3, released as 1.x).
> Paths, numbers and deployment steps refer to the original development server and are illustrative only.
> For current behaviour see the README.

# Jellyfin Plugin Spec — Adaptive Per-Stream Bitrate ("AdaptiveBitrate")

**Audience:** an engineer/AI implementing a Jellyfin **12.0.0** server plugin.
**Goal:** cap each *remote* stream's max bitrate dynamically, per **device class** and
**live upload headroom**, so TVs get high quality, phones get sane quality, and no
single viewer starves the others. Local (LAN) playback is never touched.

---

## 0. Ground truth about the target server (verified on this box)

- Server: **Jellyfin Server 12.0.0**.
- Plugins live at `/config/plugins/<Name>_<version>/` (host: `<jellyfin-config>/plugins/`).
  Each dir has `meta.json` + the plugin `.dll`.
- **Reference plugin to mirror for structure/build/packaging:** `a reference plugin`
  (`targetAbi: "12.0.0.0"`, single DLL + `meta.json`, `.deps.json`). Copy its shape.
- **Proven interception mechanism on this server:** the installed `File Transformation`
  plugin (v3.0.0.0) documents that it intercepts HTTP via **standard ASP.NET Core
  `IStartupFilter` middleware**. Use the same mechanism — do NOT use Harmony/MonoMod
  and do NOT patch `Emby.Server.Implementations.dll`.
- Container: `jellyfin`, `jellyfin/jellyfin:12.0`, config bind-mounted from
  `<jellyfin-config>`. Uplink measured on the dev box (budget default below).

> The implementer MUST confirm exact namespaces/DTO shapes against the installed
> assemblies in the running container (`/jellyfin/*.dll`) or by decompiling
> `a reference plugin.dll`, because this is a 12.x server and signatures differ from
> upstream 10.x docs. Where this spec names a type, treat it as "the 12.0 equivalent of".

---

## 0.5 FEASIBILITY — read this first (the whole thing hinges on it)

**What is PROVEN (evidence, not assumption):**
- A plugin on THIS server can inject ASP.NET Core middleware and intercept HTTP
  requests/responses — the installed `File Transformation` v3.0.0 does exactly that via
  `IStartupFilter` on Jellyfin 12.0.0. So "a plugin can get in the request path" = yes.
- Jellyfin negotiates the transcode bitrate at `POST /Items/{id}/PlaybackInfo`: the client
  sends its `DeviceProfile` (incl. `MaxStreamingBitrate`), and the server bakes the chosen
  bitrate into the `TranscodingUrl` it returns. So there IS a single request where the
  decision is made and a value we can influence.

**What is NOT yet proven (the actual risk):**
1. That rewriting `DeviceProfile.MaxStreamingBitrate` in the PlaybackInfo *request* body
   actually changes the server's chosen transcode bitrate (very likely, but unverified on
   this fork).
2. That no client bypasses PlaybackInfo and sets bitrate directly on the video/HLS URL
   (`/videos/{id}/main.m3u8?maxStreamingBitrate=...`). If some do, v1 must also intercept
   that path — a coverage question, not a blocker.
3. There is **no official "set max bitrate per session" server API** — this approach is
   request-body rewriting, which is pragmatic but not a first-class extension point.

**Verdict:** High confidence it works, but DO PHASE 0 BEFORE building anything.

### Phase 0 — feasibility spike (≈1–2 hrs, throwaway)
Build the smallest possible plugin that:
1. Registers an `IStartupFilter` middleware (mirror File Transformation's approach).
2. Matches `POST /Items/{id}/PlaybackInfo`, buffers the body, and **hard-codes**
   `DeviceProfile.MaxStreamingBitrate = MaxStaticBitrate = 3_000_000` (3 Mbps) for ALL
   requests. No device logic, no headroom.
3. Logs "rewrote PlaybackInfo".

Then: play a >3 Mbps remote item and check
`curl -H 'Authorization: MediaBrowser Token="<KEY>"' localhost:8096/Sessions`.
- If `TranscodingInfo.Bitrate ≈ 3 Mbps` → **feasibility CONFIRMED**, proceed to full build.
- If it ignores the rewrite → pivot to intercepting the PlaybackInfo *response*
  (rewrite the returned `MediaSources[].TranscodingUrl` bitrate params) and/or the
  `/videos/*/main.m3u8` request; re-test. If neither works, a server DLL patch (the path
  already used for `Emby.Server.Implementations.dll`) is the fallback — but only then.

Only after Phase 0 passes is the rest of this spec worth implementing.

---

## 1. Behavior (what the plugin must do)

On every remote playback negotiation, compute and enforce an effective max bitrate:

```
class_ideal   = configured ceiling for the requesting device class (TV/tablet/phone/web)
used          = Σ bitrate of all OTHER active remote streams (from ISessionManager)
remaining     = UPLOAD_BUDGET_BPS - used
effective_bps = clamp( class_ideal , FLOOR_BPS , remaining )
```

Then force both:
- `DeviceProfile.MaxStreamingBitrate = effective_bps`  (caps transcode target)
- `DeviceProfile.MaxStaticBitrate    = effective_bps`  (caps Direct Play; an oversized
  original is transcoded down instead of streamed whole)

**Hard rule that shapes everything:** the server can only cap a stream *down*
(`final = min(client_requested, our_value, server_global_cap)`). It cannot force a
client to request more than it asked. Therefore:
- Phones/tablets → we set a LOWER value → binds → they get less. ✅
- TVs → we set value = `remaining` (high) → does NOT bind unless the pipe is busy; the
  TV app must itself be set to Auto/Max to actually request high.
- **Set the server-wide `RemoteClientBitrateLimit` to `0` (unlimited)** so this plugin is
  the single source of truth; otherwise the global cap silently overrides us downward.

---

## 2. Interception point

Modern JF clients (iOS/Android/AndroidTV/Web) negotiate via:

```
POST /Items/{itemId}/PlaybackInfo
Body: PlaybackInfoDto { UserId, MaxStreamingBitrate?, DeviceProfile { MaxStreamingBitrate, MaxStaticBitrate, ... }, ... }
Also relevant query/body: maxStreamingBitrate
```

The middleware intercepts this request **before** it reaches the core controller and
rewrites the bitrate fields in the JSON body (and the `maxStreamingBitrate` query param
if present). The core `StreamBuilder` then naturally clamps to our injected value — we
never touch StreamBuilder itself.

Match condition (case-insensitive):
`request.Path` matches regex `^/Items/[^/]+/PlaybackInfo$` AND method `POST`
(also handle `GET` of the same path as a best-effort: rewrite the `maxStreamingBitrate`
query param only, since GET has no body profile).

---

## 3. Components

```
AdaptiveBitrate/
  Plugin.cs                     // BasePlugin<PluginConfiguration>, GUID, name, ConfigPages
  PluginConfiguration.cs        // serialized settings (see §6)
  PluginServiceRegistrator.cs   // IPluginServiceRegistrator -> registers IStartupFilter + services
  BitrateStartupFilter.cs       // IStartupFilter -> app.UseMiddleware<BitrateMiddleware>()
  BitrateMiddleware.cs          // the interception + rewrite (see §5)
  DeviceClassifier.cs           // Authorization/session -> DeviceClass enum
  HeadroomCalculator.cs         // ISessionManager -> used/remaining bps
  Configuration/configPage.html // admin settings UI
  meta.json                     // targetAbi 12.0.0.0 (mirror a reference plugin)
```

### Registration (mirror how a reference plugin wires DI)
- `IPluginServiceRegistrator.RegisterServices(IServiceCollection, ...)`:
  - `services.AddSingleton<HeadroomCalculator>();`
  - `services.AddSingleton<DeviceClassifier>();`
  - `services.AddTransient<IStartupFilter, BitrateStartupFilter>();`
- `BitrateStartupFilter.Configure(Action<IApplicationBuilder> next)` returns
  `app => { app.UseMiddleware<BitrateMiddleware>(); next(app); }`
  (Insert BEFORE endpoint routing so the body can be re-buffered.)

Inject via constructor into the middleware/services: `ISessionManager`,
`INetworkManager` (LAN detection), `ILogger<T>`, and the plugin config accessor.

---

## 4. Device classification (`DeviceClassifier`)

Source signal: the `Authorization` (a.k.a. `X-Emby-Authorization`) header, format:
`MediaBrowser Client="Jellyfin Android TV", Device="SHIELD", DeviceId="..", Version="..", Token=".."`
Parse `Client` and `Device`. Fallback: look up the session by `DeviceId` via
`ISessionManager.Sessions` and read `Client`/`DeviceName`.

Map to `enum DeviceClass { Tv, Tablet, Phone, Web, Unknown }`:

| Signal (case-insensitive contains) | Class |
|---|---|
| `android tv`, `apple tv`, `appletv`, `kodi`, `tizen`, `webos`, `roku`, `fire tv`, `firetv`, `samsung`, ` lg ` | **Tv** |
| `ipad`, `tablet` | **Tablet** |
| `ios`, `iphone`, `jellyfin android`, `mobile` | **Phone** |
| `jellyfin web`, `firefox`, `chrome`, `edge`, `safari` | **Web** |
| anything else | **Unknown** (treat as `Web` ceiling) |

> Note: the Android *phone* app reports `Client="Jellyfin Android"`; the TV app reports
> `Client="Jellyfin Android TV"`. Match the TV variant first.

---

## 5. Middleware logic (`BitrateMiddleware.InvokeAsync`)

```
if not (POST && path ~ /Items/{id}/PlaybackInfo):   await _next(ctx); return
remoteIp = ctx.Connection.RemoteIpAddress (respect X-Forwarded-For; INetworkManager)
if _network.IsInLocalNetwork(remoteIp) or config.Enabled == false:
    await _next(ctx); return              // never cap LAN / disabled

deviceClass = _classifier.Classify(ctx.Request)
classIdeal  = config.CeilingFor(deviceClass)          // bps
used        = _headroom.UsedRemoteBps(excludeDeviceId)  // Σ other remote streams
remaining   = config.UploadBudgetBps - used
effective   = clamp(classIdeal, config.FloorBps, max(config.FloorBps, remaining))

// --- rewrite request body JSON ---
ctx.Request.EnableBuffering()
read full body -> JsonNode
set node["DeviceProfile"]["MaxStreamingBitrate"] = effective
set node["DeviceProfile"]["MaxStaticBitrate"]    = effective
if node["MaxStreamingBitrate"] exists: set = min(existing, effective)
replace ctx.Request.Body with new MemoryStream(bytes); set ContentLength
ctx.Request.Body.Position = 0

log.LogInformation("AdaptiveBitrate: {class} remote {ip} used={used} rem={rem} -> cap={eff}", ...)
await _next(ctx)
```

Body-rewrite mechanics (standard ASP.NET Core):
- `Request.EnableBuffering()` then `await new StreamReader(Body).ReadToEndAsync()`.
- Parse with `System.Text.Json.Nodes.JsonNode`. If body empty/unparseable → pass through
  untouched (log at debug). Never throw into the pipeline.
- Write modified JSON to a `MemoryStream`, set `Request.Body = ms`, `ms.Position = 0`,
  and set `Request.ContentLength = ms.Length`. Preserve `Content-Type`.

### `HeadroomCalculator.UsedRemoteBps(string excludeDeviceId)`
Iterate `ISessionManager.Sessions`. For each session that:
- has `NowPlayingItem` (actively playing), AND
- is remote (`!INetworkManager.IsInLocalNetwork(session.RemoteEndPoint)`), AND
- `DeviceId != excludeDeviceId`

add its current bitrate:
- if `session.TranscodingInfo?.Bitrate` present → use it (transcode target),
- else → use `NowPlayingItem.MediaStreams` video `BitRate` (direct play).
Return the sum in bps. (Verify exact property names against 12.0 `SessionInfo`/`TranscodingInfo`.)

---

## 6. Configuration (`PluginConfiguration` + admin `configPage.html`)

| Setting | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | master switch |
| `UploadBudgetBps` | `45_000_000` | usable uplink for remote streams (of the measured uplink) |
| `FloorBps` | `2_000_000` | never cap below this, even when pipe is full |
| `CeilingTvBps` | `20_000_000` | TV class ceiling |
| `CeilingTabletBps` | `12_000_000` | tablet ceiling |
| `CeilingPhoneBps` | `8_000_000` | phone ceiling |
| `CeilingWebBps` | `12_000_000` | web/unknown ceiling |
| `TreatUnknownAsWeb` | `true` | fallback class |

Config page: mirror `a reference plugin`/standard Jellyfin plugin config HTML
(`ApiClient.getPluginConfiguration(pluginId)` / `updatePluginConfiguration`).

---

## 7. Edge cases & non-goals

- **v1 = admission control at stream START only.** No mid-stream renegotiation of an
  already-running transcode (Jellyfin has no clean server-push for that; would require
  forcing the client to re-request — visible hiccup). Explicitly out of scope for v1.
- **Can't force clients up** (see §1). TVs must have their app quality on Auto/Max.
- **Set server global `RemoteClientBitrateLimit = 0`** so the plugin is authoritative.
- **LAN bypass is mandatory** — never cap local playback.
- **Audio-only / music remote streams**: apply `FloorBps` or skip (config option later).
- **Failure isolation**: any exception in the middleware must fall through to `_next`
  with the original body — never break playback negotiation.
- **Multiple simultaneous new streams**: acceptable race (each sees the other's pre-start
  state); the FLOOR guarantees playability. Fine for v1.

---

## 8. Build & deploy

- .NET target + SDK: match `a reference plugin` (decompile it to confirm
  `TargetFramework` and referenced `Jellyfin.Controller` / `Jellyfin.Model` versions for
  ABI 12.0.0.0). Reference those NuGet/assembly versions.
- `meta.json`: copy a reference plugin's, change `name`, new `guid`, `version 1.0.0.0`,
  keep `targetAbi: "12.0.0.0"`.
- Deploy: create `<jellyfin-config>/plugins/AdaptiveBitrate_1.0.0.0/`
  containing `AdaptiveBitrate.dll` + `meta.json` (+ `.deps.json` if needed), then
  `sudo docker restart jellyfin`.

---

## 9. Verification plan

1. Set global `RemoteClientBitrateLimit = 0`. Restart.
2. From an off-network **phone**, play a >12 Mbps source. Query:
   `curl -s -H 'Authorization: MediaBrowser Token="<KEY>"' http://localhost:8096/Sessions`
   → expect `TranscodingInfo.Bitrate ≈ 8 Mbps` (phone ceiling), hardware acceleration active.
3. From an off-network **TV** client (app quality Auto), same/high source → expect up to
   `~20 Mbps` (or `remaining` if a phone is already streaming).
4. Start a **second** remote stream and confirm the newer one is clamped so the sum stays
   under `UploadBudgetBps`.
5. Play on **LAN** → confirm Direct Play, no cap applied (check logs show "skipped: local").
6. Watch plugin logs: `docker logs jellyfin | grep AdaptiveBitrate`.

---

## 10. Stretch (later versions, not v1)
- Mid-stream rebalance by nudging lowest-priority stream to re-request.
- Per-user priority weights.
- Time-of-day budgets / coordinate with torrent-stack upload throttle.
- Expose live headroom on a small status endpoint/dashboard tile.
