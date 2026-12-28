#!/usr/bin/env bash
# The serialized publish job supplies validated GitVersion output and a full checkout.
set -euo pipefail

[[ "$PUBLISHED" == true || "$PUBLISHED" == false ]] || { echo 'Missing publication state.' >&2; exit 1; }
[[ "$CHANNEL" == latest || "$CHANNEL" == beta ]] || { echo 'Invalid release channel.' >&2; exit 1; }
tag="v$VERSION"
reference="$IMAGE:$VERSION"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
prerelease=false
flags=(--latest)
if [[ "$CHANNEL" == beta ]]; then
  prerelease=true
  flags=(--prerelease --latest=false)
fi

verify_release() {
  local commit
  commit=$(gh api "repos/$GITHUB_REPOSITORY/commits/$tag" --jq .sha)
  [[ "$commit" == "$GITHUB_SHA" ]] || { echo "Wrong commit for $tag" >&2; exit 1; }
  gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json isDraft,isPrerelease,assets |
    jq -e --argjson beta "$prerelease" '
      .isDraft == false and .isPrerelease == $beta and
      ([.assets[].name] | contains(["SHA256SUMS", "compose.yaml", "lensarr-linux-amd64.tar.gz"]))
    ' >/dev/null
}

if [[ "$PUBLISHED" == true ]]; then
  # A retry can repair the moving channel. Never rebuild or replace a published version.
  verify_release
  docker pull "$reference"
else
  docker tag lensarr:check "$reference"
fi

docker image inspect "$reference" --format '{{json .Config.Labels}}' |
  jq -e --arg sha "$GITHUB_SHA" --arg version "$VERSION" '
    ."org.opencontainers.image.revision" == $sha and ."org.opencontainers.image.version" == $version
  ' >/dev/null
EXPECTED_VERSION="$VERSION" bash scripts/smoke-container.sh "$reference"

if [[ "$PUBLISHED" == false ]]; then
  # Keep the offline install and the registry install on the exact same image.
  docker image save "$reference" | gzip -1 > "$work/lensarr-linux-amd64.tar.gz"
  sed "s|ghcr.io/ddprince17/lensarr:latest|$reference|g" compose.yaml > "$work/compose.yaml"
  [[ "$(docker compose -f "$work/compose.yaml" config --images)" == "$reference" ]]
  (cd "$work" && sha256sum compose.yaml lensarr-linux-amd64.tar.gz > SHA256SUMS)
  docker tag "$reference" "$IMAGE:sha-$GITHUB_SHA"
  docker push "$IMAGE:sha-$GITHUB_SHA"
  docker push "$reference"
fi

digest=$(docker image inspect "$reference" --format '{{json .RepoDigests}}' |
  jq -er --arg prefix "$IMAGE@" 'map(select(startswith($prefix))) | first | split("@")[1]')
[[ "$digest" =~ ^sha256:[a-f0-9]{64}$ ]] || { echo "Missing registry digest for $reference" >&2; exit 1; }

if [[ "$PUBLISHED" == false ]]; then
  cat > "$work/notes.md" <<EOF
Lensarr shows what people watch on Plex and Jellyfin, helps you protect favorites and lets you review files before reclaiming space. Deletion starts disabled.

## Install on Linux AMD64

[Docker run, Compose and first sign-in](https://github.com/$GITHUB_REPOSITORY/blob/$tag/README.md#run-in-docker) · [Using Lensarr](https://github.com/$GITHUB_REPOSITORY/blob/$tag/docs/user-guide.md)

For Compose, download \`compose.yaml\` below and run \`docker compose up -d\` in the same directory. Open [Lensarr](http://localhost:8080) on the Docker host and create the administrator account.

- Pull this version with \`docker pull $reference\`
- Pin the exact image with \`$IMAGE@$digest\`
- Upgrading? Stop Lensarr and back up the entire \`/data\` volume, including its keys, before replacing the container.

### Install without a registry connection

Download all three assets into one folder and run

\`\`\`sh
sha256sum -c SHA256SUMS
docker load --input lensarr-linux-amd64.tar.gz
docker compose up -d --pull never
\`\`\`
EOF
  # GitHub creates the tag on the tested commit when it publishes the release.
  gh release create "$tag" --repo "$GITHUB_REPOSITORY" --target "$GITHUB_SHA" \
    --title "Lensarr $VERSION" --notes-file "$work/notes.md" --generate-notes "${flags[@]}" \
    "$work/compose.yaml" "$work/lensarr-linux-amd64.tar.gz" "$work/SHA256SUMS"
  verify_release
fi

docker tag "$reference" "$IMAGE:$CHANNEL"
docker push "$IMAGE:$CHANNEL"
printf 'digest=%s\n' "$digest" >> "$GITHUB_OUTPUT"
printf '[Lensarr %s](https://github.com/%s/releases/tag/%s) · %s · %s\n' \
  "$VERSION" "$GITHUB_REPOSITORY" "$tag" "$reference" "$digest" >> "$GITHUB_STEP_SUMMARY"
