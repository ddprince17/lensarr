#!/usr/bin/env python3
"""Validate GitVersion output against branch policy and published Git tags."""

import json
import os
from pathlib import Path
import re
import subprocess

version = json.loads(Path(os.environ["VERSION_FILE"]).read_text())["SemVer"]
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

tag = f"v{version}"
existing = subprocess.run(["git", "rev-parse", "--verify", f"refs/tags/{tag}^{{commit}}"], capture_output=True, text=True)
if existing.returncode == 0 and existing.stdout.strip() != commit:
    raise SystemExit(f"{tag} is already published for another commit. Merge/rebase the latest release history; published versions are never overwritten.")

# A hotfix from an older baseline must not downgrade the shared latest channel.
if stable:
    candidate = tuple(map(int, stable.groups()))
    tags = subprocess.check_output(["git", "tag", "--list"], text=True).splitlines()
    published = [tuple(map(int, match.groups())) for tag_name in tags
                 if (match := re.fullmatch(r"[vV]?(\d+)\.(\d+)\.(\d+)", tag_name))]
    if published and candidate < max(published):
        raise SystemExit("This stable version predates a published release. Update the branch from the latest stable history before publishing latest.")

with Path(os.environ["GITHUB_OUTPUT"]).open("a") as output:
    owner = repository.split('/')[0]
    output.write(f"image=ghcr.io/{owner}/lensarr\nversion={version}\nchannel={channel}\nenvironment={environment}\n")
print(f"GitVersion selected {version} for the {environment} channel.")
