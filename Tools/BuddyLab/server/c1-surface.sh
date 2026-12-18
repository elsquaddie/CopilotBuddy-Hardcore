#!/bin/bash
set -euo pipefail
umask 077
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
lab=/opt/buddylab/baseline
detour=deps/recastnavigation/Detour
probe=$(mktemp /tmp/buddylab-c1.XXXXXXXX)
trap 'unlink "$probe"' EXIT
g++ -std=c++17 -Wall -Wextra -Werror -I"$lab/source/$detour/Include" \
    "$here/training/C1Surface.cpp" "$lab/build/$detour/libDetour.a" -o "$probe"
"$probe"
