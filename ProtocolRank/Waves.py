"""Match-scoped wave forecast for AlphaArk's visual-only layout search."""
from itertools import zip_longest

TRAITS = {"飞行":"FLY", "频次":"TIMES", "元素":"ELEMENT", "持续":"DOT",
          "隐匿":"INVISIBLE", "折射":"REFLECTION", "致命":"CRITIC", "复苏":"REBORN"}


def traits(text):
    names = [item.split("敌人")[-1].strip("·. ") for item in text.split("、")]
    if len(names) == len(set(names)) == 2 and all(n in TRAITS for n in names):
        return ("SPECIAL", *(TRAITS[n] for n in names))
    return ()


def forecast(waves, effects, boss):
    """Filter only existing active groups. Unknown OCR never invents a wave."""
    if getattr(waves, "_mmu_briefing", False):
        return
    waves._mmu_briefing = True
    waves._mmu_boss_id = None
    allowed = traits(effects)
    adjusted = 0
    if allowed:
        for r in range(1, 14):
            groups = waves.groups_by_round.get(r, [])
            # WaveCatalog keeps the original action dictionaries when filtering
            # invalid enemies. Retain all official per-mode exclusions.
            types = {id(action): row["type"] for row in waves.rounds_raw[str(r)]
                     for action in row.get("acts", ())}
            pools = {name: [] for name in allowed}
            for group in groups:
                key = types.get(id(group[1][0])) if group[1] else None
                if key in pools:
                    pools[key].append(group)
            if not all(pools.values()):
                continue
            # The solver cuts off after the first K highest weights. Interleave
            # comparable samples so a large pool cannot starve the other two.
            for pool in pools.values():
                pool.sort(key=lambda g: -g[0])
            waves.groups_by_round[r] = [
                (1.0, g[1], g[2]) for row in zip_longest(*pools.values()) for g in row if g
            ]
            adjusted += 1

    def key(text):
        return text.translate(str.maketrans("", "", "：:，,‘’“” \""))

    choices = [e for e in waves.endgame_raw.get("14", ()) if key(e["name"]) == key(boss)]
    match = []
    if len(choices) == 1:
        target = choices[0]["bossKey"]
        match = [g for g in waves.groups_by_round.get(14, ())
                 if any(a["enemy"] == target for a in g[1])]
        if len(match) == 1:
            waves.groups_by_round[14] = match
            waves._mmu_boss_id = choices[0]["id"]
    print(f"[MMU] 词条筛选 {adjusted}/13 回合，首领推演 "
          f"{boss if len(match)==1 else '保留全部候选'}", flush=True)


def attach_boss(runner,waves):
    # The policy also reads the announced round-14 boss before that round.
    # Never substitute it for the separate, unknown hidden core.
    boss=waves._mmu_boss_id
    if not boss or getattr(runner,"_mmu_boss",None):
        return
    request=runner.request
    def announced(op,state=None):
        if (op in ("card","rank","layout","diy") and state and not state.get("boss")
                and isinstance(state.get("round"),int) and 1<=state["round"]<=14):
            state=dict(state,boss=boss)
        return request(op,state)
    runner.request=announced
    runner._mmu_boss=boss


def known_opposition(round_num,boss,live):
    return bool((round_num==14 and boss) or live.get("wave_enemies") or live.get("wave_enemy_key"))


def configure_layout():
    from agent.alphaark_policy import AlphaArkBrain
    rerank=AlphaArkBrain._rerank_layout_candidates
    def measured(self,seat,reply,mp,*,started):
        # A pair of enemy traits is not an observed spawn list. On unknown
        # waves keep AlphaArk's trained placement scorer. A separate simulator
        # was overriding it even when all sampled layouts predicted a loss.
        r=seat.state["round"]
        boss=getattr(self.env.catalog.waves,"_mmu_boss_id",None)
        if not known_opposition(r,boss,getattr(self,"_layout_live_context",None) or {}):
            print(f"[MMU] R{r} 未确认具体波次，采用 AlphaArk 原始站位",flush=True)
            return None
        return rerank(self,seat,reply,mp,started=started)
    AlphaArkBrain._rerank_layout_candidates=measured
