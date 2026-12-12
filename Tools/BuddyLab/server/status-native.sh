#!/bin/bash
set -Eeuo pipefail

base=/opt/buddylab/baseline
for command in git cmake clang mysql; do
    if command -v "$command" >/dev/null; then "$command" --version | head -n 1; fi
done
if [[ -d $base/source/.git ]]; then printf 'sourceRevision=%s\n' "$(git -C "$base/source" rev-parse HEAD)"; fi
for artifact in authserver dbimport map_extractor vmap4_extractor vmap4_assembler mmaps_generator worldserver; do
    if [[ -x $base/bin/$artifact ]]; then
        hash=$(sha256sum "$base/bin/$artifact")
        printf 'artifact=%s %s\n' "$artifact" "${hash%% *}"
    fi
done
if [[ -f $base/assets/world-assets.ready ]]; then
    printf 'movementCoverage=%s\n' "$(cat "$base/assets/world-assets.ready")"
fi
ss -H -ltn '( sport = :3724 or sport = :8085 or sport = :13316 )' | awk '{print "listen=" $4}'
