#!/usr/bin/env bash
set -euo pipefail

image=${1:?Supply the built image}
: "${EXPECTED_VERSION:?Supply the expected GitVersion SemVer}"
container=$(docker run --detach --publish 127.0.0.1:0:8080 \
  --read-only --tmpfs /tmp --cap-drop ALL --security-opt no-new-privileges:true "$image")
cleanup() {
  status=$?
  if (( status != 0 )); then docker logs "$container" || true; fi
  docker rm --force --volumes "$container" >/dev/null
}
trap cleanup EXIT

port=$(docker port "$container" 8080/tcp | head -n 1)
# Docker may accept the connection and then reset it before Kestrel starts listening.
ready=$(curl --fail --silent --show-error --retry 30 --retry-all-errors --retry-delay 2 --retry-max-time 90 "http://$port/ready")
printf '%s' "$ready" | python3 -c 'import json,sys; assert json.load(sys.stdin)["ready"] is True'
health=$(curl --fail --silent --show-error --retry 30 --retry-all-errors --retry-delay 2 --retry-max-time 90 "http://$port/health")
printf '%s' "$health" | python3 -c 'import json,os,sys; result=json.load(sys.stdin); assert result["status"] == "healthy"; assert result["version"] == os.environ["EXPECTED_VERSION"], result'
