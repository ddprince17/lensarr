#!/usr/bin/env bash
# Executed on the matching GitHub-hosted runner for each platform.
set -euo pipefail

[[ "$ARCH" == amd64 || "$ARCH" == arm64 ]] || { echo "Unexpected architecture $ARCH" >&2; exit 1; }
reference="$IMAGE:$VERSION"
case "$PUBLISH/$PUBLISHED" in
  false/false)
    # Pull requests use the local Buildx output and have no registry credentials.
    reference=lensarr:check
    ;;
  true/false)
    [[ "$DIGEST" =~ ^sha256:[a-f0-9]{64}$ ]] || { echo "Missing $ARCH build digest" >&2; exit 1; }
    docker pull "$IMAGE@$DIGEST"
    docker tag "$IMAGE@$DIGEST" "$reference"
    ;;
  true/true)
    # On retries, test the image Docker selects from the existing shared tag.
    docker pull "$reference"
    ;;
  *) echo 'Invalid publication state.' >&2; exit 1 ;;
esac

docker image inspect "$reference" --format '{{json .}}' |
  jq -e --arg arch "$ARCH" --arg sha "$GITHUB_SHA" --arg version "$VERSION" '
    .Os == "linux" and .Architecture == $arch and
    .Config.Labels."org.opencontainers.image.revision" == $sha and
    .Config.Labels."org.opencontainers.image.version" == $version
  ' >/dev/null
EXPECTED_VERSION="$VERSION" bash scripts/smoke-container.sh "$reference"
echo "Verified linux/$ARCH, $VERSION at $GITHUB_SHA."

if [[ "$PUBLISH/$PUBLISHED" == true/false ]]; then
  mkdir -p artifacts/images
  docker image save "$reference" | gzip -1 > "artifacts/images/lensarr-linux-$ARCH.tar.gz"
  printf '%s\n' "$DIGEST" > "artifacts/images/$ARCH.digest"
fi
