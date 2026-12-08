#!/bin/zsh
# Run ForestRoute unit tests on a Command Line Tools-only Mac.
# Bare `swift test` cannot see Testing.framework, and without -Xswiftc -F...
# the generated test runner may also compile without Swift Testing and exit 0
# without executing any tests.
set -euo pipefail
cd "$(dirname "$0")/.."

if [[ -d /Applications/Xcode.app/Contents/Developer ]]; then
  exec swift test "$@"
fi

CLT_DEV="/Library/Developer/CommandLineTools/Library/Developer"
FW="${CLT_DEV}/Frameworks"
LIB="${CLT_DEV}/usr/lib"

if [[ ! -d "${FW}/Testing.framework" ]]; then
  echo "swift-test.sh: Testing.framework not found at ${FW}" >&2
  exit 1
fi

exec swift test --disable-sandbox --manifest-cache local \
  -Xswiftc "-F${FW}" \
  -Xlinker -rpath -Xlinker "${FW}" \
  -Xlinker -rpath -Xlinker "${LIB}" \
  "$@"
