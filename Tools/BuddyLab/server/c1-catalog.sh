#!/bin/bash
# Local, read-only C1 snapshot. Never connects to the campaign or starts a service.
set -euo pipefail
here=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
source "$here/training-db.sh"
[[ ! -L "$training_lock" ]]
exec 9>>"$training_lock"
flock -n 9
check_db
[[ -f "$lab/owned" && -S "$lab/socket/mysql.sock" && ! -e "$lab/.restore-pending" ]]
[[ -f "$lab/core/.training-owned" && ! -L "$lab/core" ]]
if pgrep -x worldserver >/dev/null; then echo 'Stop the local training world first.' >&2; exit 1; fi
dest="$here/../datasets/c1"
mkdir -p "$dest"
[[ ! -L "$dest" ]]
tmp=$(mktemp -d "$dest/export.XXXXXXXX")
trap 'for file in actors-0.tsv actors-1.tsv paths-0.tsv paths-1.tsv transports-0.tsv transports-1.tsv catalog.sha256; do unlink "$tmp/$file" 2>/dev/null || true; done; rmdir "$tmp"' EXIT
for map in 0 1; do
    db acore_world <<SQL |
START TRANSACTION WITH CONSISTENT SNAPSHOT, READ ONLY;
SELECT 'actor', c.guid,c.id,c.position_x,c.position_y,c.position_z,
       IF(c.npcflag=0,t.npcflag,c.npcflag),t.flags_extra,c.MovementType,c.wander_distance,
       COALESCE(a.path_id,b.path_id,0),t.faction,t.detection_range
FROM creature c JOIN creature_template t ON t.entry=c.id
LEFT JOIN creature_addon a ON c.guid=a.guid
LEFT JOIN creature_template_addon b ON c.id=b.entry
WHERE c.map=$map AND c.phaseMask & 1 AND c.spawnMask & 1 ORDER BY c.guid;
SELECT 'path', w.id,w.point,w.position_x,w.position_y,w.position_z
FROM waypoint_data w JOIN (
    SELECT DISTINCT COALESCE(a.path_id,b.path_id,0) path
    FROM creature c LEFT JOIN creature_addon a ON c.guid=a.guid
    LEFT JOIN creature_template_addon b ON c.id=b.entry
    WHERE c.map=$map AND c.phaseMask & 1 AND c.spawnMask & 1
) p ON p.path=w.id WHERE w.id>0 ORDER BY w.id,w.point;
SELECT 'transport',g.guid,g.id,g.position_x,g.position_y,g.position_z
FROM gameobject g JOIN gameobject_template t ON g.id=t.entry
WHERE g.map=$map AND g.phaseMask & 1 AND g.spawnMask & 1 AND t.type=11 ORDER BY g.guid;
COMMIT;
SQL
    awk -F '\t' -v a="$tmp/actors-$map.tsv" -v p="$tmp/paths-$map.tsv" -v t="$tmp/transports-$map.tsv" '
        $1=="actor" && NF==13 {print substr($0,7)>a; next}
        $1=="path" && NF==6 {print substr($0,6)>p; next}
        $1=="transport" && NF==6 {print substr($0,11)>t; next}
        {exit 1}'
    test -s "$tmp/actors-$map.tsv" && test -s "$tmp/paths-$map.tsv" && test -s "$tmp/transports-$map.tsv" || exit 1
done
(cd "$tmp" && sha256sum -- *.tsv >catalog.sha256 && wc -l -- *.tsv)
for file in actors-0.tsv actors-1.tsv paths-0.tsv paths-1.tsv transports-0.tsv transports-1.tsv catalog.sha256; do
    mv -T -- "$tmp/$file" "$dest/$file"
done
