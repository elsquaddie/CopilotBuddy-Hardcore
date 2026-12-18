# Sourced only by training.sh while its exclusive lock is held.
battle_prepare() {
    local mode=$1 current source setting placement mark pending
    local plan="" digest="" meta="" variant=""
    if [[ $mode =~ ^search:([a-zA-Z0-9][a-zA-Z0-9_-]{0,63}):([0-9a-f]{64}):([0-9a-f]{64}):([0-8]):(none|[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8})$ ]]; then
        plan="$here/../datasets/b5/${BASH_REMATCH[1]}"
        digest=${BASH_REMATCH[2]} meta=${BASH_REMATCH[3]} variant=${BASH_REMATCH[4]}
        mode="natural:${BASH_REMATCH[5]}:0-0"
    fi
    [[ $mode =~ ^(matrix|natural):(none|[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}):(0-0|1-0|2-0|3-1|3-2)$ ]] ||
        die 'Unsupported B trial'
    placement=${BASH_REMATCH[1]} source=${BASH_REMATCH[2]} setting=${BASH_REMATCH[3]}
    owned_lab
    owned_core
    require_stopped
    [[ -f $core/.training-run && ! -L $core/.training-run && -s $state/field-trials &&
       -f $state/field-trial-midfight && $(<"$state/control-exercise") == mass ]] ||
        die 'Expected an existing local field snapshot with deferred decisions'
    current=$(<"$core/.training-run")
    [[ $current =~ ^[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}$ && $current != "$source" &&
       ! -e "$here/../datasets/training/$current/events.jsonl" ]] || die 'Expected a fresh target run'
    [[ $source != none || $setting == 0-0 ]] || die 'No evidence source'
    [[ ! -e $state/field-challenge-run && ! -e $state/field-battle-run ]] || die 'Existing experiment'
    if [[ -n $plan ]]; then
        local name pending_plan pending_meta
        for name in field-trials plan.json; do
            [[ ! -L $plan && -f $plan/$name && ! -L $plan/$name ]] || die 'Expected regular local B5 inputs'
        done
        [[ ! -e $state/field-b5-run && ! -L $state/field-trials ]] || die 'Unexpected B5 state'
        pending_plan=$(mktemp "$state/.b5-plan.XXXXXXXX")
        pending_meta=$(mktemp "$state/.b5-meta.XXXXXXXX")
        install -m644 "$plan/field-trials" "$pending_plan"
        install -m644 "$plan/plan.json" "$pending_meta"
        [[ $(sha256sum < "$pending_plan") == "$digest  -" && $(sha256sum < "$pending_meta") == "$meta  -" ]] ||
            die 'B5 inputs changed during startup'
        mv -T -- "$pending_plan" "$state/field-trials"
        mv -T -- "$pending_meta" "$state/field-b5.json"
        pending=$(mktemp "$state/.b5.XXXXXXXX")
        printf '%s %s %s 2\n' "$current" "$variant" "$source" > "$pending"
        chgrp buddylab "$pending"
        chmod 640 "$pending"
        mv -T -- "$pending" "$state/field-b5-run"
    fi
    if [[ -e $state/field-trial-travel-form ]]; then
        [[ ! -e $state/disabled-travel-form && ! -L $state/field-trial-travel-form ]] || die 'Unexpected form marker'
        mv -T -- "$state/field-trial-travel-form" "$state/disabled-travel-form"
    fi
    chgrp buddylab "$core/.training-run"
    chmod 640 "$core/.training-run"
    local markers=(trace pursuit paired)
    if [[ $placement == natural ]]; then markers+=(natural); fi
    for mark in "${markers[@]}"; do
        [[ ! -L "$state/field-$mark-run" ]] || die 'Linked training marker'
        install -o root -g buddylab -m640 "$core/.training-run" "$state/field-$mark-run"
    done
    pending=$(mktemp "$state/.battle.XXXXXXXX")
    printf '%s %s %s\n' "$current" "$setting" "$source" > "$pending"
    chgrp buddylab "$pending"
    chmod 640 "$pending"
    mv -T -- "$pending" "$state/field-battle-run"
    printf 'Local B trial %s %s %s %s\n' "$current" "$placement" "$setting" "$source"
}
