"""Incrementally build an isolated Playerbots realm with a persistent cohort.

Do not edit the pinned upstream source, its Ninja graph, or the normal server.
Recompile only changed module units, then link a separate executable.
"""
from pathlib import Path
import hashlib
import os
import re
import subprocess
import sys

root = Path('/opt/buddylab/playerbots')
work = root / 'build'
training = sys.argv[1:] == ['--training']
hardcore = training or sys.argv[1:] == ['--hardcore']
if sys.argv[1:] and not hardcore:
    raise SystemExit('Expected --training, --hardcore or no arguments')
overlay = root / 'runtime' / ('hardcore-build' if hardcore else 'leveling-bin')
if training:
    overlay = root / 'runtime/training-build'
source = root / 'source/modules/mod-playerbots/src/Bot/RandomPlayerbotMgr.cpp'
overlay.mkdir(exist_ok=True)
overlay.chmod(0o755)
original = source.read_text()
start = original.index('void RandomPlayerbotMgr::Init()')
end = original.index('\n}', start)
block = original[start:end]
marker = '    PlayerbotsDatabasePreparedStatement* stmt = PlayerbotsDatabase.GetPreparedStatement(PLAYERBOTS_DEL_RANDOM_BOTS_BY_EVENT);'
if block.count(marker) != 1 or 'stmt->SetData(0, std::string("add"));' not in block:
    raise ValueError('Unknown Playerbots startup sequence')
# Retain existing valid add events only for the dedicated leveling world.
# GetBots reads them from the database and the core fills missing slots.
changed = original[:start] + block[:block.index(marker)] + '    // BuddyLab keeps the previous cohort for GetBots().' + original[end:]
from hardcore_patch import sources, write_if_changed
module = source.parents[1]
units = list(sources(module, overlay, changed)) if hardcore else [(source, changed)]
if training:
    from training_build import specialize
    units = specialize(units, module, overlay)
graph = (work / 'build.ninja').read_text()
replacements = {
    'modules/libmodules.a': str(overlay / 'libmodules.a'),
    'src/server/apps/worldserver': str(overlay / 'worldserver'),
}
for src, contents in units:
    target = overlay / src.name
    write_if_changed(target, contents)
    obj = 'modules/CMakeFiles/modules.dir/mod-playerbots/src/' + str(src.relative_to(module)) + '.o'
    replacements.update({str(src): str(target), obj: str(overlay / (src.name + '.o'))})
if hardcore:
    from world_clock import configure
    graph = configure(graph, root, overlay, replacements)
for before, after in replacements.items():
    if before not in graph:
        raise ValueError('Unexpected build graph')
    graph = re.sub(r'(?<![\w./])' + re.escape(before) + r'(?=[:\s]|$)', after, graph)
destination = overlay / 'leveling.ninja'
destination.write_text(graph)
cmd = ['ninja', '-f', str(destination), '-j4' if hardcore else '-j2', 'worldserver']
env = dict(os.environ, CCACHE_DIR=str(root / 'ccache'))
dry = subprocess.check_output(cmd + ['-n'], cwd=work, env=env, text=True)
if len(dry.splitlines()) > len(units) + (67 if hardcore else 8):
    raise RuntimeError('Unexpected full rebuild, check cached playerbots objects')
print(dry[:700], flush=True)
subprocess.run(cmd, cwd=work, env=env, check=True)
binary = overlay / 'worldserver'
binary.chmod(0o755)
print('Private leveling build', hashlib.sha256(binary.read_bytes()).hexdigest())
