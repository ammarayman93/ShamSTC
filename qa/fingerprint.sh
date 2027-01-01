#!/usr/bin/env bash
set -euo pipefail
cd "C:/Users/almed/source/repos/ammarayman93/ShamSTC"
ts="$(date +%Y%m%d-%H%M%S)"
fp=$(find . -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.tsx' -o -name '*.ts' -o -name '*.jsx' -o -name '*.js' -o -name '*.sql' -o -name '*.md' \) \
  -not -path './bin/*' -not -path './obj/*' -not -path '*/bin/*' -not -path '*/obj/*' \
  -not -path './node_modules/*' -not -path '*/node_modules/*' \
  -not -path './qa/logs/*' -not -path './qa/datadir*/*' -not -path './qa/backups/*' \
  -printf '%p|%s|%T@\n' 2>/dev/null | sort | sha256sum | awk '{print substr($1,1,16)}')
n=$(find . -type f \( -name '*.cs' -o -name '*.csproj' -o -name '*.tsx' -o -name '*.ts' -o -name '*.jsx' -o -name '*.js' -o -name '*.sql' -o -name '*.md' \) \
  -not -path './bin/*' -not -path './obj/*' -not -path '*/bin/*' -not -path '*/obj/*' \
  -not -path './node_modules/*' -not -path '*/node_modules/*' \
  -not -path './qa/logs/*' -not -path './qa/datadir*/*' -not -path './qa/backups/*' | wc -l)
echo "FREEZE $(date '+%Y-%m-%d %H:%M:%S') $fp ($n files)" | tee "qa/logs/freeze-$ts.txt"
