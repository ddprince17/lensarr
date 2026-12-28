#!/usr/bin/env python3
"""Validate GitVersion output against branch policy and published Git tags."""

import json
import os
from pathlib import Path
import re
import subprocess

calculation = json.loads(Path(os.environ["VERSION_FILE"]).read_text())
version = calculation["SemVer"]
branch = os.environ["GITHUB_REF_NAME"]
commit = os.environ["GITHUB_SHA"]
repository = os.environ["GITHUB_REPOSITORY"].lower()

stable = re.fullmatch(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)", version)
beta = re.fullmatch(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)-beta\.(0|[1-9]\d*)", version)
if branch == "main" or branch.startswith("hotfix/"):
    if not stable:
        raise SystemExit(f"{branch} must produce a final GitVersion SemVer; received {version}")
    channel, environment = "latest", "production"
elif branch.startswith("release/"):
    if not beta:
        raise SystemExit(f"{branch} must produce a beta GitVersion SemVer; received {version}")
    channel, environment = "beta", "beta"
else:
    raise SystemExit("Only main, release/* and hotfix/* may publish images.")

if not re.fullmatch(r"[0-9a-f]{40,64}", commit) or not re.fullmatch(r"[a-z0-9_.-]+/[a-z0-9_.-]+", repository):
    raise SystemExit("Invalid source commit or repository identity.")
if calculation["Sha"] != commit or subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() != commit:
    raise SystemExit("GitVersion and the checked-out source must match the workflow commit.")

tag = f"v{version}"
tags = subprocess.check_output(["git", "tag", "--list"], text=True).splitlines()
already_published = tag in tags
if already_published and subprocess.check_output(["git", "rev-parse", f"refs/tags/{tag}^{{commit}}"], text=True).strip() != commit:
    raise SystemExit(f"{tag} is already published for another commit. Merge/rebase the latest release history; published versions are never overwritten.")

# A stale workflow rerun or an older branch must never downgrade a channel.
candidate = tuple(map(int, (stable or beta).groups()))
pattern = r"[vV]?(\d+)\.(\d+)\.(\d+)" + (r"-beta\.(\d+)" if beta else "")
published = [tuple(map(int, match.groups())) for tag_name in tags
             if (match := re.fullmatch(pattern, tag_name))]
if published and candidate < max(published):
    raise SystemExit(f"This version predates a published release on {channel}. Update the branch before publishing.")

with Path(os.environ["GITHUB_OUTPUT"]).open("a") as output:
    owner = repository.split('/')[0]
    output.write(f"image=ghcr.io/{owner}/lensarr\nversion={version}\nchannel={channel}\nenvironment={environment}\n")
    output.write(f"published={str(already_published).lower()}\n")
print(f"GitVersion selected {version} for the {environment} channel.")
