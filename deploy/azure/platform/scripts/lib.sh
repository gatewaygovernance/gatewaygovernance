# Shared by the platform scripts: deployment outputs, pinned third-party versions, and image mirroring.
# shellcheck shell=bash

here="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
repo="$(cd "$here/../../.." && pwd)"
# shellcheck source=../../../versions.env
source "$repo/deploy/versions.env"

# Loads out/<environment>/outputs.json (deploy.sh).
load_outputs() {
  outputs="$here/out/$1/outputs.json"
  [ -f "$outputs" ] || { echo "$outputs not found: run deploy.sh $1 first" >&2; exit 1; }
}

# out <jq path>: one deployment output.
out() { jq -r ".$1" "$outputs"; }

# third_party <component>: the pinned reference from deploy/versions.env.
third_party() { echo "$THIRD_PARTY_IMAGES" | sed -n "s/^$1=//p"; }

# mirror <component>: copies the pinned third-party image into the platform registry (server side) and prints the
# mirrored reference pinned by digest. The cluster never pulls from a public registry.
mirror() {
  local source registry repository tag digest
  source="$(third_party "$1")"
  registry="$(out acrLoginServer)"
  repository="mirror/${source#*/}"; repository="${repository%:*}"
  tag="${source##*:}"
  az acr import --name "${registry%%.*}" --source "$source" --image "$repository:$tag" --force --output none
  digest="$(az acr repository show --name "${registry%%.*}" --image "$repository:$tag" --query digest -o tsv)"
  echo "$registry/$repository@$digest"
}
