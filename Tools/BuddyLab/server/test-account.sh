#!/bin/bash
set -Eeuo pipefail
umask 077

base=/opt/buddylab/baseline
run=$base/runtime
console=$run/core/world-console
socket=$run/mysql/mysql.sock
secret=$run/test-account-secret
mode=$1

if [[ $mode == provision && ! -s $secret ]]; then
    [[ -p $console && $(ss -H -ltn 'sport = :8085' | awk '{print $4}') == '127.0.0.1:8085' ]] || {
        printf 'The dedicated loopback worldserver must be running.\n' >&2
        exit 1
    }
    name=BUDDYLAB$(openssl rand -hex 3 | tr '[:lower:]' '[:upper:]')
    password=$(openssl rand -hex 6 | tr '[:lower:]' '[:upper:]')
    [[ $name =~ ^BUDDYLAB[0-9A-F]{6}$ && $password =~ ^[0-9A-F]{12}$ ]]
    printf '%s\n%s\n' "$name" "$password" >"$secret"
fi
if [[ ! -s $secret ]]; then printf 'No lab account secret is available.\n' >&2; exit 1; fi
mapfile -t credential <"$secret"
name=${credential[0]}
password=${credential[1]}
[[ $name =~ ^BUDDYLAB[0-9A-F]{6}$ && $password =~ ^[0-9A-F]{12}$ ]]

if [[ $mode == show-password ]]; then
    printf 'username=%s\npassword=%s\n' "$name" "$password"
    exit
fi
[[ $mode == provision ]]
read -r pid <"$run/world.pid"
[[ -p $console && $pid =~ ^[1-9][0-9]*$ && $(readlink "/proc/$pid/exe") == "$base/bin/worldserver" ]]
account_id() {
    mysql --no-defaults --socket="$socket" --user=root --batch --skip-column-names \
        -e "SELECT id FROM acore_auth.account WHERE username='$name'"
}
if [[ -z $(account_id) ]]; then
    printf 'account create %s %s\n' "$name" "$password" | timeout 5 tee "$console" >/dev/null
fi
for ((attempt=0; attempt<10; attempt++)); do
    if [[ -n $(account_id) ]]; then printf 'Verified local test account: %s\n' "$name"; exit; fi
    sleep 1
done
printf 'World console did not persist the local account.\n' >&2
exit 1
