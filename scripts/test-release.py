#!/usr/bin/env python3
"""Exercise the publisher with fake network commands and the real Compose parser."""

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
DIGEST = "sha256:" + "b" * 64

# No network or credentials. Only Compose config reaches the real Docker CLI.
DOCKER = r"""#!/usr/bin/env bash
set -eu
echo "docker $*" >> calls
case "$1 $2" in
  'compose -f') exec "$DOCKER_CLI" "$@" ;;
  'image save') printf 'archive of %s' "$3" ;;
  'image inspect')
    if [[ "$5" == *RepoDigests* ]]; then
      echo "[\"$IMAGE@$DIGEST\"]"
    else
      echo "{\"org.opencontainers.image.version\":\"$VERSION\",\"org.opencontainers.image.revision\":\"$GITHUB_SHA\"}"
    fi ;;
  'push '*|'tag '*|'pull '*) ;;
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
    printf '{"isDraft":false,"isPrerelease":%s,"assets":[{"name":"compose.yaml"},{"name":"lensarr-linux-amd64.tar.gz"},{"name":"SHA256SUMS"}]}' "$BETA" ;;
  'api '*) if [[ "$FAIL" == wrong-tag ]]; then echo wrong; else echo "$GITHUB_SHA"; fi ;;
  *) exit 91 ;;
esac
"""

def exercise(*, beta=False, retry=False, fail=""):
    version = "0.2.0-beta.3" if beta else "0.1.0"
    channel = "beta" if beta else "latest"
    reference = f"{IMAGE}:{version}"
    with tempfile.TemporaryDirectory(prefix="lensarr-release-") as tmp:
        work = Path(tmp)
        for command, script in (("docker", DOCKER), ("gh", GH)):
            (work / command).write_text(script)
            (work / command).chmod(0o755)
        shutil.copy(ROOT / "compose.yaml", work)
        (work / "scripts").mkdir()
        (work / "scripts/smoke-container.sh").write_text(
            'echo "smoke $EXPECTED_VERSION $1" >> calls\n[[ "$FAIL" != smoke ]]\n')
        env = {
            "PATH": tmp + os.pathsep + os.environ["PATH"], "HOME": tmp, "DOCKER_CLI": shutil.which("docker"),
            "IMAGE": IMAGE, "GITHUB_REPOSITORY": "Example/Lensarr", "GITHUB_SHA": SHA, "DIGEST": DIGEST,
            "BETA": json.dumps(beta), "CHANNEL": channel, "VERSION": version, "PUBLISHED": json.dumps(retry),
            "GITHUB_OUTPUT": "outputs", "GITHUB_STEP_SUMMARY": "summary", "FAIL": fail,
        }
        result = subprocess.run(["bash", str(ROOT / "scripts/publish-release.sh")], cwd=work, env=env,
                                capture_output=True, text=True, timeout=30)
        calls = (work / "calls").read_text()
        if fail:
            assert result.returncode != 0 and f"docker push {IMAGE}:{channel}" not in calls, calls
            if fail == "wrong-tag":
                assert f"Wrong commit for v{version}" in result.stderr
            if fail == "create":
                assert result.returncode == 71 and "gh release create" in calls
            if fail == "smoke":
                assert f"smoke {version} {reference}" in calls
            if fail == "smoke" or retry:
                assert "docker push" not in calls and "gh release create" not in calls, calls
            return
        assert result.returncode == 0, (calls, result.stderr)
        assert f"smoke {version} {reference}" in calls
        assert (work / "outputs").read_text().strip() == f"digest={DIGEST}"
        assert f"gh api repos/Example/Lensarr/commits/v{version}" in calls
        assert calls.endswith(f"docker push {IMAGE}:{channel}\n")
        if retry:
            assert f"docker pull {reference}" in calls and calls.count("docker push") == 1
            assert "gh release create" not in calls and "image save" not in calls
            return
        assert calls.index("smoke ") < calls.index("docker push ") < calls.index("gh release create ")
        assert f"docker push {IMAGE}:sha-{SHA}" in calls and f"docker push {reference}" in calls
        assert f"gh release create v{version} --repo Example/Lensarr --target {SHA}" in calls
        assert (" --prerelease --latest=false " if beta else " --latest ") in calls
        assert reference in (work / "notes.md").read_text() and DIGEST in (work / "notes.md").read_text()
        assert gzip.decompress((work / "lensarr-linux-amd64.tar.gz").read_bytes()) == f"archive of {reference}".encode()
        subprocess.run(["sha256sum", "-c", "SHA256SUMS"], cwd=work, check=True)


exercise()
exercise(beta=True)
exercise(retry=True)
exercise(fail="smoke")
exercise(fail="create")
exercise(retry=True, fail="wrong-tag")
print("Stable, beta, retry, smoke failure, publication failure and tag mismatch passed.")
