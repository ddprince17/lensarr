#!/usr/bin/env bash
# Provider-neutral: run after restoring the Release test binaries and published app.
set -euo pipefail

lensarr_repository=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
lensarr_group=${1:?Usage: test-shard.sh core|representative [--print-filter]}
case "${2:-}" in
  ''|--print-filter|--list-tests) ;;
  *) echo "Unknown test-shard option: $2" >&2; exit 2 ;;
esac
case "$lensarr_group" in
  core) lensarr_operator='!~'; lensarr_separator='&' ;;
  representative) lensarr_operator='~'; lensarr_separator='|' ;;
  *) echo "Unknown test group: $lensarr_group" >&2; exit 2 ;;
esac

lensarr_filter=''
while IFS= read -r lensarr_class; do
  if [[ ! "$lensarr_class" =~ ^DavidHome\.Lensarr\.Tests\.[A-Za-z0-9_]+$ ]]; then
    echo "Invalid representative test class" >&2
    exit 2
  fi
  if [[ -n "$lensarr_filter" ]]; then
    lensarr_filter+=$lensarr_separator
  fi
  lensarr_filter+="FullyQualifiedName$lensarr_operator$lensarr_class."
done < "$lensarr_repository/tests/representative-test-classes.txt"
[[ -n "$lensarr_filter" ]]

if [[ "${2:-}" == '--print-filter' ]]; then
  printf '%s\n' "$lensarr_filter"
  exit 0
fi

# Static-web-assets manifests contain build-machine paths; fixtures use this checkout.
python3 - "$lensarr_repository" <<'PYTHON'
import json
from pathlib import Path
import sys

repository = Path(sys.argv[1])
manifest = repository / 'tests/DavidHome.Lensarr.Tests/bin/Release/net10.0/DavidHome.Lensarr.staticwebassets.runtime.json'
data = json.loads(manifest.read_text())
for index, content_root in enumerate(data['ContentRoots']):
    prefix, separator, suffix = content_root.partition('/src/DavidHome.Lensarr/')
    if not separator:
        raise SystemExit('Unexpected static web asset root in Release test artifacts')
    restored = repository / 'src/DavidHome.Lensarr' / suffix
    if not restored.is_dir():
        raise SystemExit('Missing restored static web assets: ' + str(restored))
    data['ContentRoots'][index] = str(restored) + '/'
manifest.write_text(json.dumps(data))
PYTHON

lensarr_discovery=()
if [[ "${2:-}" == '--list-tests' ]]; then
  lensarr_discovery=(--ListTests)
fi

dotnet vstest "$lensarr_repository/tests/DavidHome.Lensarr.Tests/bin/Release/net10.0/DavidHome.Lensarr.Tests.dll" \
  --Settings:"$lensarr_repository/tests/ci.runsettings" \
  --TestCaseFilter:"$lensarr_filter" \
  --Logger:'console;verbosity=normal' \
  --Logger:"trx;LogFileName=results-$lensarr_group.trx" \
  --ResultsDirectory:"$lensarr_repository/artifacts/tests/$lensarr_group" "${lensarr_discovery[@]}"
