"""Bind a validated B5 plan and an optional prior recommendation to a new local trial."""
from hashlib import sha256
import re
import sys

import b5_plan


def prepare(tag, source):
    if not re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_-]{0,63}', tag):
        raise ValueError('Invalid B5 tag')
    folder = b5_plan.DATA / 'b5' / tag
    meta = sha256((folder / 'plan.json').read_bytes()).hexdigest()
    plan = b5_plan.validate(folder)
    nominee = 0
    if source != 'none':
        from b5_search import nomination
        nominee = nomination(source)
    return f"search:{tag}:{plan['sha256']}:{meta}:{nominee}:{source}"


if __name__ == '__main__':
    print(prepare(*sys.argv[1:]))
