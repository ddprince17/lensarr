#!/usr/bin/env bash
set -euo pipefail

: "${LENSARR_IMAGE:?Supply the tested image digest}"
: "${EXPECTED_VERSION:?Supply the tested GitVersion SemVer}"
: "${DEPLOY_ENVIRONMENT:?Supply production or beta}"
case "$DEPLOY_ENVIRONMENT" in
  production) default_project=lensarr; default_port=8080; channel=latest ;;
  beta) default_project=lensarr-beta; default_port=8081; channel=beta ;;
  *) printf 'Unsupported deployment environment.\n' >&2; exit 1 ;;
esac
if [[ ! "$LENSARR_IMAGE" =~ ^ghcr\.io/[a-z0-9_.-]+/[a-z0-9_.-]+@sha256:[a-f0-9]{64}$ ]]; then
  printf 'Deployment requires the tested GHCR image digest.\n' >&2
  exit 1
fi

export LENSARR_DEPLOY_PROJECT=${LENSARR_DEPLOY_PROJECT:-$default_project}
export LENSARR_DATA_VOLUME=${LENSARR_DATA_VOLUME:-${LENSARR_DEPLOY_PROJECT}-data}
export LENSARR_PORT=${LENSARR_PORT:-$default_port}
export LENSARR_SECURE_COOKIES=${LENSARR_SECURE_COOKIES:-false}
export LENSARR_APPLICATION_URL=${LENSARR_APPLICATION_URL:-}
export LENSARR_SYNC_HISTORY_RETENTION_DAYS=${LENSARR_SYNC_HISTORY_RETENTION_DAYS:-30}
if [[ ! "$LENSARR_SYNC_HISTORY_RETENTION_DAYS" =~ ^[0-9]{1,4}$ ]] || \
  (( 10#$LENSARR_SYNC_HISTORY_RETENTION_DAYS < 1 || 10#$LENSARR_SYNC_HISTORY_RETENTION_DAYS > 3650 )); then
  printf 'Sync history retention must be an integer from 1 to 3650 days.\n' >&2
  exit 1
fi
if [[ ! "$LENSARR_DEPLOY_PROJECT" =~ ^[a-z0-9][a-z0-9_-]*$ || ! "$LENSARR_PORT" =~ ^[0-9]{1,5}$ ]] || \
  (( 10#$LENSARR_PORT < 1 || 10#$LENSARR_PORT > 65535 )); then
  printf 'Invalid deployment project or host port.\n' >&2
  exit 1
fi

# An older job can reach an environment after a newer publication. It must not
# replace the current channel with its older, otherwise valid image digest.
channel_image="${LENSARR_IMAGE%@*}:$channel"
# Compare the registry index, independently of the local Docker engine's platform.
current=$(docker buildx imagetools inspect "$channel_image" --format '{{.Manifest.Digest}}')
if [[ ! "$current" =~ ^sha256:[a-f0-9]{64}$ ]]; then
  echo "Cannot determine the current digest for $channel_image." >&2
  exit 1
fi
if [[ "${LENSARR_IMAGE#*@}" != "$current" ]]; then
  printf 'A newer %s image superseded this deployment; no container changes were made.\n' "$channel"
  exit 0
fi

docker compose --project-name "$LENSARR_DEPLOY_PROJECT" -f compose.deploy.yaml pull
docker compose --project-name "$LENSARR_DEPLOY_PROJECT" -f compose.deploy.yaml up --detach --no-build --wait --wait-timeout 120
ready=$(curl --fail --silent --show-error --retry 30 --retry-all-errors --retry-delay 2 --retry-max-time 90 "http://127.0.0.1:$LENSARR_PORT/ready")
printf '%s' "$ready" | python3 -c 'import json,sys; assert json.load(sys.stdin)["ready"] is True'
health=$(curl --fail --silent --show-error --retry 30 --retry-all-errors --retry-delay 2 --retry-max-time 90 "http://127.0.0.1:$LENSARR_PORT/health")
printf '%s' "$health" | python3 -c 'import json,os,sys; result=json.load(sys.stdin); assert result["status"] == "healthy"; assert result["version"] == os.environ["EXPECTED_VERSION"], result'
printf 'Deployed %s to %s using volume %s.\n' "$EXPECTED_VERSION" "$LENSARR_DEPLOY_PROJECT" "$LENSARR_DATA_VOLUME"
