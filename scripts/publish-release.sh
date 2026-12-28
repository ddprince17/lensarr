#!/usr/bin/env bash
# Publish one index after both native runners have passed their tests.
set -euo pipefail

[[ "$PUBLISHED" == true || "$PUBLISHED" == false ]] || { echo 'Missing publication state.' >&2; exit 1; }
[[ "$CHANNEL" == latest || "$CHANNEL" == beta ]] || { echo 'Invalid release channel.' >&2; exit 1; }
tag="v$VERSION"
reference="$IMAGE:$VERSION"
commit_image="$IMAGE:sha-$GITHUB_SHA"
assets=artifacts/images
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
  gh release view "$tag" --repo "$GITHUB_REPOSITORY" --json isDraft,isPrerelease,assets,body |
    jq -e --argjson beta "$prerelease" --arg pin "$IMAGE@$digest" '
      .isDraft == false and .isPrerelease == $beta and (.body | contains($pin)) and
      ([.assets[].name] | contains(["SHA256SUMS", "compose.yaml",
        "lensarr-linux-amd64.tar.gz", "lensarr-linux-arm64.tar.gz"]))
    ' >/dev/null
}

verify_alias() {
  local actual
  actual=$(docker buildx imagetools inspect "$1" --format '{{.Manifest.Digest}}')
  [[ "$actual" == "$digest" ]] || { echo "Wrong image index for $1" >&2; exit 1; }
}

verify_platforms() {
  jq -e --arg amd64 "${amd64:-}" --arg arm64 "${arm64:-}" '
    (.manifests | sort_by(.platform.architecture)) as $images |
    ($images | map(.platform.os + "/" + .platform.architecture)) == ["linux/amd64", "linux/arm64"] and
    ($amd64 == "" or [$images[].digest] == [$amd64, $arm64])
  ' >/dev/null || { echo "Unexpected platform manifests for $reference" >&2; exit 1; }
}

if [[ "$PUBLISHED" == false ]]; then
  amd64=$(<"$assets/amd64.digest")
  arm64=$(<"$assets/arm64.digest")
  for arch in amd64 arm64; do
    [[ "${!arch}" =~ ^sha256:[a-f0-9]{64}$ && -s "$assets/lensarr-linux-$arch.tar.gz" ]] ||
      { echo "Missing tested image for $arch" >&2; exit 1; }
  done
  [[ "$amd64" != "$arm64" ]] || { echo 'Duplicate platform digest.' >&2; exit 1; }
  sed "s|ghcr.io/ddprince17/lensarr:latest|$reference|g" compose.yaml > "$assets/compose.yaml"
  docker compose -f "$assets/compose.yaml" config --format json |
    jq -e --arg image "$reference" '.services.lensarr | .image == $image and .platform == null' >/dev/null
  (cd "$assets" && sha256sum compose.yaml lensarr-linux-amd64.tar.gz lensarr-linux-arm64.tar.gz > SHA256SUMS)

  sources=(
    --annotation "index:org.opencontainers.image.source=https://github.com/$GITHUB_REPOSITORY"
    --annotation "index:org.opencontainers.image.description=Self-hosted viewing reports and reviewed library cleanup for Plex and Jellyfin."
    --annotation "index:org.opencontainers.image.version=$VERSION"
    --annotation "index:org.opencontainers.image.revision=$GITHUB_SHA"
    "$IMAGE@$amd64" "$IMAGE@$arm64"
  )
  docker buildx imagetools create --dry-run "${sources[@]}" | verify_platforms
  docker buildx imagetools create --tag "$reference" --tag "$commit_image" "${sources[@]}"
fi

# Read the published index directly from the registry on both new releases and retries.
index=$(docker buildx imagetools inspect "$reference" --format '{{json .Manifest}}')
verify_platforms <<< "$index"
digest=$(jq -er '.digest | select(test("^sha256:[a-f0-9]{64}$"))' <<< "$index")
verify_alias "$commit_image"

if [[ "$PUBLISHED" == false ]]; then
  cat > "$assets/notes.md" <<EOF
Lensarr shows what people watch on Plex and Jellyfin, helps you protect favorites and lets you review files before reclaiming space. Deletion starts disabled.

## Install on Linux AMD64 or ARM64

[Docker run, Compose and first sign-in](https://github.com/$GITHUB_REPOSITORY/blob/$tag/README.md#run-in-docker) · [Using Lensarr](https://github.com/$GITHUB_REPOSITORY/blob/$tag/docs/user-guide.md)

Both architectures use the same tags. Docker selects the image for your host automatically.

For Compose, download \`compose.yaml\` below and run \`docker compose up -d\` in the same directory. Open [Lensarr](http://localhost:8080) on the Docker host and create the administrator account.

- Pull this version with \`docker pull $reference\`
- Pin the multi-platform image with \`$IMAGE@$digest\`
- Upgrading? Stop Lensarr and back up the entire \`/data\` volume, including its keys, before replacing the container.

### Install without a registry connection

Download \`compose.yaml\`, \`SHA256SUMS\` and the archive for the Docker host. Use \`lensarr-linux-amd64.tar.gz\` for x86-64 or \`lensarr-linux-arm64.tar.gz\` for 64-bit ARM. Save these three files in a new directory and run

\`\`\`sh
sha256sum --check --ignore-missing SHA256SUMS &&
docker load --input lensarr-linux-*.tar.gz &&
docker compose up -d --pull never
\`\`\`
EOF
  # GitHub creates the tag on the tested commit when it publishes the release.
  gh release create "$tag" --repo "$GITHUB_REPOSITORY" --target "$GITHUB_SHA" \
    --title "Lensarr $VERSION" --notes-file "$assets/notes.md" --generate-notes "${flags[@]}" \
    "$assets/compose.yaml" "$assets/lensarr-linux-amd64.tar.gz" "$assets/lensarr-linux-arm64.tar.gz" "$assets/SHA256SUMS"
fi

# A retry can restore the channel without rebuilding or replacing a published version.
verify_release
docker buildx imagetools create --tag "$IMAGE:$CHANNEL" "$IMAGE@$digest"
verify_alias "$IMAGE:$CHANNEL"
printf 'digest=%s\n' "$digest" >> "$GITHUB_OUTPUT"
printf '[Lensarr %s](https://github.com/%s/releases/tag/%s) · %s · %s · linux/amd64 and linux/arm64\n' \
  "$VERSION" "$GITHUB_REPOSITORY" "$tag" "$reference" "$digest" >> "$GITHUB_STEP_SUMMARY"
