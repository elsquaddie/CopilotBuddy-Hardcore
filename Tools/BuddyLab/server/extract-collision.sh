#!/bin/bash
set -Eeuo pipefail
umask 022

lab=$1
base=/opt/buddylab/baseline
assets=$base/assets
client="$lab/clients/wow335a/Data"
stage=$base/collision-stage
install -d "$assets" "$stage"
exec 9>"$stage/lock"
flock -x 9
if [[ -f $assets/collision.ready ]]; then printf 'Collision assets already verified.\n'; exit; fi
cd "$stage"
test -r "$client/common.MPQ"
test -x "$base/bin/vmap4_extractor"
test -x "$base/bin/vmap4_assembler"
"$base/bin/vmap4_extractor" -d "$client"
install -d vmaps
"$base/bin/vmap4_assembler" Buildings vmaps
test -s vmaps/000.vmtree
mv -T -n vmaps "$assets/vmaps"
if [[ ! -d vmaps ]]; then
    sha256sum "$assets/vmaps/000.vmtree"
    printf 'vmaps files=%s\n' "$(find "$assets/vmaps" -maxdepth 1 -type f | wc -l)"
    touch "$assets/collision.ready"
else
    printf 'Final collision directory already exists without its readiness marker. Staged collision data retained on E:.\n' >&2
    exit 1
fi
