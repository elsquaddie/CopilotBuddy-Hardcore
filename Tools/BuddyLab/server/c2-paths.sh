#!/bin/bash
set -euo pipefail
umask 077
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
lab=/opt/buddylab/baseline
detour=deps/recastnavigation/Detour
probe=$(mktemp /tmp/buddylab-c2.XXXXXXXX)
trap 'unlink "$probe"' EXIT
g++ -std=c++17 -Wall -Wextra -Werror -I"$lab/source/$detour/Include" \
    "$here/training/C2Paths.cpp" "$lab/build/$detour/libDetour.a" -o "$probe"
"$probe"
