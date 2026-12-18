"""Offline E1 metrics for one binary outcome at a fixed observation time."""
from collections import Counter, defaultdict
from math import fsum, sqrt


# Match A4's low-risk cutoffs. Only the last interval includes its right edge.
EDGES = (0, .01, .05, .2, .5, 1)


def _text(value):
    if not isinstance(value, str) or not value.strip():
        raise ValueError('Expected a nonempty identifier or refusal reason')


def _probability(value):
    if type(value) not in (int, float) or not 0 <= value <= 1:
        raise ValueError('Expected a finite probability')


def _validate(r):
    _text(r['key'])
    _text(r['group'])
    if r['p'] is not None or r['baseline'] is not None or r['reason'] != 'no_labels':
        _probability(r['baseline'])
    if r['reason'] is not None:
        _text(r['reason'])
    if r['p'] is not None:
        _probability(r['p'])
    if type(r['novel']) is not bool or r['y'] not in (0, 1, None):
        raise ValueError('Invalid novelty flag or binary outcome')


def _counts(rows):
    return dict(n=len(rows), events=sum(r['y'] for r in rows),
                groups=len({r['group'] for r in rows}))


def _calibration(rows):
    bins = []
    for lower, upper in zip(EDGES, EDGES[1:]):
        bucket = [r for r in rows if lower <= r['p'] < upper or upper == r['p'] == 1]
        counts = _counts(bucket)
        n = counts['n']
        bins.append(dict(lower=lower, upper=upper, **counts,
                         predicted=fsum(r['p'] for r in bucket) / n if n else None,
                         observed=counts['events'] / n if n else None))
    error = fsum(b['n'] * abs(b['observed'] - b['predicted']) for b in bins if b['n'])
    low = {str(t): _counts([r for r in rows if r['p'] < t]) for t in EDGES[1:3]}
    return dict(bins=bins, low=low, ece=error / len(rows) if rows else None)


def _uncertainty(rows):
    """Delete one independent group at a time, keeping paired errors together."""
    losses = defaultdict(list)
    for r in rows:
        losses[r['group']].append((r['p'] - r['y'])**2 - (r['baseline'] - r['y'])**2)
    groups = len(losses)
    if groups < 2:
        return dict(delta_jackknife_se=None, omit_group_range=None)
    total = fsum(fsum(values) for values in losses.values())
    omitted = [(total - fsum(values)) / (len(rows) - len(values)) for values in losses.values()]
    center = fsum(omitted) / groups
    se = sqrt((groups - 1) / groups * fsum((d - center)**2 for d in omitted))
    return dict(delta_jackknife_se=se, omit_group_range=[min(omitted), max(omitted)])


def _score(rows):
    def brier(column):
        return fsum((r[column] - r['y'])**2 for r in rows) / len(rows) if rows else None

    model, base = brier('p'), brier('baseline')
    return dict(**_counts(rows), brier=model, baseline_brier=base,
                delta=model - base if rows else None, **_uncertainty(rows), **_calibration(rows))


def _subset(rows):
    reasons = Counter(r['reason'] or 'missing_prediction' for r in rows
                      if r['reason'] is not None or r['p'] is None)
    labeled = [r for r in rows if r['y'] is not None]
    scored = [r for r in labeled if r['p'] is not None]
    return dict(n=len(rows), labeled=len(labeled), censored=len(rows) - len(labeled),
                missing=sum(r['p'] is None for r in rows), refused=reasons.total(),
                refusal_rate=reasons.total() / len(rows) if rows else None, reasons=dict(reasons),
                scored=_score(scored), accepted=_score([r for r in scored if r['reason'] is None]))


def summarize(rows):
    """Measure refusals on all opportunities and quality on comparable labels.

    Each key identifies a unique observation for this target and horizon.
    A shadow score survives a refusal, but only in the scored population.
    A negative delta favors the model over training prevalence.
    """
    rows = list(rows)
    for row in rows:
        _validate(row)
    if len({r['key'] for r in rows}) != len(rows):
        raise ValueError('Repeated evaluation key')
    return dict(all=_subset(rows), novel=_subset([r for r in rows if r['novel']]),
                familiar=_subset([r for r in rows if not r['novel']]))
