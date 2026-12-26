"""Regenerate the static CN skill and module index from a matching Excel snapshot."""
import argparse
import json
from pathlib import Path


def roster(characters, patches, equipment):
    rows = []
    for key, c in (characters | patches["patchChars"]).items():
        if not key.startswith("char_") or c["profession"] in ("TRAP", "TOKEN"):
            continue
        slots = [s["skillId"] for s in c["skills"]]
        # The order of acquisition can differ from the order in the management UI.
        # E.g. Hoshiguma has 002=Y and 003=X, but X is displayed first.
        modules = [(uid, equipment["equipDict"][uid]) for uid in equipment["charEquip"].get(key, [])]
        branches = sorted(((uid, m) for uid, m in modules if m["type"] == "ADVANCED"),
                          key=lambda pair: pair[1]["charEquipOrder"])
        if (len(slots) > 3 or len(branches) > 3 or
                len({m["charEquipOrder"] for uid, m in branches}) != len(branches) or
                any(m["unlockEvolvePhase"] != "PHASE_2" for uid, m in branches) or
                len({m["unlockLevel"] for uid, m in branches}) > 1):
            raise ValueError("Check layout or unlock requirements of " + key)
        eq = ", ".join('{' + json.dumps(uid) + ', ' + json.dumps(m["typeName2"]) +
                       ', ' + str(int(m["unlockLevel"])) + '}' for uid, m in branches)
        rows.append("        {" + json.dumps(key) + ", {{" + ", ".join(map(json.dumps, slots)) +
                    "}, {" + eq + "}}},\n")
    return """#pragma once
// Generated from the CN character, form and equipment tables. See DeepRecognition/README.md.
namespace asst::deep {
inline const std::unordered_map<std::string, Spec>& roster()
{
    static const std::unordered_map<std::string, Spec> entries {
""" + "".join(rows) + """    };
    return entries;
}
}
"""


def labels(characters, patches, equipment, skills):
    names = {}
    for key, c in (characters | patches["patchChars"]).items():
        if not key.startswith("char_") or c["profession"] in ("TRAP", "TOKEN"):
            continue
        for slot in c["skills"]:
            sid = slot["skillId"]
            names[sid] = skills[sid]["levels"][0]["name"]
        for uid in equipment["charEquip"].get(key, []):
            m = equipment["equipDict"][uid]
            if m["type"] == "ADVANCED":
                kind = m["typeName2"]
                suffix = {"A": "α", "B": "β", "D": "Δ"}.get(kind, kind)
                names[uid] = m["typeName1"] + "-" + suffix + "  " + m["uniEquipName"]
    return json.dumps(names, sort_keys=True, ensure_ascii=False, indent=2) + "\n"


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("excel", type=Path, help="Directory with character_table.json and char_patch_table.json")
    parser.add_argument("--equipment", type=Path, help="Override uniequip_table.json")
    parser.add_argument("--output", type=Path,
                        default=Path(__file__).resolve().parents[1] / "DeepRecognition/Native/Roster.hpp")
    parser.add_argument("--labels", type=Path,
                        default=Path(__file__).resolve().parents[1] / "DeepRecognition/Labels.json")
    args = parser.parse_args()
    tables = tuple(json.loads(path.read_bytes()) for path in (
        args.excel / "character_table.json", args.excel / "char_patch_table.json",
        args.equipment or args.excel / "uniequip_table.json"))
    result = roster(*tables)
    index = labels(*tables, json.loads((args.excel / "skill_table.json").read_bytes()))
    args.labels.write_text(index, encoding="utf-8", newline="\n")
    args.output.write_text(result, encoding="utf-8", newline="\n")
