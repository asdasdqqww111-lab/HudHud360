#!/usr/bin/env bash
# Smart GitHub Actions monitoring for HudHud360 — replaces fixed long sleeps.
#
#   scripts/watch-gh-run.sh --status [RUN_ID]   # print status once, exit immediately (no waiting)
#   scripts/watch-gh-run.sh [RUN_ID]            # event-driven watch: polls every 10s via gh itself,
#                                               # exits the moment the run completes (success/failure/cancel).
#                                               # On failure, prints the failed steps' annotations.
#
# RUN_ID defaults to the latest run on the current branch.
set -u
cd "$(dirname "$0")/.." || exit 2

latest_id() {
  gh run list --branch "$(git branch --show-current)" --limit 1 --json databaseId -q '.[0].databaseId'
}

if [ "${1:-}" = "--status" ]; then
  shift
  id="${1:-$(latest_id)}"
  gh run view "$id" --json status,conclusion,workflowName \
    -q '.workflowName + " | " + .status + " | " + (.conclusion // "-")'
  exit 0
fi

id="${1:-$(latest_id)}"
echo "Watching run $id (event-driven, 10s poll; exits on completion)..."
gh run watch "$id" --interval 10 --exit-status
code=$?

if [ "$code" -ne 0 ]; then
  owner_repo="$(gh repo view --json nameWithOwner -q .nameWithOwner)"
  job="$(gh run view "$id" --json jobs -q '.jobs[0].databaseId')"
  echo "--- run $id did not succeed (exit $code); failed-step annotations:"
  gh api "repos/$owner_repo/check-runs/$job/annotations" \
    -q '.[] | select(.annotation_level=="failure") | "\(.path):\(.start_line) :: \(.title) :: \(.message)"' \
    | head -20
fi
exit "$code"
