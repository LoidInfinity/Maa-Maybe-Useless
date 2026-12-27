"""Exercise frame-derived wave hints against the pinned, unmodified engine tables."""
import contextlib
import copy
import io
import itertools
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from Waves import TRAITS, forecast, attach_boss, known_opposition
from types import SimpleNamespace
from agent.alphaark_policy import AlphaArkBrain


def main():
    brain = AlphaArkBrain()
    base = brain.env.catalog.waves
    assert base.difficulty_mode == "mode_single_20"

    def apply(traits, boss):
        waves = copy.copy(base)
        waves.groups_by_round = dict(base.groups_by_round)
        with contextlib.redirect_stdout(io.StringIO()):
            forecast(waves, traits, boss)
        return waves

    for a, b in itertools.combinations(TRAITS, 2):
        w = apply(f"特训敌人·{a}、特训敌人·{b}", "未知")
        for r in range(1, 14):
            active = {id(g[1]) for g in base.groups_by_round[r]}
            assert all(id(g[1]) in active for g in w.groups_by_round[r])
            names = {id(act): row["type"] for row in base.rounds_raw[str(r)] for act in row["acts"]}
            expected = {"SPECIAL", TRAITS[a], TRAITS[b]}
            allowed = {names[id(g[1][0])] for g in w.groups_by_round[r]}
            assert allowed == expected, (a,b,r,allowed)
            assert {names[id(g[1][0])] for g in w.groups_by_round[r][:3]} == expected
        assert w.groups_by_round[14] is base.groups_by_round[14]
    assert known_opposition(14,"boss_6",{})
    assert not known_opposition(15,"boss_6",{})
    assert not known_opposition(14,None,{})
    assert not known_opposition(9,"boss_6",{"enemy_effects":["FLY","DOT"]})
    assert known_opposition(9,"boss_6",{"wave_enemies":[{"id":"fixture"}]})
    for boss in base.endgame_raw["14"]:
        w = apply("未识别、持续", boss["name"].replace("：", ":"))
        assert len(w.groups_by_round[14]) == 1
        runner=SimpleNamespace(request=lambda op,state=None:state)
        attach_boss(runner,w)
        attach_boss(runner,w)
        for op in ("card","rank","layout","diy"):
            for r in (1,8,14):
                state=dict(round=r)
                assert runner.request(op,state)["boss"]==boss["id"]
                assert "boss" not in state
            for r in (None,0,15):
                assert "boss" not in runner.request(op,dict(round=r))
        assert runner.request("status") is None
        assert runner.request("rank",dict(round=10,boss="explicit"))["boss"]=="explicit"
        g = w.groups_by_round[14][0]
        spawns, _ = w._build_wave(14, g[1], True, 1.0)
        assert any(s.enemy.key == boss["bossKey"] for s in spawns)
        assert w.groups_by_round[15] is base.groups_by_round[15]
    for uncertain in ("未知、飞行", "飞行、飞行", "", "致命、特异", "持续、飞行、致命"):
        assert apply(uncertain, "假想敌").groups_by_round == base.groups_by_round
    print("OK: 28 trait pairs, 13 rounds, 10 bosses, 5 ambiguous readings")


if __name__ == "__main__":
    main()
