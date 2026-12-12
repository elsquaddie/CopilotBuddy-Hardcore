"""Build game-only clocks without modifying pinned sources or host clocks."""
from pathlib import Path
from hardcore_patch import change, write_if_changed


def world_main(path):
    body = path.read_text()
    start = body.index('void WorldUpdateLoop()\n{')
    warnings = body.index('    LoginDatabase.WarnAboutSyncQueries(true);', start)
    step = body.index('        realCurrTime = getMSTime();', warnings)
    service = body.index('#ifdef _WIN32', step)
    end = body.index('    sScriptMgr->OnDatabaseWarnAboutSyncQueries(false);', service)
    if body[step:service].count('sWorld->Update(diff);') != 1:
        raise ValueError('Unknown world update loop')
    return (body[:start] + '#include "WorldClock.h"\n\nvoid WorldUpdateLoop()\n{\n'
            '    LabClock::Driver driver;\n' + body[warnings:step]
            + '        sWorld->Update(driver.advance());\n'
            '        driver.checkpoint();\n\n' + body[service:end]
            + '    driver.checkpoint(true);\n' + body[end:])


# Only rebuild hot game units when the pinned lab binaries were built at -O0.
# The other objects still use their original precompiled header.
HOT = ('Maps/Map', 'Maps/MapMgr', 'Entities/Unit/Unit', 'Entities/Object/Object',
       'Entities/Creature/Creature', 'Entities/Player/Player', 'Entities/GameObject/GameObject',
       'Grids/Notifiers/GridNotifiers', 'Movement/MotionMaster', 'Movement/Spline/MoveSpline',
       'Movement/MovementGenerators/RandomMovementGenerator', 'AI/CreatureAI',
       'World/World', 'Scripting/ScriptMgr', 'Combat/CombatManager', 'Spells/SpellHistory',
       'AI/SmartScripts/SmartScript', 'AI/SmartScripts/SmartAI', 'AI/CoreAI/UnitAI',
       'Entities/Object/Position', 'Grids/GridTerrainData', 'Maps/MapCollisionData', 'Maps/MapUpdater',
       'Combat/ThreatManager', 'Movement/MovementGenerators/PathGenerator', 'Movement/Spline/MoveSplineInit')


def edge(graph, name):
    start = graph.index(f'build {name}: ')
    return graph[start:graph.index('\n\n', start)]


def paced_map(src, overlay):
    header = Path(__file__).parent / 'hardcore/MapInterest.h'
    write_if_changed(overlay / header.name, header.read_text())
    text = src.read_text()
    start = text.index('void Map::UpdateNonPlayerObjects(')
    end = text.index('void Map::AddObjectToPendingUpdateList(', start)
    loop = text[start:end]
    loop = change(loop, '_pendingAddUpdatableObjectList.clear();',
                  '_pendingAddUpdatableObjectList.clear();\n    LabInterest::Updates updates(this);')
    if loop.count('obj->Update(diff);') != 2:
        raise ValueError('Unknown map object update loop')
    loop = loop.replace('obj->Update(diff);', 'updates.Update(obj, i, diff, true);', 1)
    loop = change(loop, 'obj->Update(diff);', 'updates.Update(obj, i, diff, false);')
    loop = change(loop, '_RemoveObjectFromUpdateList(obj);',
                  'updates.Swapped(i, _updatableObjectList.size() - 1);\n                _RemoveObjectFromUpdateList(obj);')
    write_if_changed(overlay / src.name, text[:start] + '#include "MapInterest.h"\n' + loop + text[end:])


def optimize_archive(graph, overlay, replacements, directory, name, selected):
    prefix = f'{directory}/CMakeFiles/{name}.dir/'
    archive = f'{directory}/lib{name}.a'
    original = link = edge(graph, archive)
    hot = overlay / 'hot'
    if name != 'game':
        hot = hot / name
    hot.mkdir(parents=True, exist_ok=True)
    rules = []
    pch = prefix + 'cmake_pch.hxx.pch'
    compiled = str(hot / 'cmake_pch.hxx.pch')
    if f'build {pch}:' in graph:
        header = edge(graph, pch)
        rules.append(header.replace(pch, compiled).replace(' -O0 ', ' -O2 '))
    objects = [item for item in original.splitlines()[0].split()
               if item.startswith(prefix) and item.endswith('.cpp.o')]
    for obj in objects:
        if not selected(obj[len(prefix):-6]):
            continue
        output = str(hot / Path(obj).name)
        rule = edge(graph, obj).replace(obj, output).replace(' -O0 ', ' -O2 ')
        rule = rule.replace(str(overlay.parents[1] / 'build' / pch), compiled)
        rules.append(rule.replace(pch, compiled))
        link = change(link, obj, output)
    replacements[archive] = str(overlay / Path(archive).name)
    return change(graph, original, link) + '\n\n' + '\n\n'.join(rules) + '\n'


def optimized(graph, overlay, replacements):
    src = overlay.parents[1] / 'source/src/server/game/Maps/Map.cpp'
    paced_map(src, overlay)
    replacements[str(src)] = str(overlay / 'Map.cpp')
    geometry = {'Vector3', 'Vector2', 'Matrix3', 'AABox', 'Ray', 'Triangle'}
    for directory, name, select in (
        ('src/server/game', 'game', HOT.__contains__),
        ('src/common', 'common', lambda s: s.startswith('Collision/') or s.endswith('/EventProcessor')),
        ('deps/g3dlite', 'g3dlib', lambda s: Path(s).name in geometry),
        ('deps/recastnavigation/Detour', 'Detour', lambda s: True),
    ):
        graph = optimize_archive(graph, overlay, replacements, directory, name, select)
    return graph


def configure(graph, root, overlay, replacements):
    graph = optimized(graph, overlay, replacements)
    src = root / 'source/src/server/apps/worldserver/Main.cpp'
    write_if_changed(overlay / 'Main.cpp', world_main(src))
    header = Path(__file__).parent / 'hardcore/WorldClock.h'
    write_if_changed(overlay / header.name, header.read_text())
    main = 'src/server/apps/CMakeFiles/worldserver.dir/worldserver/Main.cpp.o'
    replacements.update({str(src): str(overlay / 'Main.cpp'), main: str(overlay / 'Main.cpp.o')})
    start = graph.index('build src/server/apps/worldserver: ')
    end = graph.index('\n\n', start)
    link = graph[start:end]
    rules = ['\nrule lab_clock_archive',
             '  command = objcopy --redefine-sym _ZNSt6chrono3_V212steady_clock3nowEv=LabSteadyNow'
             ' --redefine-sym _ZNSt6chrono3_V212system_clock3nowEv=LabGameNow'
             ' --redefine-sym time=LabGameTime $in $out\n']
    for archive in ('src/server/game/libgame.a', 'src/server/scripts/libscripts.a', 'modules/libmodules.a'):
        target = str(overlay / ('timed-' + Path(archive).name))
        if link.count(archive) < 2:
            raise ValueError('Missing link dependency ' + archive)
        link = link.replace(archive, target)
        rules.append(f'build {target}: lab_clock_archive {archive}')
    return '\n'.join(rules) + '\n\n' + change(graph, graph[start:end], link)
