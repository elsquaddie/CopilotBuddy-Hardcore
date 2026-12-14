"""Outcome-independent contrasts and physical evidence for A3."""
from collections import Counter

REQUIRED_HOTS = {'standard': 0, 'split': 0, 'rejuvenation': 1, 'regrowth': 1, 'both': 2, 'split_rejuvenation': 1}


def canonical(label):
    name = label.removeprefix('legacy_').removeprefix('archive_')
    return 'standard' if name == 'active_control' else name


def received(item):
    name = item['arm']
    if name.startswith(('archive_', 'legacy_')):
        return bool(item['critical'])
    if name.startswith('split') and not item['roots']:
        return False
    return len(item['confirmed']) == REQUIRED_HOTS[name]


def contrast(left, right, diff, grade):
    labels = [left['arm'], right['arm']]
    outcomes = [left['outcome'], right['outcome']]
    different_policy = canonical(left['arm']) != canonical(right['arm'])
    eligible = different_policy and grade != 'different' and all(value in ('won', 'died', 'escaped') for value in outcomes)
    return dict(ids=[left['serial'], right['serial']], arms=labels, outcomes=outcomes,
                differences=diff, grade=grade, eligible_assignment=eligible,
                exposed_assignment=eligible and received(left) and received(right))


def same_cohort(reference, candidates):
    # One baseline per restart and cohort. Never choose the closest match
    # based on its outcome; compare every arm to the actual control.
    index = {}
    for row in reference:
        if row['arm'] == 2:
            key = row['slot'], row['cohort']
            if key in index:
                raise ValueError('Ambiguous reference arm per cohort')
            index[key] = row
    for row in candidates:
        old = index.get((row['slot'], row['cohort']))
        if old:
            yield old, row


def pair_stats(pairs):
    return dict(grades=Counter(x['grade'] for x in pairs),
                eligible=sum(x['eligible_assignment'] for x in pairs),
                exposed=sum(x['exposed_assignment'] for x in pairs),
                differences=Counter(key for x in pairs for key in x['differences']))
