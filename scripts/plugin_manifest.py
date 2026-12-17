#!/usr/bin/env python3
"""
Generate Jellyfin plugin-repository metadata from build.yaml.

Two sub-commands (used by .github/workflows/release.yaml, runnable locally):

  meta      Write the meta.json that goes inside the release zip.
  manifest  Add (or replace) a version entry in a repository manifest.json.

Examples:
  python3 scripts/plugin_manifest.py meta --out artifacts/meta.json
  python3 scripts/plugin_manifest.py manifest --manifest manifest.json \\
      --source-url https://github.com/adiberk/jellyfin-plugin-adaptive-bitrate/releases/download/v1.0.0.0/adaptive-bitrate_1.0.0.0.zip \\
      --checksum <md5>

Requires PyYAML (pip install pyyaml).
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import sys
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import yaml


@dataclass(frozen=True)
class PluginInfo:
    """Plugin metadata as declared in build.yaml."""

    name: str
    guid: str
    version: str
    target_abi: str
    overview: str
    description: str
    category: str
    owner: str
    changelog: str
    artifacts: tuple[str, ...]

    @classmethod
    def load(cls, path: Path) -> "PluginInfo":
        data: dict[str, Any] = yaml.safe_load(path.read_text(encoding="utf-8"))
        return cls(
            name=str(data["name"]),
            guid=str(data["guid"]),
            version=str(data["version"]),
            target_abi=str(data["targetAbi"]),
            overview=str(data.get("overview", "")).strip(),
            description=str(data.get("description", "")).strip(),
            category=str(data.get("category", "General")),
            owner=str(data.get("owner", "")),
            changelog=str(data.get("changelog", "")).strip(),
            artifacts=tuple(str(a) for a in data.get("artifacts", [])),
        )


class ManifestWriter:
    """Builds meta.json and repository manifest entries for one plugin."""

    def __init__(self, info: PluginInfo, timestamp: str | None = None) -> None:
        self._info = info
        self._timestamp = timestamp or dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")

    def meta(self) -> dict[str, Any]:
        i = self._info
        return {
            "category": i.category,
            "changelog": i.changelog,
            "description": i.description,
            "guid": i.guid,
            "name": i.name,
            "overview": i.overview,
            "owner": i.owner,
            "targetAbi": i.target_abi,
            "timestamp": self._timestamp,
            "version": i.version,
            "status": "Active",
            "autoUpdate": True,
            "assemblies": list(i.artifacts),
        }

    def version_entry(self, source_url: str, checksum: str) -> dict[str, Any]:
        i = self._info
        return {
            "version": i.version,
            "changelog": i.changelog,
            "targetAbi": i.target_abi,
            "sourceUrl": source_url,
            "checksum": checksum,
            "timestamp": self._timestamp,
        }

    def update_manifest(self, manifest: list[dict[str, Any]], source_url: str, checksum: str) -> list[dict[str, Any]]:
        """Return the manifest with this version added (newest first), replacing an existing entry of the same version."""
        i = self._info
        plugin = next((p for p in manifest if p.get("guid") == i.guid), None)
        if plugin is None:
            plugin = {"guid": i.guid, "versions": []}
            manifest.append(plugin)
        plugin.update(
            name=i.name,
            description=i.description,
            overview=i.overview,
            owner=i.owner,
            category=i.category,
        )
        versions = [v for v in plugin.get("versions", []) if v.get("version") != i.version]
        versions.insert(0, self.version_entry(source_url, checksum))
        versions.sort(key=lambda v: tuple(int(x) for x in str(v["version"]).split(".")), reverse=True)
        plugin["versions"] = versions
        return manifest


def main(argv: list[str]) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build-yaml", type=Path, default=Path("build.yaml"))
    parser.add_argument("--timestamp", help="ISO-8601 UTC timestamp (default: now)")
    sub = parser.add_subparsers(dest="command", required=True)

    meta = sub.add_parser("meta", help="write meta.json for the release zip")
    meta.add_argument("--out", type=Path, required=True)

    man = sub.add_parser("manifest", help="add this version to a repository manifest.json")
    man.add_argument("--manifest", type=Path, required=True)
    man.add_argument("--source-url", required=True)
    man.add_argument("--checksum", required=True, help="MD5 of the zip (lowercase hex)")

    sub.add_parser("version", help="print the version from build.yaml")

    args = parser.parse_args(argv)
    info = PluginInfo.load(args.build_yaml)
    writer = ManifestWriter(info, args.timestamp)

    if args.command == "version":
        print(info.version)
    elif args.command == "meta":
        args.out.parent.mkdir(parents=True, exist_ok=True)
        args.out.write_text(json.dumps(writer.meta(), indent=2) + "\n", encoding="utf-8")
    else:
        manifest = json.loads(args.manifest.read_text(encoding="utf-8")) if args.manifest.exists() else []
        updated = writer.update_manifest(manifest, args.source_url, args.checksum)
        args.manifest.write_text(json.dumps(updated, indent=2) + "\n", encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
