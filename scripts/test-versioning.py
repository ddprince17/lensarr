#!/usr/bin/env python3
"""Exercise real GitVersion calculations in disposable repositories, without publishing."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT = Path(__file__).resolve().parent.parent
# Keep the CLI home used by dotnet tool restore so GitVersion's shim is available.
environment = dict(os.environ)
for key in list(environment):
    if key.startswith(("GITHUB_", "GITLAB_", "CI_", "GITVERSION_")):
        environment.pop(key)
environment["DOTNET_ROLL_FORWARD"] = "Major"
environment["DO_NOT_TRACK"] = "1"

def command(args, cwd=ROOT, *, expected=0, extra_environment=None):
    result = subprocess.run(args, cwd=cwd, env=environment | (extra_environment or {}), text=True,
                            capture_output=True, timeout=120)
    if result.returncode != expected:
        raise AssertionError(f"{args} exited {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout

if "--restore" in sys.argv:
    command(["dotnet", "tool", "restore", "--tool-manifest", str(ROOT / ".config/dotnet-tools.json")])

with tempfile.TemporaryDirectory(prefix="lensarr-version-") as temporary:
    repository = Path(temporary)
    shutil.copy(ROOT / "GitVersion.yml", repository)

    def git(*args):
        return command(["git", *args], repository).strip()

    def version():
        output = command(["dotnet", "tool", "run", "dotnet-gitversion", "--", "--target-path", str(repository),
                          "--config", str(repository / "GitVersion.yml"), "--no-fetch", "--output", "json"])
        return json.loads(output)["SemVer"]

    def commit(message):
        git("commit", "--allow-empty", "-m", message)

    def expect(value):
        actual = version()
        assert actual == value, (actual, value)
        print(f"{git('branch', '--show-current')}: {actual}")

    git("init", "-b", "main")
    git("config", "user.email", "version-test@example.invalid")
    git("config", "user.name", "Versioning fixture")
    commit("Initial history")
    expect("0.1.0")
    git("tag", "v0.1.0")

    # Branch policy applies even if release creation points at a stable tag.
    git("checkout", "-b", "release/0.2.0")
    assert "-beta." in version(), "A release branch at a stable ancestor must still be beta"
    commit("Prepare next release")
    first_beta = version()
    assert first_beta.startswith("0.2.0-beta."), first_beta
    commit("Beta correction")
    next_beta = version()
    assert next_beta.startswith("0.2.0-beta.") and next_beta != first_beta, (first_beta, next_beta)
    git("tag", "v" + next_beta)
    expect(next_beta)  # Retrying one published commit does not create a new version.
    commit("Second beta correction")
    assert version() != next_beta

    git("checkout", "main")
    commit("Stable correction")
    expect("0.1.1")
    git("tag", "v0.1.1")
    expect("0.1.1")
    commit("Another stable correction")
    expect("0.1.2")
    git("tag", "v0.1.2")

    git("merge", "--no-ff", "release/0.2.0", "-m", "Merge release/0.2.0")
    expect("0.2.0")
    git("tag", "v0.2.0")

    git("checkout", "-b", "hotfix/0.2.1")
    commit("Production correction")
    expect("0.2.1")
    git("tag", "v0.2.1")
    expect("0.2.1")
    commit("Follow-up production correction")
    expect("0.2.2")
    git("tag", "v0.2.2")
    git("checkout", "main")
    git("merge", "--no-ff", "hotfix/0.2.1", "-m", "Merge hotfix/0.2.1")
    expect("0.2.3")
    git("tag", "v0.2.3")
    commit("New main change")
    expect("0.2.4")
    git("tag", "v0.2.4")
    git("checkout", "-b", "hotfix/small-correction")
    commit("Single hotfix commit")
    expect("0.2.5")
    git("tag", "v0.2.5")
    git("checkout", "main")
    git("merge", "--no-ff", "hotfix/small-correction", "-m", "Merge hotfix/small-correction")
    expect("0.2.6")
    git("checkout", "-b", "release/next")
    assert version().startswith("0.3.0-beta."), version()
    git("checkout", "main")

    # The publication guard rejects a beta on stable and immutable tag collisions.
    output = repository / "outputs"
    version_file = repository / "version.json"
    args = ["python3", str(ROOT / "scripts/prepare-release.py")]
    release_environment = {"VERSION_FILE": str(version_file), "GITHUB_OUTPUT": str(output),
                           "GITHUB_REF_NAME": "main", "GITHUB_SHA": git("rev-parse", "HEAD"),
                           "GITHUB_REPOSITORY": "Example/Repository-With-Another-Name"}
    def write_version(semver, sha=release_environment["GITHUB_SHA"]):
        version_file.write_text(json.dumps({"SemVer": semver, "Sha": sha}))

    write_version("0.2.6")
    command(args, repository, extra_environment=release_environment)
    assert "image=ghcr.io/example/lensarr" in output.read_text()
    assert "published=false" in output.read_text()
    write_version("0.2.6", "0" * 40)
    command(args, repository, expected=1, extra_environment=release_environment)
    write_version("0.2.6-beta.1")
    command(args, repository, expected=1, extra_environment=release_environment)
    write_version("0.2.2")
    command(args, repository, expected=1, extra_environment=release_environment)
    git("tag", "v0.2.6")
    write_version("0.2.6")
    command(args, repository, extra_environment=release_environment)
    assert "published=true" in output.read_text()
    git("tag", "v0.3.0-beta.2")
    write_version("0.3.0-beta.1")
    command(args, repository, expected=1, extra_environment=release_environment | {"GITHUB_REF_NAME": "release/next"})
    git("tag", "v1.0.0")
    write_version("0.2.6")
    command(args, repository, expected=1, extra_environment=release_environment)

print("GitVersion branch, progression, merge, retry and publication safeguards passed.")
