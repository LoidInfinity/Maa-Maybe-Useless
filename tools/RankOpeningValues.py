"""Generate the paired solo opening estimates using the installed offline CPU adapter.

Use the prepared player's interpreter. This does not attach to any emulator.
The formal AlphaArk engine compares the value head at tier-5 DIY in round
zero (env.rs::core_group_values). The public CPU adapter starts at round 1.
Use the earliest accepted empty state for both sides. These paired differences
are a preference signal, never probabilities or an exact reproduction of the
formal test. See the model's CC BY-NC 4.0 attribution in Pilot.
"""
import itertools
import json
import math
import sys
from pathlib import Path

from agent.alphaark_policy import AlphaArkBrain
from agent.alphaark_runtime import VERSION

PACTS = ["炎", "叙拉古", "伊比利亚", "卡西米尔", "阿戈尔",
         "莱塔尼亚", "维多利亚", "萨尔贡", "谢拉格", "乌萨斯"]
MAPS = [""] + [f"m{i:02}" for i in (1, 2, 3, 4, 5, 6, 9, 10, 11, 12)]


def build():
    if VERSION["econ"] != "0.3.2":
        raise ValueError("Review the probe parameters before upgrading the model")
    brain = AlphaArkBrain()
    masks = [1 + sum(1 << bit for bit in group) for group in itertools.combinations(range(1, 10), 4)]
    table = {"Pacts": PACTS, "Masks": masks, "Values": {}}

    def estimate(keep, stage, boss):
        bans = [p for i, p in enumerate(PACTS) if not (keep >> i) & 1]
        q = dict(round=1, map=stage, boss=boss, band="band_bonus", hp=18, level=1, money=0,
                 cap=8, upgrade=5, free=0, bans=bans)
        v = brain.runner.request("diy", q)["value"]
        if not math.isfinite(v):
            raise ValueError(q)
        return v

    bosses = {"": "", **{b["name"]: b["id"] for b in brain.env.catalog.waves.endgame_raw["14"]}}
    if len(bosses) != 11:
        raise ValueError("Review the boss table")
    for stage in MAPS:
        for name, boss in bosses.items():
            row = [round(10000 * (estimate(mask, stage, boss) - estimate(1023 ^ mask, stage, boss)))
                   for mask in masks]
            if len(row) != 126 or not max(row) > 0 > min(row):
                raise ValueError((stage, name))
            table["Values"][stage + "/" + name] = row
        print(stage or "unknown", "ok", flush=True)
    return table


if __name__ == "__main__":
    target = Path(sys.argv[1])
    target.write_text(json.dumps(build(), ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
