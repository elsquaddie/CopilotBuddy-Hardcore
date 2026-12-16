#!/bin/bash
# Keep the baseline realm separate from Playerbots and the system services of other distros.
set -Eeuo pipefail
cd /opt/buddylab/baseline
run=$PWD/runtime
socket=$run/mysql/mysql.sock
listen() { ss -H -ltn "sport = :$1" | awk '{print $4}'; }
owned() {
    local pid
    read -r pid < "$run/$1.pid"
    [[ $pid =~ ^[1-9][0-9]*$ && $(readlink "/proc/$pid/exe") == "$2" ]]
}
if [[ ${1:-} == prepare ]]; then
    if [[ -z $(listen 13316) && -z $(listen 3724) && -z $(listen 8085) ]] &&
        systemctl is-active --quiet mysql; then
        # On WSL cold boot Ubuntu may already have opened the same InnoDB files.
        # Only hand off a proven idle, dedicated BuddyLab database.
        pid=$(systemctl show mysql -p MainPID --value)
        [[ $pid =~ ^[1-9][0-9]*$ && $(readlink "/proc/$pid/exe") == /usr/sbin/mysqld ]]
        [[ $(mysql --no-defaults --protocol=socket --socket=/var/run/mysqld/mysqld.sock -uroot -BN <<'SQL'
SELECT @@datadir='/var/lib/mysql/' AND @@pid_file='/var/run/mysqld/mysqld.pid'
AND NOT EXISTS (SELECT 1 FROM information_schema.schemata WHERE schema_name NOT IN
    ('mysql','information_schema','performance_schema','sys','acore_auth','acore_characters','acore_world'))
AND NOT EXISTS (SELECT 1 FROM information_schema.processlist WHERE id<>CONNECTION_ID()
    AND user NOT IN ('event_scheduler','system user'))
AND NOT EXISTS (SELECT 1 FROM acore_characters.characters WHERE online<>0)
AND (SELECT name FROM acore_auth.realmlist WHERE id=1)='BuddyLab Local';
SQL
        ) == 1 && $(cat /var/run/mysqld/mysqld.pid) == "$pid" ]]
        systemctl stop mysql
    fi
    exit 0
fi
[[ ${1:-} == check ]]
for port in 3724 8085 13316; do [[ $(listen "$port") == "127.0.0.1:$port" ]]; done
owned mysql/mysql /usr/sbin/mysqld
owned world "$PWD/bin/worldserver"
owned auth "$PWD/bin/authserver"
[[ $(mysql --no-defaults --protocol=socket --socket="$socket" -uroot -BN -e \
    "SELECT COUNT(*) FROM acore_auth.realmlist WHERE address<>'127.0.0.1' OR localAddress<>'127.0.0.1' OR port<>8085") == 0 ]]
python3 -B "$(dirname "$0")/f2_hero.py" check
