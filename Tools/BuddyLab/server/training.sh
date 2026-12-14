#!/bin/bash
set -Eeuo pipefail
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
source "$here/training-db.sh"

core=$lab/core
state=$core/hardcore
binary=$lab/worldserver
pidfile=$lab/world.pid
restore_marker=$lab/.restore-pending
default_scenario=$here/training/druids.json
mass_scenario=$here/training/mass.json

die() { printf '%s\n' "$*" >&2; exit 1; }

owned_lab() {
    [[ -f "$lab/owned" && ! -L "$lab/owned" ]] || die 'Training directory ownership could not be verified.'
}

owned_core() {
    [[ -d "$core" && ! -L "$core" && -f "$core/.training-owned" && ! -L "$core/.training-owned" &&
       -d "$state" && ! -L "$state" ]] || die 'Training state ownership could not be verified.'
}

world_pid() {
    [[ -f "$pidfile" && ! -L "$pidfile" ]] || return 1
    IFS= read -r pid <"$pidfile" && [[ $pid =~ ^[1-9][0-9]*$ ]]
}

is_world() {
    [[ $(readlink -- "/proc/$1/exe" 2>/dev/null) == "$binary" ]]
}

require_stopped() {
    local candidate
    if world_pid && [[ -d /proc/$pid ]]; then
        [[ $(ps -o stat= -p "$pid") == Z* || ! -d /proc/$pid ]] ||
            die "Training PID $pid is still present. Check status first."
    fi
    while read -r candidate; do
        if is_world "$candidate"; then die "Training world $candidate is still running."; fi
    done < <(pgrep -x worldserver || :)
}

isolated() {
    local proc=/proc/$1
    [[ -n $(readlink "$proc/ns/net") && -n $(readlink "$proc/ns/mnt") &&
       ! "$proc/ns/net" -ef /proc/self/ns/net && ! "$proc/ns/mnt" -ef /proc/self/ns/mnt &&
       "$proc/root$base/install/etc/modules" -ef "$lab/modules" &&
       "$proc/root$run/core" -ef "$core" && "$proc/root$run/mysql" -ef "$lab/socket" ]]
}

clock_healthy() {
    local lead clockpid wall elapsed simulated rest now
    [[ -s "$state/clock.tsv" ]] || return 1
    IFS=$'\t' read -r lead clockpid wall simulated elapsed rest <"$state/clock.tsv" || return 1
    now=$(date +%s%3N)
    [[ $clockpid == "$1" && $wall =~ ^[1-9][0-9]{12}$ && $elapsed =~ ^[0-9]+$ ]] || return 1
    (( now >= wall && now - wall <= 10000 ))
}

wait_limit() {
    local setting=$1 value=$2
    [[ $value =~ ^[1-9][0-9]{0,2}$ ]] && (( value <= 900 )) ||
        die "$setting must be a whole number of seconds between 1 and 900."
    printf '%s\n' "$value"
}

wait_for_world_clock() {
    local world=$1 limit=$2 deadline=$((SECONDS + $2)) proc log
    while :; do
        if ! kill -0 "$world" 2>/dev/null || ! IFS= read -r proc 2>/dev/null <"/proc/$world/stat" ||
            [[ ${proc##*) } == [ZX]\ * ]]; then
            die "Training world $world exited during startup. Check the world log in $lab/logs."
        fi
        if is_world "$world"; then
            isolated "$world" || die "Training world $world failed namespace verification."
            if clock_healthy "$world"; then return 0; fi
        fi
        if (( SECONDS >= deadline )); then
            log=$(readlink -- "/proc/$world/fd/1" 2>/dev/null || :)
            [[ $log == "$lab/logs/"*.log ]] || log=$lab/logs
            die "Training PID $world is still present but has no fresh verified clock after ${limit}s. Check $log. Rerun Start to wait for the recorded PID and attach reporting. Set BUDDYLAB_TRAINING_START_TIMEOUT to extend the wait."
        fi
        sleep 1
    done
}

setup() {
    bootstrap 9>&-
    owned_lab
}

build() {
    require_stopped
    setup
    python3 -B "$here/build-leveling.py" --training
    install -m755 "$run/training-build/worldserver" "$binary.next"
    mv -T -- "$binary.next" "$binary"
}

snapshot_name() {
    [[ $1 =~ ^[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}$ ]] || die 'Use 1 to 64 letters, digits, underscores or hyphens for the snapshot name.'
}

state_directory() {
    local dir=$1
    [[ ! -L "$dir" ]] || die "Refusing to use a linked directory: $dir"
    install -d -m700 -- "$dir"
}

dump_state() {
    check_db
    mysqldump --no-defaults --protocol=socket --socket="$socket" -uroot "${dump_flags[@]}" \
        --add-drop-database --databases acore_characters acore_playerbots | gzip -1 > "$1"
    gzip -t -- "$1"
}

load_state() {
    check_db
    {
        printf 'DROP DATABASE IF EXISTS `acore_characters`; DROP DATABASE IF EXISTS `acore_playerbots`;\n'
        gzip -dc -- "$1"
    } | db
}

recover_restore() {
    [[ -e "$restore_marker" || -L "$restore_marker" ]] || return 0
    require_stopped
    owned_lab
    local archive
    [[ -f "$restore_marker" && ! -L "$restore_marker" ]] || die 'Training recovery marker is invalid.'
    IFS= read -r archive <"$restore_marker"
    [[ ${archive%/*} == "$lab/history" && $(readlink -f -- "$archive") == "$archive" &&
       -f "$archive/state.sql.gz" && ! -L "$archive/state.sql.gz" ]] || die 'Training recovery archive is unavailable.'
    gzip -t -- "$archive/state.sql.gz"
    database 9>&-
    load_state "$archive/state.sql.gz"
    if [[ -d "$archive/core" || ! -f "$archive/had-core" ]]; then
        if [[ -e "$core" || -L "$core" ]]; then
            owned_core
            mv -T -- "$core" "$(mktemp -d "$archive/interrupted.XXXXXXXX")/core"
        fi
        if [[ -d "$archive/core" ]]; then mv -T -- "$archive/core" "$core"; fi
    fi
    rm -- "$restore_marker"
    printf 'Recovered training state from %s\n' "$archive"
}

snapshot() {
    snapshot_name "$1"
    require_stopped
    owned_lab
    owned_core
    [[ -s "$state/roster" ]] || die 'Training setup did not publish a roster.'
    database 9>&-
    state_directory "$lab/snapshots"
    local dest=$lab/snapshots/$1 pending
    [[ ! -e "$dest" && ! -L "$dest" ]] || die "Snapshot already exists: $1"
    pending=$(mktemp -d "$lab/snapshots/.pending.XXXXXXXX")
    dump_state "$pending/state.sql.gz"
    cp -a -- "$core" "$pending/core"
    mv -T -- "$pending" "$dest"
    printf 'Training snapshot saved: %s\n' "$1"
}

restore() {
    require_stopped
    owned_lab
    local seed=${2:-}
    if [[ $seed == seed-mass && ( -e "$core" || -L "$core" ) ]]; then
        die 'SeedMass requires a stopped training realm with no prepared core. Snapshot and reset it first.'
    fi
    database 9>&-
    local dump=$lab/pristine.sql.gz archive previous= replacement=
    if [[ -n $1 ]]; then
        snapshot_name "$1"
        local source=$lab/snapshots/$1
        [[ -d "$source" && $(readlink -f "$source") == "$source" &&
           -d "$source/core" && ! -L "$source/core" && -f "$source/core/.training-owned" &&
           -s "$source/core/hardcore/roster" && -f "$source/state.sql.gz" && ! -L "$source/state.sql.gz" ]] ||
            die "Snapshot is unavailable: $1"
        dump=$source/state.sql.gz
    fi
    [[ -f "$dump" && ! -L "$dump" ]] && gzip -t -- "$dump" || die 'Training snapshot database could not be verified.'
    if [[ -e "$core" || -L "$core" ]]; then owned_core; previous=$core; fi
    state_directory "$lab/history"
    archive=$(mktemp -d "$lab/history/$(date -u '+%Y%m%dT%H%M%SZ').XXXXXXXX")
    dump_state "$archive/state.sql.gz"
    if [[ -n $previous ]]; then touch "$archive/had-core"; fi
    if [[ -n $1 && $seed != seed-mass ]]; then
        replacement=$archive/replacement
        cp -a -- "$source/core" "$replacement"
        # Restoring a checkpoint keeps its state but starts a new run and log.
        printf '%s\n' "${archive##*/}" >"$replacement/.training-run"
        {
            if [[ -f "$replacement/hardcore/events.jsonl" ]]; then wc -c <"$replacement/hardcore/events.jsonl"; else printf '0\n'; fi
            if [[ -f "$replacement/hardcore/attempts.tsv" ]]; then wc -l <"$replacement/hardcore/attempts.tsv"; else printf '0\n'; fi
        } >"$replacement/.training-baseline"
        # Snapshots keep old comparison records. Only publish the new run's suffix.
        for log in "$replacement"/hardcore/{field-match,trace}-*.jsonl; do
            [[ -f "$log" && ! -L "$log" ]] || continue
            wc -c <"$log" >"$replacement/.${log##*/}.offset"
        done
    fi
    printf '%s\n' "$archive" >"$restore_marker.next"
    mv -T -- "$restore_marker.next" "$restore_marker"
    if ! load_state "$dump"; then
        recover_restore
        die "Restore failed. The previous state was recovered from $archive."
    fi
    if [[ $seed == seed-mass ]]; then
        if ! python3 -B "$here/training.py" validate "$mass_scenario" --mass; then
            recover_restore
            die "Cannot seed mass training from $1. The previous database was recovered from $archive."
        fi
        rm -- "$restore_marker"
        printf 'Mass training database seeded from %s. Previous database saved in %s\n' "$1" "$archive"
        return
    fi
    if [[ -n $previous ]]; then mv -T -- "$previous" "$archive/core"; fi
    if [[ -n $replacement ]]; then mv -T -- "$replacement" "$core"; fi
    rm -- "$restore_marker"
    printf 'Training state restored. Previous state saved in %s\n' "$archive"
}

rate_arg() {
    [[ $1 =~ ^([1-9]|[1-9][0-9]|100)$ ]] || die 'Training clock speed must be between 1 and 100.'
}

prepare() {
    local scenario=$1 rate=$2 pending
    local profile_args=()
    if [[ $3 == mass ]]; then profile_args+=(--mass); fi
    [[ $scenario == /* && $scenario == *.json && -f "$scenario" ]] || die 'Specify an absolute path to a scenario JSON file.'
    rate_arg "$rate"
    [[ -s "$run/core/hardcore/objectives.tsv" ]] || die 'The objective catalog is unavailable.'
    if [[ -e "$core" || -L "$core" ]]; then restore ''; fi
    pending=$(mktemp -d "$lab/.core.XXXXXXXX")
    chmod 755 "$pending"
    touch "$pending/.training-owned"
    printf '%s\n' "$(date -u '+%Y%m%dT%H%M%SZ').${pending##*.}" >"$pending/.training-run"
    install -d -o buddylab -g buddylab -m750 "$pending/hardcore" "$pending/tmp"
    install -m644 -o buddylab -g buddylab "$run/core/hardcore/objectives.tsv" "$pending/hardcore/objectives.tsv"
    printf '%s\n' "$rate" >"$pending/hardcore/clock.rate"
    chmod 644 "$pending/hardcore/clock.rate"
    sha256sum < "$scenario" >"$pending/.training-scenario"
    mv -T -- "$pending" "$core"
    check_db
    python3 -B "$here/training.py" prepare "$scenario" "${profile_args[@]}"
    [[ -s "$state/roster" ]] || die 'Training setup did not publish a roster.'
    touch "$core/.training-ready"
}

roster_size() {
    local mode=$1 count
    [[ -f "$state/roster" && ! -L "$state/roster" ]] || die 'Training roster is unavailable.'
    count=$(awk '
        $0 !~ /^[1-9][0-9]*$/ || seen[$0]++ { invalid=1 }
        END { if (invalid || (NR != 5 && NR != 25)) exit 1; print NR }
    ' "$state/roster") || die 'The saved training roster must contain 5 or 25 distinct characters.'
    if [[ $count == 25 && -n $mode && $mode != mass || $count == 5 && $mode == mass ]]; then
        die 'Restore a training snapshot with the requested roster size, or reset before preparing a new roster.'
    fi
    printf '%s\n' "$count"
}

check_profile() {
    if [[ -n $1 ]]; then
        [[ $1 == /* && $1 == *.json && -f $1 ]] || die 'Specify an absolute path to a scenario JSON file.'
        [[ $(sha256sum < "$1") == "$(<"$core/.training-scenario")" ]] || die 'Reset the training state before changing the scenario.'
    fi
    if [[ -n $2 ]]; then
        rate_arg "$2"
        [[ $2 == "$(<"$state/clock.rate")" ]] ||
            die 'Start this profile at its saved speed, then use the live speed command to change the target.'
    fi
}

status() {
    if world_pid && is_world "$pid"; then
        owned_core
        isolated "$pid" || die "Training world $pid failed namespace verification."
        check_db
        clock_healthy "$pid" || die "Training world $pid has no fresh game clock sample."
        printf 'Training world running, PID %s, clock %sx.\n' "$pid" "$(<"$state/clock.rate")"
    else
        require_stopped
        printf 'Training world stopped.\n'
    fi
}

speed() {
    local rate=$1 human_count pending
    rate_arg "$rate"
    owned_lab
    owned_core
    world_pid && is_world "$pid" && isolated "$pid" && clock_healthy "$pid" ||
        die 'A running isolated training world with fresh game clock samples is required.'
    check_db
    if [[ $rate != 1 ]]; then
        human_count=$(db -e "
            SELECT COUNT(*) FROM acore_characters.characters c
            LEFT JOIN acore_auth.account a ON a.id=c.account
            WHERE c.online=1 AND (a.id IS NULL OR a.username NOT LIKE 'labpb%');")
        [[ $human_count == 0 ]] || die 'A human character is connected to the training world.'
    fi
    [[ ! -L "$state/clock.rate" ]] || die 'Training clock target path is linked.'
    pending=$(mktemp "$state/.clock-rate.XXXXXXXX")
    printf '%s\n' "$rate" >"$pending"
    chmod 644 "$pending"
    mv -T -- "$pending" "$state/clock.rate"
    printf 'Training target %sx for PID %s. The target is saved for restart.\n' "$rate" "$pid"
}

check_world_configs() {
    local world=$lab/worldserver.conf bots=$lab/modules/playerbots.conf
    [[ -f "$world" && ! -L "$world" && -f "$bots" && ! -L "$bots" ]] || die 'Training configuration is unavailable.'
    awk -F '[=;]' -v socket="$socket" '
        BEGIN {
            expected["LoginDatabaseInfo"]="acore_auth"
            expected["WorldDatabaseInfo"]="acore_world"
            expected["CharacterDatabaseInfo"]="acore_characters"
            expected["PlayerbotsDatabaseInfo"]="acore_playerbots"
        }
        /^[[:space:]]*[[:alnum:]]+DatabaseInfo[[:space:]]*=/ {
            gsub(/[[:space:]]/, "", $1)
            gsub(/^[[:space:]]+/, "", $2)
            gsub(/"[[:space:]]*$/, "", $6)
            if (!($1 in expected) || ++seen[$1] != 1 || $2 != "\"." ||
                $3 != socket || $4 != "training" || $6 != expected[$1]) invalid=1
        }
        END {
            for (key in expected) if (seen[key] != 1) invalid=1
            exit invalid
        }
    ' "$world" "$bots" || die 'Training configuration has an unverified database connection.'
}

holds_report_lock() {
    local owner=$1 path=$2 fd
    for fd in "/proc/$owner/fd/"*; do
        if [[ $fd -ef $path ]] && grep -Eq '^lock:.*[[:space:]]WRITE[[:space:]]' "/proc/$owner/fdinfo/${fd##*/}" 2>/dev/null; then
            return 0
        fi
    done
    return 1
}

report_ready() {
    local world=$1 lock=$2 dataset_lock=$3 inode owner argc
    local -a command
    [[ -f $lock && -f $dataset_lock ]] || return 1
    inode=$(stat -c %i -- "$lock" 2>/dev/null) || return 1
    while IFS= read -r owner; do
        [[ $owner =~ ^[1-9][0-9]*$ ]] || continue
        mapfile -d '' -t command 2>/dev/null <"/proc/$owner/cmdline" || continue
        argc=${#command[@]}
        (( argc >= 4 )) || continue
        [[ ${command[0]##*/} == python3 && ${command[argc-3]} == "$here/training.py" &&
           ${command[argc-2]} == watch && ${command[argc-1]} == "$world" ]] || continue
        if holds_report_lock "$owner" "$lock" && holds_report_lock "$owner" "$dataset_lock"; then
            return 0
        fi
    done < <(awk -v inode="$inode" '$2 == "FLOCK" && $4 == "WRITE" {
        split($6, node, ":")
        if (node[3] == inode) print $5
    }' /proc/locks)
    return 1
}

watch_world() {
    local world=$1 lock=$lab/logs/report-$1.lock log=$lab/logs/report.log run dataset_lock deadline
    state_directory "$lab/logs"
    [[ ! -L "$lock" && ( ! -e "$lock" || -f "$lock" ) &&
       ! -L "$log" && ( ! -e "$log" || -f "$log" ) ]] || die 'Training report lock or log path is invalid.'
    run=$(<"$core/.training-run")
    [[ $run =~ ^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,95}$ ]] || die 'Training report run identifier is invalid.'
    dataset_lock=$here/../datasets/training/$run/.watch.lock
    if report_ready "$world" "$lock" "$dataset_lock"; then return 0; fi
    setsid --fork nohup flock -n -F "$lock" python3 -B "$here/training.py" watch "$world" \
        >>"$log" 2>&1 </dev/null 9>&- || die "Could not detach the training report for PID $world. Check $log."
    deadline=$((SECONDS + 12))
    until report_ready "$world" "$lock" "$dataset_lock"; do
        is_world "$world" || die "Training PID $world exited while attaching reporting. Check $log."
        if (( SECONDS >= deadline )); then
            die "Training PID $world is running, but its watcher did not acquire both reporting locks within 12s. Check $log and rerun Start to retry attaching."
        fi
        sleep .25
    done
}

launch() {
    local id log game_log fifo=$core/world-console
    id=$(<"$core/.training-run")
    snapshot_name "${id//./-}"
    state_directory "$lab/logs"
    log=$(mktemp "$lab/logs/$id.world.XXXXXXXX.log")
    [[ ! -L "$lab/game-logs" ]] || die 'Training game log directory is linked.'
    install -d -o root -g buddylab -m750 "$lab/game-logs"
    game_log=$(mktemp -d "$lab/game-logs/$id.XXXXXXXX")
    chown buddylab:buddylab -- "$game_log"
    if [[ ! -e "$fifo" && ! -L "$fifo" ]]; then
        mkfifo -m600 -- "$fifo"
        chown buddylab:buddylab -- "$fifo"
    fi
    [[ -p "$fifo" && ! -L "$fifo" ]] || die 'Training console path is not a pipe.'
    nohup unshare --mount --net --propagation private /bin/bash -Eeuo pipefail -c '
        base=$1 run=$2 lab=$3 fifo=$4 game_log=$5
        ip link set lo up
        mount --bind "$lab/modules" "$base/install/etc/modules"
        mount --bind "$lab/core" "$run/core"
        mount --bind "$lab/socket" "$run/mysql"
        cd "$lab/core"
        exec env -i PATH=/usr/bin:/bin TMPDIR="$lab/core/tmp" AC_LOGS_DIR="$game_log/" \
            setpriv --reuid=buddylab --regid=buddylab --init-groups /bin/bash -c '\''
            exec 3<>"$1"
            exec "$2" -c "$3" <&3 3>&-
        '\'' _ "$fifo" "$lab/worldserver" "$lab/worldserver.conf"
    ' _ "$base" "$run" "$lab" "$fifo" "$game_log" >>"$log" 2>&1 </dev/null 9>&- &
    pid=$!
    printf '%s\n' "$pid" >"$pidfile.next"
    mv -T -- "$pidfile.next" "$pidfile"
    printf 'Starting training world PID %s. Log %s\n' "$pid" "$log"
}

field_plan() {
    local phase=$1 current=$2 plan="$state/field-trials" pending
    [[ ! -L "$plan" ]] || die 'Invalid replay plan.'
    if [[ -s "$plan" ]]; then
        [[ $elite_requested == auto || -n $field_source ]] || die 'This run uses field trials.'
        [[ -z $field_source || $(head -1 "$plan") == "$field_source" ]] || die 'Replay source differs from the archived plan.'
    elif [[ -n $field_source ]]; then
        [[ $current != mass && $phase == stopped ]] || die 'Field trials require a fresh training run.'
        pending=$(mktemp "$state/.replays.XXXXXXXX")
        python3 -B "$here/field_study.py" "$here/../datasets/training/$field_source" --plan >"$pending" ||
            die 'Cannot load comparable encounters for field trials.'
        chmod 644 "$pending"
        mv -T -- "$pending" "$plan"
    fi
    if [[ -e "$plan" ]]; then
        [[ -s "$plan" ]] && runuser -u buddylab -- test -r "$plan" ||
            die 'Training world cannot read field plan.'
    fi
}

control_exercise() {
    local mode=$1 phase=$2 marker=$state/control-exercise current=off pending
    [[ -n $mode ]] || return 0
    local duel=$state/duel.tsv want_duel=0 file
    if [[ $mode == duel ]]; then
        want_duel=1
        mode=equal
    fi
    [[ ! -L "$duel" && ( ! -e "$duel" || -f "$duel" ) ]] || die 'Invalid training duel profile.'
    if [[ $phase == running ]]; then
        if (( want_duel )); then
            cmp -s "$here/training/duel.tsv" "$duel" || die 'Stop the training world before selecting a new duel profile.'
        else
            [[ ! -f "$duel" ]] || die 'Stop the training world before ending the duel exercise.'
        fi
    fi
    [[ ! -L "$marker" && ( ! -e "$marker" || -f "$marker" ) ]] || die 'Invalid training control exercise marker.'
    if [[ -f "$marker" ]]; then
        current=on
        case "$(<"$marker")" in
            stage) current=stage ;;
            caster) current=caster ;;
            equal) current=equal ;;
            mass) current=mass ;;
        esac
    fi
    if [[ $mode == mass ]]; then
        field_plan "$phase" "$current"
        local -a pools=(mass-opponents.tsv mass-neighbors.tsv)
        local has_elites=no
        [[ ! -L "$state/mass-elites.tsv" ]] || die 'Invalid elite template pool.'
        if [[ -s "$state/mass-elites.tsv" ]]; then has_elites=yes; fi
        if [[ $current == mass && $elite_requested != auto && $elite_requested != "$has_elites" ]]; then
            die 'Switching between ordinary and elite exercise requires a fresh training run.'
        fi
        if [[ $elite_requested == yes || $has_elites == yes ]]; then pools+=(mass-elites.tsv); fi
        for file in "${pools[@]}"; do
            [[ ! -L "$state/$file" ]] || die "Invalid training template pool $file."
            if [[ ! -s "$state/$file" ]]; then
                [[ $phase == stopped && -s "$here/training/$file" ]] || die "Training template pool $file is unavailable."
                pending=$(mktemp "$state/.template-pool.XXXXXXXX")
                install -m644 "$here/training/$file" "$pending"
                mv -T -- "$pending" "$state/$file"
            fi
        done
    fi
    if [[ $mode == equal && $phase == stopped ]]; then
        [[ -s "$here/training/equal-opponents.tsv" && ! -L "$state/equal-opponents.tsv" ]] ||
            die 'The training equal-opponent template pool is unavailable.'
        pending=$(mktemp "$state/.equal-opponents.XXXXXXXX")
        install -m644 "$here/training/equal-opponents.tsv" "$pending"
        mv -T -- "$pending" "$state/equal-opponents.tsv"
    fi
    if [[ $phase == stopped ]]; then
        if (( want_duel )); then
            [[ -s "$here/training/duel.tsv" ]] || die 'Missing duel profile.'
            pending=$(mktemp "$state/.duel.XXXXXXXX")
            install -m644 "$here/training/duel.tsv" "$pending"
            mv -T -- "$pending" "$duel"
        elif [[ -f "$duel" ]]; then
            mv -T -- "$duel" "$state/duel.tsv.previous"
        fi
    fi
    [[ $mode != "$current" ]] || return 0
    [[ $phase == stopped ]] || die 'Stop the training world before changing the control exercise.'
    if [[ $mode == off ]]; then
        rm -- "$marker"
    else
        pending=$(mktemp "$state/.control-exercise.XXXXXXXX")
        if [[ $mode == stage || $mode == caster || $mode == equal || $mode == mass ]]; then printf '%s\n' "$mode" >"$pending"; fi
        chmod 644 "$pending"
        mv -T -- "$pending" "$marker"
    fi
}

start() {
    local scenario=$1 rate=$2 exercise=$3 limit count
    limit=$(wait_limit BUDDYLAB_TRAINING_START_TIMEOUT "${BUDDYLAB_TRAINING_START_TIMEOUT-360}")
    if world_pid && is_world "$pid"; then
        owned_core
        count=$(roster_size "$exercise")
        if [[ $count == 25 ]]; then exercise=mass; fi
        check_profile "$scenario" "$rate"
        control_exercise "$exercise" running
        wait_for_world_clock "$pid" "$limit"
        status
        watch_world "$pid"
        return
    fi
    require_stopped
    setup
    if [[ ! -x "$binary" ]]; then build; fi
    if [[ -f "$core/.training-ready" ]]; then
        owned_core
        check_profile "$scenario" "$rate"
    else
        if [[ $exercise == mass ]]; then
            [[ $elite_requested != yes || -s "$here/training/mass-elites.tsv" ]] ||
                die 'Elite exercise requires a world elite template pool.'
            [[ -s "$here/training/mass-opponents.tsv" && -s "$here/training/mass-neighbors.tsv" ]] ||
                die 'Mass exercise requires both training template pools.'
            scenario=${scenario:-$mass_scenario}
        fi
        prepare "${scenario:-$default_scenario}" "${rate:-10}" "$exercise"
    fi
    [[ -s "$state/roster" && -d "$base/install/etc/modules" && -d "$run/core" && -d "$run/mysql" ]] || die 'Training startup inputs are unavailable.'
    check_db
    count=$(roster_size "$exercise")
    if [[ $count == 25 ]]; then exercise=mass; fi
    configure_training_bots "$count" || die 'Could not set the isolated Playerbots roster size.'
    check_world_configs
    control_exercise "$exercise" stopped
    launch
    wait_for_world_clock "$pid" "$limit"
    status
    watch_world "$pid"
}

stop() {
    local limit
    if ! world_pid || ! is_world "$pid"; then status; return; fi
    isolated "$pid" || die "Training PID $pid failed namespace verification."
    limit=$(wait_limit BUDDYLAB_TRAINING_STOP_TIMEOUT "${BUDDYLAB_TRAINING_STOP_TIMEOUT-120}")
    python3 - "$pid" "$binary" "$limit" "$lab/logs" <<'PY' || return
import os
import select
import signal
import sys

pid, executable, limit, logs = int(sys.argv[1]), sys.argv[2], int(sys.argv[3]), sys.argv[4]
try:
    process = os.pidfd_open(pid)
except ProcessLookupError:
    raise SystemExit(0)
try:
    try:
        running = os.readlink(f'/proc/{pid}/exe')
    except FileNotFoundError:
        running = None  # Linux can release the executable link before the process exits.
    if running is not None and running != executable:
        raise SystemExit('Training executable changed before shutdown.')
    if running is not None:
        try:
            signal.pidfd_send_signal(process, signal.SIGINT)
        except ProcessLookupError:
            pass
    waiter = select.poll()
    waiter.register(process, select.POLLIN)
    if not any(events & (select.POLLIN | select.POLLHUP) for _, events in waiter.poll(limit * 1000)):
        raise SystemExit(f'Training world {pid} has not completed graceful shutdown after {limit}s. '
                         f'Check status and the world log in {logs} while it finishes saving.')
finally:
    os.close(process)
PY
    status
}

action=${1:-start}
if (( $# )); then shift; fi
exercise=
elite_requested=auto
field_source=
battle=
case "$action" in
    start)
        if (( $# )); then
            case "${!#}" in
                --control-exercise) exercise=on ;;
                --staged-control-exercise) exercise=stage ;;
                --caster-exercise) exercise=caster ;;
                --equal-exercise) exercise=equal ;;
                --duel-exercise) exercise=duel ;;
                --mass-exercise) exercise=mass; elite_requested=no ;;
                --elite-exercise) exercise=mass; elite_requested=yes ;;
                --battle-exercise=*) battle=${!#}; battle=${battle#*=}; exercise=mass ;;
                --field-exercise=*)
                    field_source=${!#}
                    field_source=${field_source#*=}
                    [[ $field_source =~ ^[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}$ ]] || die 'Invalid field replay run ID.'
                    exercise=mass; elite_requested=yes ;;
                --no-control-exercise) exercise=off ;;
            esac
            if [[ -n $exercise ]]; then set -- "${@:1:$#-1}"; fi
        fi
        (( $# <= 2 )) && [[ ${1:-} != --* && ${2:-} != --* ]] ||
            die 'Usage: training.sh start [ABSOLUTE_SCENARIO_JSON [SPEED]] [--control-exercise|--staged-control-exercise|--caster-exercise|--equal-exercise|--duel-exercise|--mass-exercise|--elite-exercise|--field-exercise=RUN|--no-control-exercise]'
        ;;
    prepare-battle)
        [[ $# == 3 && $2 =~ ^[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}$ ]] ||
            die 'Usage: training.sh prepare-battle ABSOLUTE_SCENARIO_JSON FIELD_SOURCE SPEED'
        rate_arg "$3" ;;
    snapshot|restore|seed-mass) [[ $# == 1 ]] || die "Usage: training.sh $action NAME" ;;
    speed) [[ $# == 1 ]] || die 'Usage: training.sh speed TARGET' ;;
    setup|build|status|stop|reset) [[ $# == 0 ]] || die "Usage: training.sh $action" ;;
    *) die 'Usage: training.sh {setup|build|start|status|speed|stop|snapshot|restore|seed-mass|reset}' ;;
esac
[[ ! -L "$training_lock" ]] || die 'Training lock path is linked.'
exec 9>>"$training_lock"
flock -n 9 || die 'Another training operation holds the lock.'
case "$action" in
    start|snapshot|restore|seed-mass|reset|prepare-battle) recover_restore ;;
esac
case "$action" in
    start)
        if [[ -n $battle ]]; then
            source "$here/training-battle.sh"
            battle_prepare "$battle"
        fi
        start "${1:-}" "${2:-}" "$exercise" ;;
    prepare-battle)
        owned_lab
        require_stopped
        [[ ! -e "$core" && ! -L "$core" ]] || die 'A fresh probe needs an empty, seeded training instance'
        field_source=$2
        elite_requested=yes
        check_db
        python3 -B "$here/training.py" validate "$1" --mass
        prepare "$1" "$3" mass
        control_exercise mass stopped
        install -o root -g buddylab -m640 /dev/null "$state/field-trial-midfight"
        cat "$core/.training-run" ;;
    seed-mass) restore "$1" seed-mass ;;
    reset) restore '' ;;
    *) "$action" "$@" ;;
esac
