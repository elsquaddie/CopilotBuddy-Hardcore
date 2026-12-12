#!/bin/bash
# A stopped world may bootstrap its slots once. While running, the server is
# the sole writer of the roster. The reader must never replace a character.
prepare_slots() {
    local state=$run/core/hardcore roster ids previous
    [[ $variant == playerbots && $profile == hardcore && $base == /opt/buddylab/playerbots ]]
    if [[ ! -s "$state/roster" ]]; then
        roster=$(sql -BN -e "SELECT DISTINCT c.guid FROM acore_playerbots.playerbots_random_bots r
            JOIN acore_characters.characters c ON c.guid=r.bot JOIN acore_auth.account a ON a.id=c.account
            WHERE r.owner=0 AND r.event='add' AND r.value=1 AND a.username LIKE 'labpb%'
            ORDER BY c.guid")
        if [[ -s $run/hardcore.roster && $(<"$run/hardcore.roster") != "$roster" ]]; then
            echo 'The starting roster differs from the previous run.' >&2
            return 1
        fi
    else
        roster=$(<"$state/roster")
    fi
    if [[ $(wc -l <<<"$roster") != 5 || $(grep -Ec '^[1-9][0-9]*$' <<<"$roster") != 5 ]]; then
        echo 'Expected exactly five numeric character slots.' >&2
        return 1
    fi
    ids=$(paste -sd, <<<"$roster")
    [[ $(sql -BN -e "SELECT COUNT(*) FROM acore_characters.characters c
        JOIN acore_auth.account a ON a.id=c.account WHERE a.username LIKE 'labpb%'
        AND c.guid IN ($ids) AND c.class<>6;") == 5 ]] || return 1
    for previous in $roster; do
        if [[ -f "$state/retired-$previous" ]]; then
            grep -Eq "\"guid\":$previous,.*\"event\":\"death\"" "$state/events.jsonl" || return 1
        fi
    done
    if [[ ! -s "$state/roster" ]]; then
        printf '%s\n' "$roster" >"$state/roster"
        chown "$user:$user" "$state/roster"
    fi
    sql -BN -e "SELECT c.guid,c.name FROM acore_characters.characters c
        JOIN acore_auth.account a ON a.id=c.account WHERE a.username LIKE 'labpb%';" >"$run/hardcore.names"
    python3 -B "$(dirname "$0")/hardcore_memory.py" "$state"
    chown "$user:$user" "$state/risk.tsv"
}
