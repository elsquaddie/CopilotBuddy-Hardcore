#!/bin/bash
# Only the isolated Playerbots hardcore game loop reads this setting.
set -Eeuo pipefail
run=/opt/buddylab/playerbots/runtime
dir="$run/core/hardcore"
[[ ${1:-} =~ ^([1-9]|[1-9][0-9]|100)$ ]] || { echo 'Expected a target from 1 to 100' >&2;exit 2; }
[[ -d "$dir" && "$(readlink -f "$dir")" == "$dir" && -s "$dir/roster" ]] || exit 3
if [[ -s "$run/world.pid" ]]; then
    read -r pid <"$run/world.pid"
    if [[ -e "/proc/$pid/exe" ]]; then
        [[ $(readlink "/proc/$pid/exe") == "$run/hardcore-bin/worldserver" && $(<"$run/world.profile") == hardcore ]] || exit 4
        if [[ "$1" != 1 ]]; then
            count=$(mysql --no-defaults --protocol=socket --socket="$run/mysql/mysql.sock" --user=root -BN -e "
                SELECT COUNT(*) FROM acore_characters.characters c LEFT JOIN acore_auth.account a ON a.id=c.account
                WHERE c.online=1 AND (a.id IS NULL OR a.username NOT LIKE 'labpb%');")
            [[ "$count" == 0 ]] || { echo 'Human character connected' >&2;exit 5; }
        fi
    fi
fi
tmp=$(mktemp "$dir/clock.rate.XXXXXX")
printf '%s\n' "$1" >"$tmp"
chmod 0644 "$tmp"
mv -T "$tmp" "$dir/clock.rate"
printf 'Local hardcore target %sx, adaptive game updates.\n' "$1"
