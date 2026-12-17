#!/usr/bin/env python3
"""
Analyze Adaptive Bitrate flight-recorder telemetry.

Reads the daily JSONL files the plugin writes and prints a plain-language report:
  - are caps being obeyed (and by whom are they NOT — the Infuse-style detector)
  - how often the pipe was contended / the GPU was under slot pressure
  - peak concurrency and busiest hours
  - preemptions (who got stopped for whom)

Usage:
  python3 analyze.py --dir <jellyfin-config>/data/adaptive-bitrate
  python3 analyze.py --dir ... --days 7      # only the last 7 days of files
  ABR_TELEMETRY_DIR=... python3 analyze.py   # directory from the environment

The files only exist if "Keep a local diagnostics log" is enabled in the plugin settings.
Inside the official Docker image the directory is /config/data/adaptive-bitrate.
No third-party dependencies.
"""
import argparse
import collections
import datetime as dt
import glob
import json
import os
import sys

DEFAULT_DIR = os.environ.get("ABR_TELEMETRY_DIR", "/config/data/adaptive-bitrate")


def mbps(bps):
    try:
        return round((bps or 0) / 1_000_000, 1)
    except (TypeError, ValueError):
        return 0.0


def load(dir_path, days):
    files = sorted(glob.glob(os.path.join(dir_path, "events-*.jsonl")))
    if days:
        cutoff = dt.date.today() - dt.timedelta(days=days - 1)
        keep = []
        for f in files:
            name = os.path.splitext(os.path.basename(f))[0]  # events-YYYY-MM-DD
            try:
                d = dt.datetime.strptime(name[-10:], "%Y-%m-%d").date()
            except ValueError:
                continue
            if d >= cutoff:
                keep.append(f)
        files = keep
    events = []
    for f in files:
        with open(f, "r", encoding="utf-8-sig") as fh:  # utf-8-sig tolerates a leading BOM
            for line in fh:
                line = line.strip()
                if not line:
                    continue
                try:
                    events.append(json.loads(line))
                except json.JSONDecodeError:
                    pass
    return files, events


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--dir", default=DEFAULT_DIR)
    ap.add_argument("--days", type=int, default=0, help="only the last N days (0 = all)")
    args = ap.parse_args()

    if not os.path.isdir(args.dir):
        print(f"No telemetry directory at {args.dir}", file=sys.stderr)
        sys.exit(1)

    files, events = load(args.dir, args.days)
    if not events:
        print(f"No events found in {args.dir} (files: {len(files)}).")
        return

    decisions = [e for e in events if e.get("type") == "decision"]
    reconciles = [e for e in events if e.get("type") == "reconcile" and e.get("found")]
    preemptions = [e for e in events if e.get("type") == "preemption"]
    snapshots = [e for e in events if e.get("type") == "snapshot"]

    span = f"{os.path.basename(files[0])} … {os.path.basename(files[-1])}" if files else "n/a"
    print("=" * 64)
    print(f"Adaptive Bitrate telemetry report  ({len(events)} events across {len(files)} files)")
    print(f"Range: {span}")
    print("=" * 64)

    # --- Decisions ---
    print(f"\nDECISIONS: {len(decisions)}")
    if decisions:
        observed = sum(1 for d in decisions if d.get("enforced") is False)
        if observed:
            print(f"  observe-only / setup (recorded, not applied): {observed} ({100*observed//len(decisions)}%)")
        contended = sum(1 for d in decisions if d.get("contention"))
        slot = sum(1 for d in decisions if d.get("slotPressure"))
        preempts_planned = sum(d.get("preempted", 0) for d in decisions)
        print(f"  contention (pipe full → admitted at floor): {contended} ({100*contended//len(decisions)}%)")
        print(f"  slot pressure (GPU busy → direct-play preferred): {slot} ({100*slot//len(decisions)}%)")
        print(f"  preemptions triggered: {preempts_planned}")
        by_reason = collections.Counter(d.get("reason", "?") for d in decisions if d.get("reason"))
        if by_reason:
            print("  grant reasons: " + ", ".join(f"{k}={v}" for k, v in by_reason.most_common()))
        by_class = collections.Counter(d.get("deviceClass", "?") for d in decisions)
        print("  by device class: " + ", ".join(f"{k}={v}" for k, v in by_class.most_common()))
        by_user = collections.Counter((d.get("user") or "?") for d in decisions)
        print("  by user: " + ", ".join(f"{k}={v}" for k, v in by_user.most_common(10)))

    # --- Obeyed vs ignored (the silent-failure detector) ---
    print(f"\nCAP COMPLIANCE (reconciled samples): {len(reconciles)}")
    if reconciles:
        obeyed = sum(1 for r in reconciles if r.get("obeyed"))
        ignored = [r for r in reconciles if not r.get("obeyed")]
        print(f"  obeyed: {obeyed} ({100*obeyed//len(reconciles)}%)   ignored: {len(ignored)}")
        over_direct = [r for r in reconciles if r.get("overBudgetDirect")]
        if over_direct:
            print(f"  ⚠ clients direct-streaming OVER their cap (clients that ignore server limits): {len(over_direct)}")
            worst = collections.Counter((r.get("client") or r.get("user") or r.get("deviceId")) for r in over_direct)
            for who, n in worst.most_common(8):
                sample = next(r for r in over_direct if (r.get("client") or r.get("user") or r.get("deviceId")) == who)
                print(f"      {who}: {n}x  (granted {mbps(sample.get('grantBps'))}M, actual {mbps(sample.get('actualBps'))}M, {sample.get('playMethod')})")
        else:
            print("  ✓ no client exceeded its cap via direct play")

    # --- Preemptions ---
    print(f"\nPREEMPTIONS: {len(preemptions)}")
    for p in preemptions[-15:]:
        print(f"  {p.get('t','')[:19]}  stopped {p.get('victimUser') or p.get('victimDeviceId')} (pri {p.get('victimPriority')})"
              f" → freed {mbps(p.get('freedBps'))}M for {p.get('forUser') or p.get('forDeviceId')} (pri {p.get('forPriority')})")

    # --- Concurrency / load from snapshots ---
    print(f"\nLOAD (from {len(snapshots)} snapshots, sampled ~60s while streams active)")
    if snapshots:
        peak_used = max((s.get("usedBps", 0) for s in snapshots), default=0)
        peak_streams = max((s.get("activeStreams", 0) for s in snapshots), default=0)
        peak_tx = max((s.get("activeTranscodes", 0) for s in snapshots), default=0)
        oversub = sum(1 for s in snapshots if s.get("remainingBps", 0) < 0)
        print(f"  peak used: {mbps(peak_used)} Mbps   peak concurrent streams: {peak_streams}   peak transcodes: {peak_tx}")
        print(f"  snapshots with pipe oversubscribed (remaining<0): {oversub} ({100*oversub//len(snapshots)}%)")
        by_hour = collections.Counter()
        for s in snapshots:
            try:
                by_hour[dt.datetime.fromisoformat(s["t"].replace("Z", "+00:00")).hour] += 1
            except (KeyError, ValueError):
                pass
        if by_hour:
            busiest = by_hour.most_common(5)
            print("  busiest hours (UTC): " + ", ".join(f"{h:02d}:00 ({n})" for h, n in busiest))

    print()


if __name__ == "__main__":
    main()
