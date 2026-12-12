#!/bin/bash
# Build only missing, caller-selected navigation tiles in private workspaces.
# Argument is map,x,y. The generator names the files mapYYXX.
set -Eeuo pipefail
b=/opt/buddylab/baseline
root=/opt/buddylab/playerbots/runtime
out=$b/assets/mmaps
build_tile() {
    set -Eeuo pipefail
    [[ $1 =~ ^([0-9]{1,3}),([0-9]{1,2}),([0-9]{1,2})$ ]] || exit 2
    local map=$((10#${BASH_REMATCH[1]})) x=$((10#${BASH_REMATCH[2]})) y=$((10#${BASH_REMATCH[3]}))
    ((x<64 && y<64)) || exit 2
    local tile header temp
    printf -v tile '%03d%02d%02d.mmtile' "$map" "$y" "$x"
    printf -v header '%03d.mmap' "$map"
    [[ ! -s "$out/$tile" ]] || return 0
    temp=$(mktemp -d "$root/mesh.XXXXXXXX")
    cd "$temp"
    mkdir mmaps
    for d in maps vmaps dbc; do ln -s "$b/assets/$d" "$d"; done
    "$b/bin/mmaps_generator" --config "$b/source/src/tools/mmaps_generator/mmaps-config.yaml" --threads 1 --silent "$map" --tile "$x,$y" >build.log 2>&1
    test -s "mmaps/$tile" && test -s "mmaps/$header" || { echo "No mesh for $tile" >&2; exit 1; }
    chmod 0644 "mmaps/$tile" "mmaps/$header"
    # Publish complete files. Never overwrite the current server's mesh.
    ln "mmaps/$header" "$out/$header" 2>/dev/null || cmp "mmaps/$header" "$out/$header"
    ln "mmaps/$tile" "$out/$tile" 2>/dev/null || cmp "mmaps/$tile" "$out/$tile"
    printf 'Ready %s\n' "$tile"
    unlink "mmaps/$tile"; unlink "mmaps/$header"; rmdir mmaps
    for d in maps vmaps dbc; do unlink "$d"; done
    unlink build.log; cd "$root"; rmdir "$temp"
}
(( $# > 0 )) || exit 2
export b root out
export -f build_tile
printf '%s\0' "$@" | xargs -0 -n1 -P3 bash -c 'build_tile "$1"' _
