#!/bin/bash
set -Eeuo pipefail

base=/opt/buddylab/playerbots
test -s "$base/runtime/world.pid"
read -r worldpid <"$base/runtime/world.pid"
[[ $worldpid =~ ^[1-9][0-9]*$ ]]
exe=$(readlink "/proc/$worldpid/exe")
[[ $exe == "$base/install/bin/worldserver" || $exe == "$base/runtime/leveling-bin/worldserver" || $exe == "$base/runtime/hardcore-bin/worldserver" ]]
mysql --no-defaults --protocol=socket --socket="$base/runtime/mysql/mysql.sock" \
    --user=root --batch --skip-column-names --raw <<'SQL'
SELECT JSON_OBJECT(
    'schemaVersion', 1, 'source', 'playerbots_character_database',
    'coreRevision', '03fe795879c9b076116d7fcbc19499dfc871a48c',
    'moduleRevision', 'b239315262c40ddb968ed6f14878aded345e908a',
    'observedAtUtc', DATE_FORMAT(UTC_TIMESTAMP(6), '%Y-%m-%dT%H:%i:%s.%fZ'),
    'realm', (SELECT name FROM acore_auth.realmlist WHERE id=1),
    'accounts', (SELECT COUNT(*) FROM acore_auth.account WHERE username LIKE 'labpb%'),
    'characters', (SELECT COUNT(*) FROM acore_characters.characters c JOIN acore_auth.account a ON a.id=c.account
      WHERE a.username LIKE 'labpb%'),
    'moduleTables', (SELECT COUNT(*) FROM information_schema.tables WHERE table_schema='acore_playerbots'),
    'onlineBots', (SELECT JSON_ARRAYAGG(JSON_OBJECT('guid', c.guid, 'name', c.name, 'race', c.race, 'class', c.class,
        'level', c.level, 'xp', c.xp, 'money', c.money, 'played', c.totaltime, 'zone', c.zone, 'health', c.health,
        'skills', (SELECT JSON_OBJECTAGG(CAST(s.skill AS CHAR), JSON_ARRAY(s.value, s.max))
          FROM acore_characters.character_skills s WHERE s.guid=c.guid
          AND s.skill IN (129,164,165,171,182,185,186,197,202,333,356,393,755,773)),
        'freeNormal', 16 + (SELECT COALESCE(SUM(t.ContainerSlots),0)
          FROM acore_characters.character_inventory b JOIN acore_characters.item_instance i ON b.item=i.guid
          JOIN acore_world.item_template t ON i.itemEntry=t.entry WHERE b.guid=c.guid AND b.bag=0
          AND b.slot BETWEEN 19 AND 22 AND t.class=1 AND t.subclass=0)
          - (SELECT COUNT(*) FROM acore_characters.character_inventory s
          WHERE s.guid=c.guid AND ((s.bag=0 AND s.slot BETWEEN 23 AND 38)
          OR s.bag IN (SELECT b.item FROM acore_characters.character_inventory b
          JOIN acore_characters.item_instance i ON b.item=i.guid JOIN acore_world.item_template t ON i.itemEntry=t.entry
          WHERE b.guid=c.guid AND b.bag=0 AND b.slot BETWEEN 19 AND 22 AND t.class=1 AND t.subclass=0))),
        'activeQuests', (SELECT COUNT(*) FROM acore_characters.character_queststatus s WHERE s.guid=c.guid),
        'ready', (SELECT COUNT(*) FROM acore_characters.character_queststatus s WHERE s.guid=c.guid AND s.status=1),
        'rewarded', (SELECT COUNT(*) FROM acore_characters.character_queststatus_rewarded r WHERE r.guid=c.guid),
        'map', c.map, 'position', JSON_ARRAY(c.position_x, c.position_y, c.position_z)))
      FROM acore_characters.characters c JOIN acore_auth.account a ON a.id=c.account
      WHERE a.username LIKE 'labpb%' AND c.online=1));
SQL
