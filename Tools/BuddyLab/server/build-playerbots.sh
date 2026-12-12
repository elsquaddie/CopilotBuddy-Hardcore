#!/bin/bash
set -Eeuo pipefail
umask 027

lab=$1
mode=$2
jobs=$3
base=/opt/buddylab/playerbots
baseline=/opt/buddylab/baseline
donors=$lab/repositories/game-cores
core=03fe795879c9b076116d7fcbc19499dfc871a48c
module=b239315262c40ddb968ed6f14878aded345e908a

if [[ ! -x $baseline/bin/worldserver || ! -f $baseline/runtime/dbimport.ready ||
      $(ss -H -ltn 'sport = :8085' | awk '{print $4}') != '127.0.0.1:8085' ]]; then
    printf 'Verify the baseline loopback world before building Playerbots.\n' >&2
    exit 1
fi

checkout() {
    local source=$1 target=$2 pinned=$3
    if [[ ! -d $target/.git ]]; then
        git -c "safe.directory=$source" clone --local --no-hardlinks "$source" "$target"
    fi
    git -C "$target" switch --detach "$pinned"
    test "$(git -C "$target" rev-parse HEAD)" = "$pinned"
    test -z "$(git -C "$target" status --porcelain --untracked-files=no)"
}

install -d "$base"
checkout "$donors/mod-playerbots--azerothcore-wotlk" "$base/source" "$core"
checkout "$donors/mod-playerbots--mod-playerbots" "$base/source/modules/mod-playerbots" "$module"
printf 'playerbotCore=%s\nplayerbotsModule=%s\n' "$core" "$module"
export CCACHE_DIR="$base/ccache"
cmake -S "$base/source" -B "$base/build" -G Ninja \
    -DCMAKE_INSTALL_PREFIX="$base/install" -DCMAKE_BUILD_TYPE=Release \
    '-DCMAKE_CXX_FLAGS_RELEASE=-O0 -DNDEBUG' -DCMAKE_EXE_LINKER_FLAGS=-fuse-ld=lld \
    -DCMAKE_C_COMPILER=clang -DCMAKE_CXX_COMPILER=clang++ \
    -DCMAKE_C_COMPILER_LAUNCHER=ccache -DCMAKE_CXX_COMPILER_LAUNCHER=ccache \
    -DAPPS_BUILD=all -DTOOLS_BUILD=db-only -DSCRIPTS=static -DMODULES=static
if [[ $mode == configure ]]; then exit; fi
cmake --build "$base/build" --parallel "$jobs"
cmake --install "$base/build"
sha256sum "$base/install/bin/"{authserver,worldserver,dbimport}
