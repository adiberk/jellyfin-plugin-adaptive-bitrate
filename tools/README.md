# tools

## analyze.py — diagnostics log report

Summarises the plugin's local diagnostics log (enable **Advanced settings → Keep a local diagnostics log**
on the plugin page). It answers: are caps obeyed (and which apps ignore them), how often was the upload
full, how close did you get to the transcode limit, peak concurrency and busiest hours, and any preemptions.

```sh
# Docker: point at the mounted config folder on the host
python3 tools/analyze.py --dir /path/to/jellyfin/config/data/adaptive-bitrate

# Only the last 7 days
python3 tools/analyze.py --dir ... --days 7
```

Requires Python 3.8+, no third-party packages. Read-only: it never modifies the log files.
