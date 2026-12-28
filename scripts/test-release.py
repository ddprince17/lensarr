#!/usr/bin/env python3
"""Exercise both native test jobs and the shared publisher without registry credentials."""

import gzip
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent
IMAGE = "ghcr.io/example/lensarr"
SHA = "a" * 40
INDEX = "sha256:" + "b" * 64
DIGESTS = {"amd64": "sha256:" + "c" * 64, "arm64": "sha256:" + "d" * 64}

# Only Compose config reaches the real Docker CLI. Return descriptors in reverse order.
DOCKER = r"""#!/usr/bin/env bash
set -eu
echo "docker $*" >> calls
case "$1 $2" in
  'compose -f') exec "$DOCKER_CLI" "$@" ;;
  'image save') printf '%s archive of %s' "$ARCH" "$3" ;;
  'image inspect')
    if [[ "$FAIL/$ARCH" == platform/arm64 ]]; then ARCH=amd64; fi
    if [[ "$FAIL/$ARCH" == revision/arm64 ]]; then GITHUB_SHA=wrong; fi
    jq -n --arg arch "$ARCH" --arg sha "$GITHUB_SHA" --arg version "$VERSION" '
      {Os:"linux", Architecture:$arch, Config:{Labels:{
        "org.opencontainers.image.version":$version, "org.opencontainers.image.revision":$sha}}}' ;;
  'buildx imagetools')
    if [[ "$3 $4" == 'create --dry-run' ]]; then
      if [[ "$FAIL" == preflight ]]; then jq 'del(.manifests[0])' index.json; else cat index.json; fi
    elif [[ "$3" == inspect && "$6" == *json* ]]; then
      if [[ "$FAIL" == incomplete ]]; then jq 'del(.manifests[0])' index.json
      elif [[ "$FAIL" == replaced ]]; then jq '.manifests[0].digest = "wrong"' index.json
      else cat index.json; fi
    elif [[ "$3" == inspect ]]; then
      if [[ "$FAIL" == alias ]]; then echo wrong; else echo "$INDEX"; fi
    elif [[ "$3 $4" != 'create --tag' ]]; then exit 90; fi ;;
  'tag '*|'pull '*) ;;
  *) exit 90 ;;
esac
"""
GH = r"""#!/usr/bin/env bash
set -eu
echo "gh $*" >> calls
case "$1 $2" in
  'release create')
    [[ "$FAIL" != create ]] || exit 71
    for arg in "$@"; do
      if [[ -f "$arg" ]]; then cp "$arg" .; fi
    done ;;
  'release view')
    jq -n --argjson beta "$BETA" --arg pin "$IMAGE@$INDEX" --arg fail "$FAIL" '
      {isDraft:false, isPrerelease:$beta, body:$pin, assets:[
        {name:"compose.yaml"}, {name:"SHA256SUMS"}, {name:"lensarr-linux-amd64.tar.gz"},
        {name:"lensarr-linux-arm64.tar.gz"}]} |
        if $fail == "asset" then del(.assets[3]) else . end' ;;
  'api '*) if [[ "$FAIL" == wrong-tag ]]; then echo wrong; else echo "$GITHUB_SHA"; fi ;;
  *) exit 91 ;;
esac
"""


def exercise(*, beta=False, retry=False, preview=False, fail=""):
    version = "0.0.0-local" if preview else "0.2.0-beta.3" if beta else "0.1.1"
    channel = "beta" if beta else "latest"
    reference = "lensarr:check" if preview else f"{IMAGE}:{version}"
    with tempfile.TemporaryDirectory(prefix="lensarr-release-") as tmp:
        work = Path(tmp)
        for command, script in (("docker", DOCKER), ("gh", GH)):
            (work / command).write_text(script)
            (work / command).chmod(0o755)
        shutil.copy(ROOT / "compose.yaml", work)
        (work / "index.json").write_text(json.dumps({"digest": INDEX, "manifests": [
            {"digest": digest, "platform": {"os": "linux", "architecture": arch}}
            for arch, digest in reversed(DIGESTS.items())]}))
        (work / "scripts").mkdir()
        (work / "scripts/smoke-container.sh").write_text(
            'echo "smoke $ARCH $EXPECTED_VERSION $1" >> calls\n[[ "$FAIL/$ARCH" != smoke/arm64 ]]\n')
        env = {
            "PATH": tmp + os.pathsep + os.environ["PATH"], "HOME": tmp, "DOCKER_CLI": shutil.which("docker"),
            "IMAGE": IMAGE, "GITHUB_REPOSITORY": "Example/Lensarr", "GITHUB_SHA": SHA, "INDEX": INDEX,
            "BETA": json.dumps(beta), "CHANNEL": channel, "VERSION": version, "PUBLISHED": json.dumps(retry),
            "GITHUB_OUTPUT": "outputs", "GITHUB_STEP_SUMMARY": "summary", "FAIL": fail, "PUBLISH": json.dumps(not preview),
        }

        def run(script, **extra):
            return subprocess.run(["bash", str(ROOT / "scripts" / script)], cwd=work, env=env | extra,
                                  capture_output=True, text=True, timeout=30)

        for arch, digest in DIGESTS.items():
            result = run("test-container-image.sh", ARCH=arch, DIGEST="" if retry or preview else digest)
            calls = (work / "calls").read_text()
            if arch == "arm64" and fail in ("platform", "revision", "smoke"):
                assert result.returncode != 0 and calls.count("image save") == 1, calls
                assert ("smoke arm64" in calls) == (fail == "smoke")
                assert not (work / "artifacts/images/arm64.digest").exists()
                return
            assert result.returncode == 0, (calls, result.stderr)
            assert f"smoke {arch} {version} {reference}" in calls
            if not preview and not retry:
                assert f"docker pull {IMAGE}@{digest}" in calls and f"docker tag {IMAGE}@{digest} {reference}" in calls

        if preview:
            assert all(command not in calls for command in ["docker pull", "docker tag", "image save", "gh ", "buildx"])
            return
        if fail == "missing":
            (work / "artifacts/images/arm64.digest").unlink()
        if fail == "duplicate":
            (work / "artifacts/images/arm64.digest").write_text(DIGESTS["amd64"])
        result = run("publish-release.sh")
        calls = (work / "calls").read_text()
        promote = f"docker buildx imagetools create --tag {IMAGE}:{channel} {IMAGE}@{INDEX}"
        publish = f"docker buildx imagetools create --tag {reference} --tag {IMAGE}:sha-{SHA}"
        if fail:
            assert result.returncode != 0 and f"--tag {IMAGE}:{channel}" not in calls, calls
            assert not (work / "outputs").exists()
            if fail in ("missing", "duplicate", "preflight") or retry:
                assert "create --tag" not in calls
            if fail in ("missing", "duplicate", "preflight", "incomplete", "replaced", "alias") or retry:
                assert "gh release create" not in calls
            if fail == "wrong-tag":
                assert f"Wrong commit for v{version}" in result.stderr
            if fail == "create":
                assert result.returncode == 71 and "gh release create" in calls
            return

        assert result.returncode == 0, (calls, result.stderr)
        assert (work / "outputs").read_text().strip() == f"digest={INDEX}"
        assert f"gh api repos/Example/Lensarr/commits/v{version}" in calls
        assert calls.index("gh release view") < calls.index(promote)
        assert calls.splitlines()[-1].startswith(f"docker buildx imagetools inspect {IMAGE}:{channel} ")
        if retry:
            assert calls.count(f"docker pull {reference}") == 2 and calls.count("create --tag") == 1
            assert "gh release create" not in calls and "image save" not in calls
            return

        assert calls.index("smoke arm64") < calls.index(publish) < calls.index("gh release create ")
        create = next(line for line in calls.splitlines() if line.startswith(publish))
        assert all(f"{IMAGE}@{digest}" in create for digest in DIGESTS.values())
        assert f"gh release create v{version} --repo Example/Lensarr --target {SHA}" in calls
        assert (" --prerelease --latest=false " if beta else " --latest ") in calls
        notes = (work / "notes.md").read_text()
        assert reference in notes and f"{IMAGE}@{INDEX}" in notes
        assert reference in (work / "compose.yaml").read_text()
        for arch in DIGESTS:
            archive = work / f"lensarr-linux-{arch}.tar.gz"
            assert gzip.decompress(archive.read_bytes()) == f"{arch} archive of {reference}".encode()
        subprocess.run(["sha256sum", "-c", "SHA256SUMS"], cwd=work, check=True)
        (work / "lensarr-linux-amd64.tar.gz").unlink()
        subprocess.run(["sha256sum", "--check", "--ignore-missing", "SHA256SUMS"], cwd=work, check=True)


exercise(preview=True)
exercise()
exercise(beta=True)
exercise(retry=True)
for failure in ("platform", "revision", "smoke", "missing", "duplicate", "preflight", "incomplete",
                "replaced", "alias", "create", "asset", "wrong-tag"):
    exercise(fail=failure)
exercise(retry=True, fail="wrong-tag")
exercise(retry=True, fail="incomplete")
print("Native checks, stable, beta, retries, offline archives and publication failure cases passed.")
