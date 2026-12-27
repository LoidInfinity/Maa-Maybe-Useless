"""Use private task names. Loading rank mode leaves normal and badge modes intact."""


def level_assets(root, base):
    result = {"Active/resource/tasks/Rank.json": (root/"ProtocolRank/Tasks/Rank.json").read_bytes()}
    for template in ("Independent", "Start"):
        src = "Independent/resource/template/Reg"+template+".png"
        result["Active/resource/template/MMURank"+template+".png"] = base[src]
    result["Pilot/Markers.npz"] = (root/"ProtocolRank/Markers.npz").read_bytes()
    for script in (root/"ProtocolRank").glob("*.py"):
        result["Pilot/"+script.name] = script.read_bytes()
    return result
