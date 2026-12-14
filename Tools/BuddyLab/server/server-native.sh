#!/bin/bash
set -Eeuo pipefail
umask 077

base=/opt/buddylab/baseline
variant=${3:-baseline}
profile=${4:-default}
worldsettings=()
botsettings=()
if [[ ( $profile == leveling || $profile == hardcore ) && $variant == playerbots ]]; then
    # DK stats start at 55. Hide that expansion in this capped realm only.
    worldsettings=('Expansion=1' 'StartPlayerLevel=1' 'MaxPlayerLevel=30')
    botsettings=(
        'Playerbots.MinRandomBots=5' 'Playerbots.MaxRandomBots=5' 'Playerbots.RandomBotAccountCount=2'
        'Playerbots.RandomBotMinLevel=1' 'Playerbots.RandomBotMaxLevel=30'
        'Playerbots.DisableRandomLevels=1' 'Playerbots.RandombotStartingLevel=1'
        'Playerbots.RandomBotFixedLevel=0' 'Playerbots.DisableDeathKnightLogin=1'
        'Playerbots.BotActiveAlone=100' 'Playerbots.botActiveAloneSmartScale=0'
        'Playerbots.DisabledWithoutRealPlayer=0' 'Playerbots.RandomBotAutologin=1'
        'Playerbots.RandomBotXPRate=5.0' 'Playerbots.AutoDoQuests=1'
        'Playerbots.RandomBotMaps=0,1,530' 'Playerbots.RandomBotUpdateInterval=5'
        'Playerbots.MinRandomBotRandomizeTime=2592000' 'Playerbots.MaxRandomBotRandomizeTime=2592000'
    )
    if [[ $profile == hardcore ]]; then
        campaign_slots=$(sed -nE 's/^constexpr size_t Size = ([0-9]+);$/\1/p' "$(dirname "$0")/hardcore/Hardcore.h")
        [[ $campaign_slots =~ ^[1-9][0-9]*$ ]]
        botsettings+=("Playerbots.MinRandomBots=$campaign_slots" "Playerbots.MaxRandomBots=$campaign_slots")
        # Lab calibration, separate from the external game and baseline realm.
        # One map worker per potential starting continent on the accelerated lab.
        worldsettings+=('MapUpdate.Threads=3')
        for kind in Normal Elite.Elite Elite.RARE Elite.RAREELITE Elite.WORLDBOSS; do
            worldsettings+=("Rate.Creature.$kind.Damage=1.5" "Rate.Creature.$kind.SpellDamage=1.5")
        done
        botsettings+=(
            'Playerbots.CriticalHealth=38' 'Playerbots.LowHealth=58' 'Playerbots.MediumHealth=75'
            'Playerbots.AlmostFullHealth=92' 'Playerbots.LowMana=28'
            'Playerbots.BotCheats=""' 'Playerbots.RandomBotXPRate=1.0'
            'Playerbots.ReviveBotWhenSummoned=0' 'Playerbots.AutoTeleportForLevel=0'
            'Playerbots.AutoLearnTrainerSpells=0' 'Playerbots.AutoLearnQuestSpells=0'
            'Playerbots.AutoUpgradeEquip=0' 'Playerbots.AutoEquipUpgradeLoot=1'
            'Playerbots.RpgStatusProbWeight.DoQuest=95' 'Playerbots.RpgStatusProbWeight.GoGrind=25'
            'Playerbots.RpgStatusProbWeight.DoGather=35' 'Playerbots.RpgStatusProbWeight.TravelFlight=0'
            'Playerbots.RpgStatusProbWeight.OutdoorPvp=0' 'Playerbots.RpgStatusProbWeight.WanderRandom=4'
            'Playerbots.RpgStatusProbWeight.WanderNpc=6'
        )
    fi
elif [[ $profile != default ]]; then
    printf 'Invalid BuddyLab server profile.\n' >&2
    exit 2
fi
bin=$base/bin
assets=$base/assets
datadir=/var/lib/mysql
authport=3724
worldport=8085
realm='BuddyLab Local'
user=buddylab
dbhost=127.0.0.1
dbport=13316
databases=(auth world characters)
if [[ $variant == playerbots ]]; then
    base=/opt/buddylab/playerbots
    bin=$base/install/bin
    datadir=$base/mysql-data
    authport=13724
    worldport=18085
    realm='BuddyLab Playerbots'
    dbhost='.'
    databases+=(playerbots)
elif [[ $variant != baseline ]]; then
    printf 'Unknown BuddyLab server variant.\n' >&2
    exit 2
fi
run=$base/runtime
log=$base/logs
sock=$run/mysql/mysql.sock
mysql_network=(--bind-address=127.0.0.1 --port="$dbport")
db_user_host=127.0.0.1
if [[ $variant == playerbots ]]; then
    mysql_network=(--skip-networking --plugin-load-add=auth_socket.so)
    dbport=$sock
    db_user_host=localhost
fi
mode=${2:-world}

running() {
    local name=$1 binary=$2 pid pidfile
    pidfile=$run/$name.pid
    if [[ $name == mysql ]]; then pidfile=$run/mysql/mysql.pid; fi
    [[ -s $pidfile ]] || return 1
    read -r pid <"$pidfile"
    [[ $pid =~ ^[1-9][0-9]*$ && $(readlink "/proc/$pid/exe") == "$binary" ]]
}

stop() {
    local name=$1 binary=$2 signal=$3 pid
    if ! running "$name" "$binary"; then return; fi
    read -r pid <"$run/$name.pid"
    kill -s "$signal" "$pid"
    for ((i=0; i<120; i++)); do
        if ! running "$name" "$binary"; then
            rm -f "$run/$name.pid"
            return
        fi
        sleep 1
    done
    printf 'Timed out waiting for %s PID %s to stop\n' "$name" "$pid" >&2
    return 1
}

listen() {
    ss -H -ltn "sport = :$1" | awk '{print $4}'
}

wait_listen() {
    local name=$1 binary=$2 port=$3
    for ((i=0; i<90; i++)); do
        if [[ $(listen "$port") == "127.0.0.1:$port" ]] && running "$name" "$binary"; then return; fi
        if ! running "$name" "$binary"; then break; fi
        sleep 2
    done
    printf '%s failed to bind to 127.0.0.1:%s, inspect %s/%s.log\n' "$name" "$port" "$log" "$name" >&2
    return 1
}

sql() {
    mysql --no-defaults --protocol=socket --socket="$sock" --user=root "$@"
}

render() {
    local template=$1 output=$2
    shift 2
    cp "$template" "$output"
    for setting in "$@"; do
        local key=${setting%%=*} value=${setting#*=}
        key=${key//./\\.}
        sed -i -E "s@^$key[[:space:]]*=.*@${setting%%=*} = $value@" "$output"
    done
    chown root:"$user" "$output"
    chmod 0640 "$output"
}

install -d -m 0755 "$run"
exec 9>"$run/lifecycle.lock"
flock -x 9
worldbin=$bin/worldserver
if [[ $variant == playerbots ]] && running world "$run/leveling-bin/worldserver"; then
    worldbin=$run/leveling-bin/worldserver
elif [[ $variant == playerbots ]] && running world "$run/hardcore-bin/worldserver"; then
    worldbin=$run/hardcore-bin/worldserver
fi
if [[ $1 == stop ]]; then
    stop world "$worldbin" INT
    stop auth "$bin/authserver" TERM
    if running mysql /usr/sbin/mysqld; then
        mysqladmin --no-defaults --socket="$sock" --user=root shutdown
    fi
    printf 'Stopped only dedicated BuddyLab server processes.\n'
    exit
fi

[[ $1 == start && ( $mode == database || $mode == auth || $mode == world || ( $mode == storage && $variant == playerbots ) ) ]]
if [[ $mode != storage && ( ! -x $bin/dbimport || ! -x $bin/authserver ) ]]; then
    printf 'Build the pinned tools for %s before starting it.\n' "$variant" >&2
    exit 1
fi
if [[ $mode == world ]]; then
    for file in "$bin/worldserver" "$assets/dbc/Map.dbc" "$assets/vmaps/000.vmtree"; do
        if [[ ! -s $file ]]; then printf 'World prerequisite missing: %s\n' "$file" >&2; exit 1; fi
    done
    for marker in "$assets/terrain.ready" "$assets/collision.ready"; do
        if [[ ! -f $marker ]]; then printf 'World asset extraction incomplete: %s\n' "$marker" >&2; exit 1; fi
    done
    if [[ ! -s $assets/world-assets.ready ]]; then printf 'Movement tiles are pending. Use this start for connection checks only.\n'; fi
fi

if ! getent passwd "$user" >/dev/null; then
    useradd --system --no-create-home --shell /usr/sbin/nologin "$user"
fi
install -d -m 0755 "$run" "$log"
install -d -o mysql -g mysql -m 0755 "$run/mysql"
install -d -o "$user" -g "$user" -m 0750 "$run/core"
install -d -o "$user" -g "$user" -m 0700 "$run/core/tmp"
install -d -m 0700 "$run/import-tmp"
if ! running mysql /usr/sbin/mysqld; then
    mysql_defaults=()
    if [[ $variant == playerbots ]]; then
        mysql_defaults=(--no-defaults)
        if [[ ! -d $datadir/mysql ]]; then
            install -d -o mysql -g mysql -m 0750 "$datadir"
            /usr/sbin/mysqld --no-defaults --initialize-insecure --user=mysql --datadir="$datadir" \
                >"$log/mysql-initialize.log" 2>&1
        fi
    elif [[ -n $(listen "$dbport") ]]; then
        printf 'Lab database port %s is occupied\n' "$dbport" >&2
        exit 1
    fi
    nohup /usr/sbin/mysqld "${mysql_defaults[@]}" --user=mysql "${mysql_network[@]}" --mysqlx=OFF \
        --socket="$sock" --pid-file="$run/mysql/mysql.pid" --datadir="$datadir" --log-error="$run/mysql/error.log" \
        >"$log/mysql.log" 2>&1 </dev/null 9>&- &
    for ((i=0; i<60; i++)); do
        if mysqladmin --no-defaults --socket="$sock" --user=root ping --silent >/dev/null 2>&1; then break; fi
        sleep 1
    done
    if [[ $variant == baseline ]]; then wait_listen mysql /usr/sbin/mysqld "$dbport"; fi
fi

if [[ $variant == playerbots ]]; then
    sql -e "ALTER USER 'root'@'localhost' IDENTIFIED WITH auth_socket;"
fi
if [[ ! -s $run/database-secret ]]; then openssl rand -hex 24 >"$run/database-secret"; fi
read -r password <"$run/database-secret"
for db in "${databases[@]}"; do
    sql <<SQL
CREATE DATABASE IF NOT EXISTS acore_$db DEFAULT CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci;
CREATE USER IF NOT EXISTS '$user'@'$db_user_host' IDENTIFIED BY '$password';
GRANT ALL PRIVILEGES ON acore_$db.* TO '$user'@'$db_user_host';
SQL
done
if [[ $mode == storage ]]; then
    sql --batch -e 'SELECT @@datadir AS datadir, @@skip_networking AS socket_only;'
    exit
fi

db_connection="$dbhost;$dbport;$user;$password"
config=("LoginDatabaseInfo=\"$db_connection;acore_auth\"")
config+=("WorldDatabaseInfo=\"$db_connection;acore_world\"")
config+=("CharacterDatabaseInfo=\"$db_connection;acore_characters\"")
if [[ $variant == playerbots ]]; then
    if running world "$worldbin"; then
        active=default
        if [[ -f $run/world.profile ]]; then read -r active <"$run/world.profile"; fi
        if [[ $active != "$profile" ]]; then
            printf 'The Playerbots world is already running with the %s profile. Stop it before switching profiles.\n' "$active" >&2
            exit 1
        fi
    fi
    if [[ ( $profile == leveling || $profile == hardcore ) && $mode == world ]]; then
        if ! running world "$worldbin"; then
            worldbin=$run/$profile-bin/worldserver
            if [[ $profile == hardcore ]]; then
                source "$(dirname "$0")/hardcore-reserve.sh"
                install -d -m 0755 "$run/hardcore-bin"
                install -d -o "$user" -g "$user" -m 0750 "$run/core/hardcore"
                python3 -B "$(dirname "$0")/build-leveling.py" --hardcore
                install -m 0755 "$run/hardcore-build/worldserver" "$worldbin"
                prepare_slots
                index="$run/core/hardcore/objectives.tsv"
                source_file="$(dirname "$0")/objective-sources.sql"
                if [[ ! -s "$index" || "$source_file" -nt "$index" ]]; then
                    sql -BN acore_world < "$source_file" > "$index.next"
                    [[ -s "$index.next" ]]
                    chown "$user:$user" "$index.next"
                    mv -T "$index.next" "$index"
                fi
                index="$run/core/hardcore/quest-sources.tsv"
                sql -BN acore_world < "$(dirname "$0")/quest-catalog.sql" |
                    python3 -B "$(dirname "$0")/quest-catalog.py" "$assets" > "$index.next"
                [[ -s "$index.next" ]]
                chown "$user:$user" "$index.next"
                mv -T "$index.next" "$index"
            elif [[ ! -x $worldbin ]]; then
                python3 -B "$(dirname "$0")/build-leveling.py"
            fi
            python3 "$(dirname "$0")/leveling-spells.py"
        fi
        assets="$run/leveling-assets"
    fi
    moduleconf=$base/install/etc/modules
    modulesource=$base/source/modules/mod-playerbots
    install -d -m 0755 "$moduleconf"
    chgrp "$user" "$base/install" "$base/install/bin" "$base/install/etc" "$moduleconf" \
        "$base/source" "$base/source/modules" "$modulesource" "$modulesource/data" "$modulesource/data/sql"
    chgrp -R "$user" "$modulesource/data/sql/playerbots"
    render "$modulesource/conf/playerbots.conf.dist" "$moduleconf/playerbots.conf" \
        "PlayerbotsDatabaseInfo=\"$db_connection;acore_playerbots\"" \
        'Playerbots.MinRandomBots=2' 'Playerbots.MaxRandomBots=2' 'Playerbots.AddClassAccountPoolSize=0' \
        'Playerbots.RandomBotAccountPrefix="labpb"' 'Playerbots.RandomBotRandomPassword=1' \
        'Playerbots.RandomBotMaxLevel=5' 'Playerbots.RandomBotMaps=1' \
        'Playerbots.RandomBotAllianceRatio=0' 'Playerbots.RandomBotHordeRatio=100' \
        'Playerbots.RandomBotJoinLfg=0' 'Playerbots.RandomBotJoinBG=0' \
        "${botsettings[@]}"
fi
if [[ ! -f $run/dbimport.ready ]]; then
    render "$base/source/src/tools/dbimport/dbimport.conf.dist" "$run/dbimport.conf" "${config[@]}"
    if ! TMPDIR="$run/import-tmp" "$bin/dbimport" -c "$run/dbimport.conf" >"$log/dbimport.log" 2>&1; then
        printf 'Database import failed. Inspect the private log %s/dbimport.log\n' "$log" >&2
        exit 1
    fi
    sql <<SQL
UPDATE acore_auth.realmlist SET name='$realm', address='127.0.0.1',
  localAddress='127.0.0.1', localSubnetMask='255.0.0.0', port=$worldport WHERE id=1;
SQL
    touch "$run/dbimport.ready"
fi
sql --batch -e 'SELECT VERSION() AS mysql_version; SELECT COUNT(*) AS realm_rows FROM acore_auth.realmlist; SELECT COUNT(*) AS quest_templates FROM acore_world.quest_template;'
if [[ $mode == database ]]; then exit; fi

render "$base/source/src/server/apps/authserver/authserver.conf.dist" "$run/authserver.conf" \
    "${config[0]}" 'BindIP="127.0.0.1"' "RealmServerPort=$authport" 'Updates.EnableDatabases=0'

if ! running auth "$bin/authserver"; then
    if [[ -n $(listen "$authport") ]]; then printf 'Lab auth port %s is occupied\n' "$authport" >&2; exit 1; fi
    (cd "$run/core"; exec nohup setpriv --reuid="$user" --regid="$user" --init-groups \
        "$bin/authserver" -c "$run/authserver.conf") >"$log/auth.log" 2>&1 </dev/null 9>&- &
    echo $! >"$run/auth.pid"
    sleep 1
    wait_listen auth "$bin/authserver" "$authport"
fi
if [[ $mode == auth ]]; then
    ss -H -ltn "sport = :$authport"
    exit
fi

render "$base/source/src/server/apps/worldserver/worldserver.conf.dist" "$run/worldserver.conf" \
    "${config[@]}" 'BindIP="127.0.0.1"' "WorldServerPort=$worldport" 'Updates.EnableDatabases=0' \
    'SOAP.Enabled=0' 'Ra.Enable=0' 'Console.Enable=1' 'PlayerSaveInterval=10000' "DataDir=\"$assets\"" "${worldsettings[@]}"

if ! running world "$worldbin"; then
    if [[ -n $(listen "$worldport") ]]; then printf 'Lab world port %s is occupied\n' "$worldport" >&2; exit 1; fi
    fifo=$run/core/world-console
    if [[ ! -p $fifo ]]; then
        mkfifo -m 0600 "$fifo"
        chown "$user:$user" "$fifo"
    fi
    (cd "$run/core"; export TMPDIR="$run/core/tmp"; exec nohup setpriv --reuid="$user" --regid="$user" --init-groups bash -c \
        'exec 3<>"$1"; exec "$2" -c "$3" <&3 3>&-' _ "$fifo" "$worldbin" "$run/worldserver.conf") \
        >"$log/world.log" 2>&1 </dev/null 9>&- &
    echo $! >"$run/world.pid"
    printf '%s\n' "$profile" >"$run/world.profile"
    sleep 1
    wait_listen world "$worldbin" "$worldport"
fi
printf 'Listening on WSL IPv4 loopback only\n'
ss -H -ltn "( sport = :$authport or sport = :$worldport or sport = :13316 )"
