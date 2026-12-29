#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
  echo "usage: game-release-insights.sh <project-directory> <manifest> <artifact-directory>" >&2
  exit 2
fi

project=$1
manifest=$2
artifacts=$3
baseline=${TURIAN_INSIGHTS_BASELINE:-$manifest}
profile=${TURIAN_INSIGHTS_PROFILE:-}

mkdir -p "$artifacts"
cp "$manifest" "$artifacts/build-manifest.json"
turian-cli insights report --manifest "$manifest" --format json > "$artifacts/report.json"
turian-cli insights compare "$baseline" "$manifest" --format json > "$artifacts/compare.json"
if [[ -n "$profile" ]]; then
  turian-cli insights validate --project "$project" --manifest "$manifest" --profile "$profile" --gate fail \
    --format json > "$artifacts/validation.json"
else
  turian-cli insights validate --project "$project" --manifest "$manifest" --gate fail --format json \
    > "$artifacts/validation.json"
fi
