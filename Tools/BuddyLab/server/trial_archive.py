"""Shared identity and closure checks without optional model dependencies."""
import json
import re


IDS = re.compile(r'[0-9]{8}T[0-9]{6}Z\.[a-zA-Z0-9]{8}')


def require_closed(folder):
    run = json.loads((folder / 'mass_run.json').read_bytes())['run']
    if run != folder.name or (folder / 'mass_open.jsonl').stat().st_size:
        raise ValueError('Mismatched or unfinished training archive')
    summary = (folder / 'summary.md').read_text(encoding='utf-8')
    if not any(line.startswith('Процесс мира завершён.') for line in summary.splitlines()):
        raise ValueError('Wait for the final training export')
