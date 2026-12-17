> **Historical design notes.** These specs record how the plugin evolved (v1 → v3, released as 1.x).
> Paths, numbers and deployment steps refer to the original development server and are illustrative only.
> For current behaviour see the README.

# Adaptive Bitrate — v3 Spec (priority, preemption, GPU-aware admission)

**Builds on v2** (deployed 1.1.0.0). Do NOT rewrite from scratch — this is incremental.
Baseline snapshot to preserve for rollback: `Adaptive Bitrate_1.1.0.0/`.

## Motivation (what v3 adds over v2)
v2 caps each remote stream by device class + live headroom (clamp ceiling/floor/remaining), never
oversubscribing, never preempting. Two gaps surfaced in real use:
1. **No user priority.** A low-priority guest hogging the pipe starves the owner. Fix: per-user priority
   + (opt-in) one-shot preemption of the lowest-priority stream to protect a VIP.
2. **Two scarce resources, not one.** Transcoding costs GPU; direct play costs bandwidth. They trade off.
   v3 adds a transcode-slot ceiling (protect the hardware encoder) and prefers direct play when it fits (save GPU),
   forcing a transcode only when bandwidth demands it.

## Hard constraints (unchanged, still settled)
- Cap **down only, at negotiation time** (PlaybackInfo). Cannot shrink a live transcode in place.
- **Preemption = a real Stop** of the victim session (no invisible in-place shrink exists in Jellyfin).
  The victim's player halts; on resume it renegotiates and picks up the lower cap. Hence: opt-in,
  last-resort, rate-limited, lowest-priority target, top-priority protected.
- Negotiation cannot reach a client that bypasses PlaybackInfo (Infuse forcing direct play client-side).
  Those need a client-side bitrate setting. v3's force-transcode helps only clients that honor negotiation.
- Fail-safe everywhere: any exception ⇒ pass playback through unchanged (v2 rule).
- Config-page gotchas: see v2 SPEC-v2.md §0.1 (script INSIDE page div, pageshow, pluginConfigurationPage).

## Build / deploy / versioning
- Toolchain: `dotnet build src/AdaptiveBitrate/AdaptiveBitrate.csproj -c Release` (net10.0).
- Bump `meta.json` + csproj to **1.2.0.0**; deploy to a NEW `Adaptive Bitrate_1.2.0.0/` folder; remove the
  1.1.0.0 folder from the live plugins dir (keep it in backups). `/bin/cp -f` the dll+deps.json. `sudo docker restart jellyfin`.
- Rollback = delete 1.2.0.0 folder, restore 1.1.0.0 from backups, restart.

## New config fields (PluginConfiguration)
```
int      MaxConcurrentTranscodes   = 5;      // GPU protection; 0 = unlimited
bool     PreferDirectPlay          = true;   // if source fits remaining budget, allow direct play (skip forced transcode)
bool     ForceTranscodeOnOverflow  = true;   // inject VideoBitrate<=grant codec condition so over-budget can't direct-stream
bool     EnablePreemption          = false;  // OPT-IN: allow stopping a lower-priority stream to protect a VIP
int      PreemptionMinPriorityGap  = 1;      // victim priority must be <= incoming - this
int      PreemptionCooldownSeconds = 300;    // don't re-preempt the same device within this window
int      DefaultUserPriority       = 0;      // priority for users not listed
string[] UserPriorities            = [];     // entries "username=NN" (case-insensitive); higher = more important
```
Helper: `int PriorityForUser(string? name)` — parse UserPriorities into a dict once; fallback DefaultUserPriority.

## Allocation algorithm (v3) — in BitratePolicy, driven from the middleware
Inputs: incoming class C, incoming user priority P, list of OTHER active remote streams
(each with currentBps, class, userPriority, deviceId, isTranscode), config.
```
used       = Σ other.currentBps
remaining  = budget - used - ReserveBps
grant      = clamp(ceiling[C], floor[C], remaining)
contention = remaining < floor[C]

// Preemption (only if EnablePreemption AND contention AND a strictly-lower-priority victim exists):
if EnablePreemption and contention:
    need       = ceiling[C] - remaining                 // free enough to lift VIP to its ceiling (one-shot, generous)
    candidates = others where userPriority <= P - PreemptionMinPriorityGap
                 order by userPriority asc, then currentBps desc      // lowest-priority biggest hog first
                 exclude the single highest-priority active stream    // never victimize top
                 exclude devices in cooldown
    freed, victims = 0, []
    for c in candidates while freed < need:
        reclaimable = c.currentBps - floor[c.class]
        if reclaimable > 0: victims += c; freed += reclaimable
    if victims: preempt(victims); used -= freed; recompute remaining, grant; record preemption event

// Transcode-slot ceiling (GPU):
willTranscode = source.bitrate > grant            // (source bitrate known from the incoming request/media)
if willTranscode and activeTranscodes >= MaxConcurrentTranscodes:
    if PreferDirectPlay and source.bitrate <= remaining:  # let it direct-play, save a slot
        grant = source.bitrate                            # (>= source ⇒ no transcode forced)
    # else: it will still transcode (we don't deny playback); log slot-pressure for stats
```
- `PreferDirectPlay`: if `source.bitrate <= grant` we already allow direct play (min wins). No forced transcode.
- `ForceTranscodeOnOverflow`: when `source.bitrate > grant`, inject into the request DeviceProfile a
  CodecProfile Video condition `VideoBitrate LessThanEqual grant (IsRequired=true)` so Jellyfin builds a
  transcode response (SupportsDirectStream=false + valid TranscodingUrl). Cooperative clients only.

## Preemption service (Preemption/PreemptionService.cs)
- `void Preempt(IEnumerable<victim>)`: for each, `ISessionManager.SendPlaystateCommand(session.Id, {Command=Stop}, ct)`
  inside try/catch (fail-safe). Track last-preempt UTC per deviceId (cooldown). Record each into StatsService.
- Never called unless EnablePreemption. Singleton, DI-registered.

## Stats additions (Part B, extend v2)
- StreamStats: add `UserName`, `Priority`, `IsTranscode`.
- StatsResponse: add `ActiveTranscodes`, `MaxConcurrentTranscodes`, `PreemptionEnabled`, and a
  `recentPreemptions` ring (tsUtc, victimDevice, victimUser, victimPriority, freedBps, forDevice, forUser, forPriority).
- Config page dashboard: show transcode-slot usage (e.g. "3 / 5 transcodes"), a priority column in the
  streams table, and a recent-preemptions list.

## Files touched
- PluginConfiguration.cs (+ IAdaptiveBitrateConfig unchanged) — new fields + PriorityForUser.
- Headroom/HeadroomCalculator.cs — snapshots gain UserName/UserId, SourceBitrate, IsTranscode; add ActiveTranscodeCount().
- Policy/BitratePolicy.cs — context-aware allocation + preemption plan (pure function returns grant + victims + flags).
- Preemption/PreemptionService.cs — NEW.
- PlaybackInfo/PlaybackInfoRequestRewriter.cs — inject CodecProfile VideoBitrate condition when overflow.
- Middleware/BitrateMiddleware.cs — resolve incoming user + priority, build context, run policy, fire preemption, rewrite request.
- Stats/StatsModels.cs + StatsService.cs + Api/StatsController.cs — priority/transcode/preemption surfaces.
- Configuration/configPage.html — new config inputs + dashboard columns.
- meta.json + csproj — 1.2.0.0.
- tests — priority ordering, preemption victim selection, transcode-slot fallback, direct-play-fits.

## Test / verify
1. Unit: lone VIP → ceiling; contended low-pri newcomer → floor; VIP contended + preemption on → victim=lowest-pri,
   freed≥need, VIP grant rises; top-priority never selected; cooldown respected; slot ceiling ⇒ prefer direct play.
2. Deploy 1.2.0.0; one plugin loads; healthy.
3. Config page: new fields populate + persist; dashboard shows transcode slots + priority.
4. Live: with preemption OFF, behavior == v2 + slot awareness. With ON, a VIP start under a full pipe stops the
   lowest-priority guest once, VIP gets its rate, event appears in dashboard.

## Non-goals (v3)
- No delivery-endpoint (/Videos/.../stream) interception — too fragile; Infuse-class bypass stays a client-side fix.
- No repeated/gradual preemption — one-shot only.
- No forcing a client above requested quality.
