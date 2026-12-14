#!/bin/bash
# Only the dump client ever uses the campaign socket. All writes target the
# socket-only training instance, checked by both data directory and inode.
set -Eeuo pipefail
umask 077
base=/opt/buddylab/playerbots
run=$base/runtime
lab=/opt/buddylab/druid-training
socket=$lab/socket/mysql.sock
source_socket=$run/mysql/mysql.sock
training_lock=/opt/buddylab/druid-training.lock
[[ "$(readlink -m "$lab")" == /opt/buddylab/druid-training ]]
db(){ mysql --no-defaults --protocol=socket --socket="$socket" -uroot -BN "$@"; }
check_db(){
    [[ -S "$socket" && ! "$socket" -ef "$source_socket" &&
       "$(db -e 'SELECT @@datadir,@@skip_networking')" == "$lab/data/"$'\t'1 ]] || {
        echo "Refusing to use an unverified database." >&2; exit 14; }
}
configure_training_bots(){
    local count=$1 file=$lab/modules/playerbots.conf pending
    [[ $count == 5 || $count == 25 ]] && [[ -f "$file" && ! -L "$file" ]] || return 14
    pending=$(mktemp "$lab/modules/.playerbots.XXXXXXXX")
    if ! awk -v count="$count" '
        /^[[:space:]]*Playerbots\.MinRandomBots[[:space:]]*=/ { min++; $0 = "Playerbots.MinRandomBots = " count }
        /^[[:space:]]*Playerbots\.MaxRandomBots[[:space:]]*=/ { max++; $0 = "Playerbots.MaxRandomBots = " count }
        { print }
        END { if (min != 1 || max != 1) exit 1 }
    ' "$file" >"$pending"; then
        rm -- "$pending"
        return 14
    fi
    if cmp -s "$file" "$pending"; then
        rm -- "$pending"
    else
        chown root:buddylab "$pending"
        chmod 640 "$pending"
        mv -T -- "$pending" "$file"
    fi
}
database(){
    if [[ ! -d "$lab" ]]; then
        mkdir -m711 "$lab"
        touch "$lab/owned"
    fi
    [[ -f "$lab/owned" && ! -L "$lab/owned" && ! -L "$lab/data" && ! -L "$lab/socket" ]] || return 14
    install -d -m700 -o mysql -g mysql "$lab/data"
    install -d -m750 -o mysql -g buddylab "$lab/socket"
    local args=(--no-defaults --user=mysql --datadir="$lab/data" --socket="$socket"
        --pid-file="$lab/socket/db.pid" --skip-networking --mysqlx=OFF --secure-file-priv=NULL
        --skip-log-bin --log-error="$lab/data/error.log" --innodb-buffer-pool-size=384M
        --innodb-flush-log-at-trx-commit=2 --performance-schema=OFF)
    if [[ ! -d "$lab/data/mysql" ]]; then mysqld "${args[@]}" --initialize-insecure 9>&-; fi
    if ! mysqladmin --no-defaults --socket="$socket" -uroot ping >/dev/null 2>&1; then
        mysqld "${args[@]}" --daemonize 9>&-
    fi
    check_db
}
dump_flags=(--quick --no-tablespaces --single-transaction --skip-lock-tables --set-gtid-purged=OFF --hex-blob)
bootstrap(){
    database
    if [[ -f "$lab/ready" ]]; then return; fi
    [[ -S "$source_socket" && -s "$run/worldserver.conf" && ! -f "$lab/world.pid" ]]
    check_db
    mysqldump --no-defaults --protocol=socket --socket="$source_socket" -uroot "${dump_flags[@]}" \
        --databases acore_auth acore_characters acore_playerbots acore_world | db
    check_db
    local token src file
    token=$(openssl rand -hex 24)
    { printf "CREATE USER IF NOT EXISTS 'training'@'localhost' IDENTIFIED BY '%s'; ALTER USER 'training'@'localhost' IDENTIFIED BY '%s';\n" "$token" "$token"
      for file in acore_auth acore_characters acore_world acore_playerbots;do
          printf "GRANT ALL PRIVILEGES ON %s.* TO 'training'@'localhost';\n" "$file"
      done; } | db
    install -d -m750 -o root -g buddylab "$lab/modules"
    for file in worldserver.conf modules/playerbots.conf;do
        src="$run/worldserver.conf"
        if [[ $file == modules/* ]];then src="$base/install/etc/$file";fi
        sed -E 's#^(\s*[[:alnum:]]+DatabaseInfo\s*=\s*"\.;)[^;]+;[^;]+;[^;]+;#\1'"$socket"';training;'"$token"';#;
            s/^(Playerbots.AutoPickTalents|Playerbots.AutoEquipUpgradeLoot|Playerbots.AutoDoQuests) *=.*/\1 = 0/;
            s/^PlayerSaveInterval *=.*/PlayerSaveInterval = 5000/' "$src" > "$lab/$file"
        grep -Fq "$socket;training;$token;" "$lab/$file"
        if grep -qF "$source_socket" "$lab/$file";then echo "Original DB reference detected"; exit 12;fi
        chown root:buddylab "$lab/$file";chmod 640 "$lab/$file"
    done
    unset token
    db -e 'UPDATE acore_characters.characters SET online=0 WHERE online<>0;
           UPDATE acore_auth.account SET online=0 WHERE online<>0;
           DELETE FROM acore_playerbots.playerbots_random_bots WHERE event="add" AND owner=0;'
    mysqldump --no-defaults --protocol=socket --socket="$socket" -uroot "${dump_flags[@]}" \
        --add-drop-database --databases acore_characters acore_playerbots |gzip -1 > "$lab/pristine.sql.gz.partial"
    gzip -t "$lab/pristine.sql.gz.partial"
    mv "$lab/pristine.sql.gz.partial" "$lab/pristine.sql.gz"
    touch "$lab/ready"
    echo "Isolated local data ready"
}
if [[ "${BASH_SOURCE[0]}" == "$0" ]];then
    [[ ! -L "$training_lock" ]]
    exec 9>>"$training_lock"
    flock -n 9
    bootstrap
fi
