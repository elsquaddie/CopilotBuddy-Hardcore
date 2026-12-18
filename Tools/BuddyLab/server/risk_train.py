"""Offline selection on archived field trials only. Never issue game commands."""
import json
from pathlib import Path

import numpy as np
from sklearn.ensemble import GradientBoostingClassifier
from sklearn.neural_network import MLPClassifier
from sklearn.pipeline import make_pipeline
from sklearn.preprocessing import StandardScaler

from field_policy import eligible, prim, unseen
from mass_compare import load

HERE = Path(__file__).resolve().parent
DATA = HERE.parent / "datasets" / "training"
ARMS = ("usual", "active_control", "stand")
OUTCOMES = ("died", "escaped", "won")
FIRST = "20261213T175556Z.gqqy2LmP"
LAST = "20261213T184932Z.bW9V1GEe"


def features(row, tactic=None):
    state = row["features"]
    hero, mobs = state["hero"], state["initial_opponents"]
    level = state["level"]
    return [ARMS.index(tactic or row["assignment"]["tactic"]) + 1, level, len(mobs),
            max(m["level"] for m in mobs) - level, mobs[0]["distance_yards"],
            sum(m["hp"] for m in mobs) / max(1, hero["hp"]), hero["max_hp"],
            hero["hp"] / max(1, hero["max_hp"]), hero["mana"] / max(1, hero["max_mana"]),
            int(hero["form"] == 3), int(hero["form"] == 1), int(hero["form"] == 5)]


def archive():
    paths = sorted(p for p in DATA.glob("*/mass_encounters.jsonl") if FIRST <= p.parent.name <= LAST)
    assert len(paths) == 7 and paths[-1].parent.name == LAST
    rows = [row for p in paths for row in eligible(list(load(p)))]
    if len(rows) != 3697 or len({(x["run"], x["encounter_id"]) for x in rows}) != len(rows):
        raise ValueError("Training archive has changed. Recheck lineage before fitting.")
    return rows


def split(rows):
    # Forward split. Neither the held-out GUIDs nor any opponent templates
    # observed in these scenarios are allowed in that fold's training data.
    prior = [i for i, r in enumerate(rows) if r["run"] != LAST]
    for fold in range(5):
        test = [i for i, r in enumerate(rows) if r["run"] == LAST and prim(r) % 5 == fold]
        players = {rows[i]["player_guid"] for i in test}
        held = {m["template"] for i in test for m in
                rows[i]["features"]["initial_opponents"] + rows[i]["evidence"]["reinforcements"]}
        yield [i for i in prior if unseen(rows[i], held, players)], test


def candidate(name):
    if name == "boost":
        return GradientBoostingClassifier(n_estimators=48, learning_rate=.075, max_depth=3,
                                          min_samples_leaf=14, random_state=73)
    if name == "mlp":
        return make_pipeline(StandardScaler(), MLPClassifier(
            hidden_layer_sizes=(24, 12), alpha=.1, max_iter=500, random_state=73,
            early_stopping=True, n_iter_no_change=25))
    raise ValueError(name)


def benchmark(arms, y, p):
    death = (y == 0).astype(float)
    low = (arms == 3) & (p[:, 0] < .05)
    losses = -np.log(np.clip(p[np.arange(len(y)), y], 1e-12, 1))
    brier = (p[:, 0] - death) ** 2
    return dict(n=len(y), brier=float(brier.mean()), stand_brier=float(brier[arms == 3].mean()),
                logloss=float(losses.mean()), low_n=int(low.sum()), low_deaths=int(death[low].sum()))


def baseline(x, y, arms):
    counts = np.ones((3, 3))
    np.add.at(counts, (x[:, 0].astype(int) - 1, y), 1)
    return (counts / counts.sum(axis=1, keepdims=True))[arms.astype(int) - 1]


def compare(rows, x, y):
    pred = {name: np.full((len(rows), 3), np.nan) for name in ("prior", "mlp", "boost")}
    for train, test in split(rows):
        pred["prior"][test] = baseline(x[train], y[train], x[test, 0])
        for name in ("mlp", "boost"):
            model = candidate(name).fit(x[train], y[train])
            pred[name][test] = model.predict_proba(x[test])
    valid = [i for i, row in enumerate(rows) if row["run"] == LAST]
    assert len(valid) == 1824 and all(np.isfinite(p[valid]).all() for p in pred.values())
    return {k: benchmark(x[valid, 0], y[valid], p[valid]) for k, p in pred.items()}


def main():
    rows = archive()
    x = np.array([features(r) for r in rows], dtype=float)
    y = np.array([OUTCOMES.index(r["outcome"]["status"]) for r in rows])
    metrics = compare(rows, x, y)
    print(json.dumps(metrics), flush=True)
    best = min(("mlp", "boost"), key=lambda k: metrics[k]["stand_brier"] + metrics[k]["brier"])
    if metrics[best]["brier"] >= metrics["prior"]["brier"]:
        raise ValueError("No gain over prior")
    from risk_export import export
    fitted = candidate(best).fit(x, y)
    # The legacy 12-feature baseline must never replace the new in-game schema.
    folder = DATA / "risk-legacy"
    folder.mkdir(exist_ok=True)
    export(folder / "RiskWeights.h", fitted, best, x, metrics)


if __name__ == "__main__":
    main()
