#!/usr/bin/env bash
# Default to business-logic unit tests. Optional suites require an explicit profile.
set -euo pipefail
lensarr_repository=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
exec python3 "$lensarr_repository/scripts/test-profile.py" "$@"
