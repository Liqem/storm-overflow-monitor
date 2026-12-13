#!/usr/bin/env bash
# Keeps the database between scheduled runs as an asset on a release tagged "state",
# so that it never enters Git history.
#
#   state.sh restore <database>   fetch the newest copy, if there is one
#   state.sh save <database>      upload a new copy and drop old ones
#
# Needs the GitHub CLI with GH_TOKEN, and GH_REPO or a Git checkout.
set -euo pipefail

tag=state
keep=3
command=${1:?usage: state.sh restore|save <database>}
database=${2:?usage: state.sh restore|save <database>}

# Listing fails loudly if GitHub cannot be reached, so an outage is never mistaken for a first run.
release_exists() {
  local tags
  tags=$(gh release list --limit 100 --json tagName --jq '.[].tagName')
  grep -qx "$tag" <<<"$tags"
}

# Asset names contain a UTC timestamp, so sorting by name sorts by age.
list_assets() {
  gh release view "$tag" --json assets --jq '.assets[].name' | { grep '\.duckdb\.gz$' || true; } | sort
}

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
mkdir -p "$(dirname "$database")"

case "$command" in
  restore)
    if ! release_exists; then
      echo "No saved state yet, starting with an empty database."
      exit 0
    fi
    assets=$(list_assets)
    if [ -z "$assets" ]; then
      echo "The state release is empty, starting with an empty database."
      exit 0
    fi
    newest=$(tail -n 1 <<<"$assets")
    # A failed download must stop the job. Carrying on would replace the history with an empty database.
    gh release download "$tag" --pattern "$newest" --dir "$work"
    gunzip -c "$work/$newest" >"$database"
    echo "Restored $newest."
    ;;

  save)
    if ! release_exists; then
      gh release create "$tag" --title "Pipeline state" --latest=false \
        --notes "Database kept between scheduled runs. Built from public data; see the README for licences."
    fi
    name="storm-$(date -u +%Y%m%dT%H%M%SZ).duckdb.gz"
    gzip -c "$database" >"$work/$name"
    # Upload before deleting, so there is always at least one complete copy.
    gh release upload "$tag" "$work/$name"
    list_assets | head -n -"$keep" | while read -r old; do
      gh release delete-asset "$tag" "$old" --yes
    done
    echo "Saved $name."
    ;;

  *)
    echo "Unknown command: $command" >&2
    exit 2
    ;;
esac
