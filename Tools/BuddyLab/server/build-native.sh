#!/bin/bash
set -Eeuo pipefail
umask 027

lab=$1
jobs=$2
setup=$3
mode=$4
base=/opt/buddylab/baseline
pinned=131b1e835ae38be1b089e2b901dc4de02bdb9db4
donor="$lab/repositories/game-cores/azerothcore--azerothcore-wotlk"

if [[ $setup == provision ]]; then
    export DEBIAN_FRONTEND=noninteractive
    if [[ -e /usr/sbin/policy-rc.d ]]; then
        apt-get update
        apt-get install -y --no-install-recommends ca-certificates git cmake ninja-build clang lld ccache \
            build-essential libboost-all-dev libmysqlclient-dev libssl-dev libreadline-dev zlib1g-dev \
            libbz2-dev libncurses-dev mysql-server openssl file iproute2
    else
        printf '#!/bin/sh\nexit 101\n' >/usr/sbin/policy-rc.d
        chmod 0755 /usr/sbin/policy-rc.d
        trap 'rm -f /usr/sbin/policy-rc.d' EXIT
        apt-get update
        apt-get install -y --no-install-recommends ca-certificates git cmake ninja-build clang lld ccache \
            build-essential libboost-all-dev libmysqlclient-dev libssl-dev libreadline-dev zlib1g-dev \
            libbz2-dev libncurses-dev mysql-server openssl file iproute2
        rm -f /usr/sbin/policy-rc.d
        trap - EXIT
    fi
fi

install -d -m 0755 "$base"
if [[ ! -d $base/source/.git ]]; then
    git -c "safe.directory=$donor" clone --local --no-hardlinks "$donor" "$base/source"
fi
git -C "$base/source" switch --detach "$pinned"
test "$(git -C "$base/source" rev-parse HEAD)" = "$pinned"
test -z "$(git -C "$base/source" status --porcelain --untracked-files=no)"
printf 'source=%s\n' "$pinned"

dpkg-query -W -f='${Package}=${Version}\n' cmake ninja-build clang libboost-dev libmysqlclient-dev mysql-server libssl-dev
export CCACHE_DIR="$base/ccache"
cmake -S "$base/source" -B "$base/build" -G Ninja \
    -DCMAKE_INSTALL_PREFIX="$base/install" -DCMAKE_BUILD_TYPE=Release \
    '-DCMAKE_CXX_FLAGS_RELEASE=-O0 -DNDEBUG' -DCMAKE_EXE_LINKER_FLAGS=-fuse-ld=lld \
    -DCMAKE_C_COMPILER=clang -DCMAKE_CXX_COMPILER=clang++ \
    -DCMAKE_C_COMPILER_LAUNCHER=ccache -DCMAKE_CXX_COMPILER_LAUNCHER=ccache \
    -DAPPS_BUILD=all -DTOOLS_BUILD=all -DSCRIPTS=static -DMODULES=none
cmake --build "$base/build" --parallel "$jobs" --target authserver dbimport map_extractor vmap4_extractor vmap4_assembler mmaps_generator

install -d -m 0755 "$base/bin"
for target in authserver dbimport map_extractor vmap4_extractor vmap4_assembler mmaps_generator; do
    executable=$(find "$base/build" -type f -name "$target" -perm /111 -print -quit)
    test -n "$executable"
    install -m 0755 "$executable" "$base/bin/$target"
done
sha256sum "$base/bin/"{authserver,dbimport,map_extractor,vmap4_extractor,vmap4_assembler,mmaps_generator}
if [[ $mode == tools ]]; then exit 0; fi

cmake --build "$base/build" --parallel "$jobs"
cmake --install "$base/build"
install -m 0755 "$base/install/bin/worldserver" "$base/bin/worldserver"
sha256sum "$base/bin/worldserver"
