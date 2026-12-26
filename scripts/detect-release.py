#!/usr/bin/env python3
"""Select a release from a push or recover the current batch on master."""

import json
import os
import re
import subprocess
import sys
from pathlib import Path

from release_batch import git, release_from_commits
from release_version import version_key


def recover_release(head, requested):
    version = requested.removeprefix("v")
    version_key(version)
    current = json.loads(git("show", f"{head}:version.json"))["version"]
    if version != current:
        raise ValueError(f"Requested v{version}, but master is at v{current}.")

    # Later commits may repair the workflow without being part of the release.
    batch = git("log", "--first-parent", "-1", "--format=%H", "--no-renames",
                "--diff-filter=A", head, "--", f".changes/v{version}.md").strip()
    if not batch:
        raise ValueError(f"No committed release notes found for v{version}.")
    return detect_release(git("rev-parse", f"{batch}^1").strip(), batch)


def detect_release(before, after):
    for commit in (before, after):
        if not re.fullmatch(r"[0-9a-f]{40}", commit) or commit == "0" * 40:
            raise ValueError("Push must have two usable commit SHAs.")
        git("cat-file", "-e", f"{commit}^{{commit}}")

    # Require the old head on this first-parent chain, not merely somewhere
    # in merged history. Otherwise the push range cannot be interpreted safely.
    history = git("rev-list", "--first-parent", after).splitlines()
    if before not in history:
        raise ValueError("Before commit is not on the pushed first-parent history.")

    selected = {"has_release": "false"}
    for commit in reversed(history[:history.index(before)]):
        parent = git("rev-parse", f"{commit}^1").strip()
        old = json.loads(git("show", f"{parent}:version.json"))["version"]
        new = json.loads(git("show", f"{commit}:version.json"))["version"]
        added = git("diff", "--no-renames", "--name-only", "--diff-filter=A",
                    parent, commit, "--", ".changes").splitlines()
        notes = [path for path in added if re.fullmatch(r"\.changes/v[^/]+\.md", path)]
        if old == new and not notes:
            continue

        release, reason = release_from_commits(parent, commit)
        if release is None:
            raise ValueError(f"Invalid release batch at {commit}: {reason}")
        version, _ = release
        if notes != [f".changes/v{version}.md"]:
            raise ValueError(f"Release batch at {commit} adds mismatched release notes.")
        selected = {"has_release": "true", "version": version,
                    "image_tag": "v" + version.replace("+", "_"),
                    "source_sha": commit, "before_sha": parent}
    return selected


def main():
    head = os.environ.get("RELEASE_AFTER", "")
    if version := os.environ.get("RELEASE_VERSION"):
        result = recover_release(head, version)
    else:
        result = detect_release(os.environ.get("RELEASE_BEFORE", ""), head)
    if path := os.environ.get("GITHUB_OUTPUT"):
        with Path(path).open("a", encoding="utf-8") as output:
            for key, value in result.items():
                output.write(f"{key}={value}\n")
    print(json.dumps(result))


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        print(f"Release detection failed: {error}", file=sys.stderr)
        sys.exit(1)
