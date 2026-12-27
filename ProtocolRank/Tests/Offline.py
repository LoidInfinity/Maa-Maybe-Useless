"""Exercise the installed CPU policy from a separate directory, without a device."""
import math
import os
from pathlib import Path
import sys

root = Path(sys.executable).resolve().parents[2]
assert Path.cwd() != root
assert not list((root/"stronghold_maa/agent").glob("packet_*.py"))
assert not (root/"stronghold_maa/packet_sidecar").exists()
assert not (root/"stronghold_maa/agent/stronghold_proto.py").exists()
assert Path(os.environ["STRONGHOLD_TEST_RUNTIME"]).resolve() == Path.cwd()
import run_live
import Recovery
import Grid
import Layers
import Shop
import Waves
from agent.alphaark_policy import AlphaArkBrain

for module in (Grid, Layers, Shop, Waves, Recovery, run_live):
    assert Path(module.__file__).resolve().is_relative_to(root)
Grid.configure()
Layers.configure()
Shop.configure()
Waves.configure_layout()
brain = AlphaArkBrain()
try:
    state = dict(round=1, map="m03", boss="", band="band_bonus", hp=18, level=1, money=0,
                 cap=8, upgrade=5, free=0, bans=["炎","伊比利亚","维多利亚","萨尔贡","乌萨斯"])
    waves = brain.env.catalog.waves
    Waves.forecast(waves, "致命、飞行", "假想敌：鳍")
    Waves.attach_boss(brain.runner, waves)
    assert waves._mmu_boss_id
    value = brain.runner.request("diy", state)["value"]
    assert math.isfinite(value)
    print("OK offline CPU, map m03, boss", waves._mmu_boss_id, "finite opening value")
finally:
    brain.runner.close()
