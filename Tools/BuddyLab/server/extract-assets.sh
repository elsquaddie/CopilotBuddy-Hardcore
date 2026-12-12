#!/bin/bash
set -Eeuo pipefail
umask 022

lab=$1
mode=$2
jobs=$3
base=/opt/buddylab/baseline
client="$lab/clients/wow335a"
assets="$base/assets"
test -r "$client/Data/common.MPQ"
test -r "$client/Data/ruRU/locale-ruRU.MPQ"
for command in map_extractor vmap4_extractor vmap4_assembler mmaps_generator; do
    test -x "$base/bin/$command" || { printf 'Build extraction tools first: %s missing\n' "$command" >&2; exit 1; }
done

install -d "$assets"
cd "$assets"
if [[ ! -f terrain.ready ]]; then
    "$base/bin/map_extractor" -i "$client" -o "$assets" -e 7
    test -s dbc/Map.dbc
    compgen -G 'maps/000*.map' >/dev/null
    touch terrain.ready
fi
bash "$lab/server/extract-collision.sh" "$lab"
test -f collision.ready

install -d mmaps
config="$base/source/src/tools/mmaps_generator/mmaps-config.yaml"
generator=("$base/bin/mmaps_generator" --config "$config" --threads "$jobs" --silent)
if [[ $mode == full ]]; then
    "${generator[@]}"
    coverage='all maps admitted by the pinned generator configuration'
else
    # Camp Narache and the adjoining Kalimdor tiles around the Tauren spawn.
    for tile in 32,37 32,38 33,37 33,38; do "${generator[@]}" 1 --tile "$tile"; done
    coverage='map 1 (Camp Narache), tiles x=32..33 and y=37..38 only'
fi
compgen -G 'mmaps/001*.mmtile' >/dev/null
printf '%s\n' "$coverage" >world-assets.ready.tmp
mv world-assets.ready.tmp world-assets.ready
for dir in dbc maps vmaps mmaps; do
    printf '%s files=%s\n' "$dir" "$(find "$dir" -maxdepth 1 -type f | wc -l)"
done
printf 'mmap coverage: %s\n' "$coverage"
sha256sum dbc/Map.dbc vmaps/000.vmtree world-assets.ready
