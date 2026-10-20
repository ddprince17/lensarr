#!/usr/bin/env bash
set -euo pipefail

: "${LIBRARY_IMAGE:?Supply the tested image digest}"
: "${EXPECTED_VERSION:?Supply the tested GitVersion SemVer}"
: "${DEPLOY_ENVIRONMENT:?Supply production or beta}"
case "$DEPLOY_ENVIRONMENT" in
  production) default_project=library-lens; default_port=8080; channel=latest ;;
  beta) default_project=library-lens-beta; default_port=8081; channel=beta ;;
  *) printf 'Unsupported deployment environment.\n' >&2; exit 1 ;;
esac
if [[ ! "$LIBRARY_IMAGE" =~ ^ghcr\.io/[a-z0-9_.-]+/[a-z0-9_.-]+@sha256:[a-f0-9]{64}$ ]]; then
  printf 'Deployment requires the tested GHCR image digest.\n' >&2
  exit 1
fi

export LIBRARY_DEPLOY_PROJECT=${LIBRARY_DEPLOY_PROJECT:-$default_project}
export LIBRARY_DATA_VOLUME=${LIBRARY_DATA_VOLUME:-${LIBRARY_DEPLOY_PROJECT}_library-data}
export LIBRARY_PORT=${LIBRARY_PORT:-$default_port}
export LIBRARY_SECURE_COOKIES=${LIBRARY_SECURE_COOKIES:-false}
export LIBRARY_APPLICATION_URL=${LIBRARY_APPLICATION_URL:-}
export LIBRARY_SYNC_HISTORY_RETENTION_DAYS=${LIBRARY_SYNC_HISTORY_RETENTION_DAYS:-30}
if [[ ! "$LIBRARY_SYNC_HISTORY_RETENTION_DAYS" =~ ^[0-9]{1,4}$ ]] || \
  (( 10#$LIBRARY_SYNC_HISTORY_RETENTION_DAYS < 1 || 10#$LIBRARY_SYNC_HISTORY_RETENTION_DAYS > 3650 )); then
  printf 'Sync history retention must be an integer from 1 to 3650 days.\n' >&2
  exit 1
fi
if [[ ! "$LIBRARY_DEPLOY_PROJECT" =~ ^[a-z0-9][a-z0-9_-]*$ || ! "$LIBRARY_PORT" =~ ^[0-9]{1,5}$ ]] || \
  (( 10#$LIBRARY_PORT < 1 || 10#$LIBRARY_PORT > 65535 )); then
  printf 'Invalid deployment project or host port.\n' >&2
  exit 1
fi

# An older job can reach an environment after a newer publication. It must not
# replace the current channel with its older, otherwise valid image digest.
channel_image="${LIBRARY_IMAGE%@*}:$channel"
docker pull "$channel_image" >/dev/null
digests=$(docker image inspect "$channel_image" --format '{{json .RepoDigests}}')
current=$(printf '%s' "$digests" | python3 -c 'import json,os,sys; print("true" if os.environ["LIBRARY_IMAGE"] in json.load(sys.stdin) else "false")')
if [[ "$current" != true ]]; then
  printf 'A newer %s image superseded this deployment; no container changes were made.\n' "$channel"
  exit 0
fi

docker compose --project-name "$LIBRARY_DEPLOY_PROJECT" -f compose.deploy.yaml pull
docker compose --project-name "$LIBRARY_DEPLOY_PROJECT" -f compose.deploy.yaml up --detach --no-build --wait --wait-timeout 120
health=$(curl --fail --silent --show-error --retry 30 --retry-connrefused --retry-delay 2 --retry-max-time 90 "http://127.0.0.1:$LIBRARY_PORT/health")
printf '%s' "$health" | python3 -c 'import json,os,sys; result=json.load(sys.stdin); assert result["status"] == "healthy"; assert result["version"] == os.environ["EXPECTED_VERSION"], result'
printf 'Deployed %s to %s using volume %s.\n' "$EXPECTED_VERSION" "$LIBRARY_DEPLOY_PROJECT" "$LIBRARY_DATA_VOLUME"
