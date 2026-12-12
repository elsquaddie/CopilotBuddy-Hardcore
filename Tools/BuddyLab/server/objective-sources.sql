-- Only known direct sources near the objective footprint. A quest POI
-- supplies X/Y, but on a multi-storey route its surface can be the roof.
WITH objectives AS (
    SELECT p.QuestID, p.ObjectiveIndex, p.MapID, p.id, AVG(pt.X) AS x, AVG(pt.Y) AS y,
        CASE p.ObjectiveIndex
          WHEN 0 THEN q.RequiredNpcOrGo1
          WHEN 1 THEN q.RequiredNpcOrGo2
          WHEN 2 THEN q.RequiredNpcOrGo3
          WHEN 3 THEN q.RequiredNpcOrGo4
          WHEN 4 THEN q.RequiredItemId1
          WHEN 5 THEN q.RequiredItemId2
          WHEN 6 THEN q.RequiredItemId3
          WHEN 7 THEN q.RequiredItemId4
          WHEN 8 THEN q.RequiredItemId5
          WHEN 9 THEN q.RequiredItemId6
        END AS target
    FROM quest_poi p
    JOIN quest_template q ON q.ID=p.QuestID
    JOIN quest_poi_points pt ON pt.QuestID=p.QuestID AND pt.Idx1=p.id
    WHERE p.ObjectiveIndex BETWEEN 0 AND 9
    GROUP BY p.QuestID, p.id, p.ObjectiveIndex, p.MapID, q.ID
), anchors AS (
    SELECT o.*, o.target AS creature, 0 AS object_id FROM objectives o
      WHERE o.ObjectiveIndex<4 AND o.target>0
    UNION ALL
    SELECT o.*, 0, -o.target FROM objectives o
      WHERE o.ObjectiveIndex<4 AND o.target<0
    UNION ALL
    SELECT o.*, t.entry, 0 FROM objectives o
      JOIN creature_loot_template l ON l.Item=o.target AND l.Reference=0
      JOIN creature_template t ON t.lootid=l.Entry
      WHERE o.ObjectiveIndex>=4 AND o.target>0
    UNION ALL
    SELECT o.*, 0, t.entry FROM objectives o
      JOIN gameobject_loot_template l ON l.Item=o.target AND l.Reference=0
      JOIN gameobject_template t ON t.type=3 AND t.Data1=l.Entry
      WHERE o.ObjectiveIndex>=4 AND o.target>0
)
SELECT a.QuestID,a.ObjectiveIndex,s.map,s.phaseMask,s.position_x,s.position_y,s.position_z
FROM anchors a JOIN creature s ON s.id=a.creature AND s.map=a.MapID
WHERE a.creature<>0 AND s.spawnMask & 1 AND ABS(s.position_x-a.x)<=32 AND ABS(s.position_y-a.y)<=32
UNION
SELECT a.QuestID,a.ObjectiveIndex,s.map,s.phaseMask,s.position_x,s.position_y,s.position_z
FROM anchors a JOIN gameobject s ON s.id=a.object_id AND s.map=a.MapID
WHERE a.object_id<>0 AND s.spawnMask & 1 AND ABS(s.position_x-a.x)<=32 AND ABS(s.position_y-a.y)<=32;
