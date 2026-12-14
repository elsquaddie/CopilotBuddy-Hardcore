# Sourced only by training.sh while its exclusive lock is held.
battle_prepare() {
    local mode=$1 current source setting placement mark pending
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
