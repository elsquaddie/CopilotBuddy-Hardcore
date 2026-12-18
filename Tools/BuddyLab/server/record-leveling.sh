#!/bin/bash
# Read-only XP and movement history for the dedicated leveling run.
set -Eeuo pipefail
umask 077
base=/opt/buddylab/playerbots
run=$base/runtime
here=$(cd "$(dirname "$0")" && pwd)
dir="$here/../datasets/server-observations"
read -r pid <"$run/world.pid"
profile=$(<"$run/world.profile")
[[ $pid =~ ^[1-9][0-9]*$ && ( $profile == leveling || $profile == hardcore ) ]]
alive() {
    [[ -s "$run/world.pid" && $(<"$run/world.pid") == "$pid" &&
        $(readlink "/proc/$pid/exe") == "$run/$profile-bin/worldserver" ]]
}
alive
mkdir -p "$dir"
if [[ ${1:-} == progress ]]; then
    exec 8>"$run/leveling-nav-$pid.lock"
    if ! flock -n 8; then echo "Progress monitor is already attached."; exit 0; fi
    (trap '' HUP; exec python3 -B "$here/leveling-progress.py" "$pid") >>"$base/logs/leveling-nav-$pid.log" 2>&1 </dev/null &
    monitor=$!
    sleep 2
    if ! kill -0 "$monitor" 2>/dev/null; then
        wait "$monitor"
        exit
    fi
    echo "Progress monitor $monitor -> datasets/server-observations/leveling-current.md"
    exit
fi
exec 8>"$run/leveling-$pid.lock"
if ! flock -n 8; then
    echo "The leveling recorder is already attached."
    exit 0
fi
file="leveling-$(date -u +%Y%m%d-%H%M%S)-$pid.jsonl"
record() {
    while alive; do
        row=$(bash "$here/observe-playerbots.sh") || break
        alive || break
        printf '%s\n' "$row" >>"$dir/$file"
        if [[ $profile == hardcore ]]; then
            done_count=0
            while read -r member; do
                [[ $member =~ ^[1-9][0-9]*$ ]] || exit 2
                if [[ -s "$run/core/hardcore/goal-$member" ]]; then
                    done_count=$((done_count + 1))
                fi
            done <"$run/core/hardcore/roster"
        else
            done_count=$(mysql --no-defaults --protocol=socket --socket="$run/mysql/mysql.sock" --user=root -BN -e "
                SELECT COUNT(*) FROM acore_characters.characters c JOIN acore_auth.account a ON a.id=c.account
                WHERE a.username LIKE 'labpb%' AND c.online=1 AND c.level>=30;")
        fi
        local target=5
        if [[ $profile == hardcore ]]; then
            target=$(wc -l <"$run/core/hardcore/roster")
        fi
        if (( target > 0 && done_count == target )); then break; fi
        if [[ $profile == hardcore ]]; then sleep 20; else sleep 60; fi
    done
}
# The subshell retains the PID-specific lock and no console handles.
(trap '' HUP; record) >>"$base/logs/leveling-$pid.log" 2>&1 </dev/null &
echo "Leveling recorder $! -> datasets/server-observations/$file"
