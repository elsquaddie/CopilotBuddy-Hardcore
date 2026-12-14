-- Export real world-database spawn identities. Map.dbc filters the map types
-- in the next stage; the player still has to satisfy the live quest conditions.
WITH relations AS (
    SELECT id AS entry, quest, 0 AS object_source, 1 AS starter FROM creature_queststarter
    UNION SELECT id, quest, 0, 0 FROM creature_questender
    UNION SELECT id, quest, 1, 1 FROM gameobject_queststarter
    UNION SELECT id, quest, 1, 0 FROM gameobject_questender
    UNION SELECT id, quest, 0, 1 FROM game_event_creature_quest
    UNION SELECT id, quest, 1, 1 FROM game_event_gameobject_quest
), offers AS (
    SELECT r.* FROM relations r
    JOIN quest_template q ON q.ID = r.quest
    WHERE q.MinLevel <= 30
      AND NOT EXISTS (SELECT 1 FROM disables d WHERE d.sourceType = 1 AND d.entry = q.ID)
), creature_events AS (
    SELECT guid, GROUP_CONCAT(eventEntry ORDER BY eventEntry) AS events
    FROM game_event_creature GROUP BY guid
), object_events AS (
    SELECT guid, GROUP_CONCAT(eventEntry ORDER BY eventEntry) AS events
    FROM game_event_gameobject GROUP BY guid
)
SELECT r.quest, r.entry, s.guid AS spawn, s.map, s.phaseMask, s.zoneId, s.areaId,
       t.faction, s.position_x, s.position_y, s.position_z, s.orientation,
       r.object_source, r.starter, COALESCE(e.events, '0') AS events
FROM offers r
JOIN creature s ON r.object_source = 0 AND s.id = r.entry AND s.spawnMask & 1
JOIN creature_template t ON t.entry = s.id
LEFT JOIN creature_events e ON e.guid = s.guid
UNION ALL
SELECT r.quest, r.entry, s.guid, s.map, s.phaseMask, s.zoneId, s.areaId,
       COALESCE(t.faction, 0), s.position_x, s.position_y, s.position_z, s.orientation,
       r.object_source, r.starter, COALESCE(e.events, '0')
FROM offers r
JOIN gameobject s ON r.object_source = 1 AND s.id = r.entry AND s.spawnMask & 1
JOIN gameobject_template g ON g.entry = s.id
LEFT JOIN gameobject_template_addon t ON t.entry = s.id
LEFT JOIN object_events e ON e.guid = s.guid
ORDER BY map, zoneId, quest, starter DESC, object_source, spawn;
