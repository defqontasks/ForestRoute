#!/bin/bash
# Remove the quarantine flag from the installed copy and open ForestRoute.
set -euo pipefail

app="/Applications/ForestRoute.app"
if [[ ! -d "$app" ]]; then
  echo "Please drag ForestRoute into Applications first." >&2
  exit 1
fi

xattr -dr com.apple.quarantine "$app"
open "$app"
