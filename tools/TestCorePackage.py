"""Read verified MMU runtime files and plugin resources for offline fixture tests."""
from io import BytesIO
import json
from zipfile import ZipFile

from MMUCatalog import digest, ver


def verified_zip(path, entry):
    data = path.read_bytes()
    if len(data) != entry["Bytes"] or digest(data) != entry["Sha256"]:
        raise ValueError(f"Package checksum mismatch: {path}")
    return ZipFile(BytesIO(data))


def core_package(store, key, *, version=None, exe=None, assets=None):
    """Select the newest compatible plugin and runtime for the requested MAA build."""
    catalog = store / "catalog-v1.json"
    if not catalog.is_file():
        catalog = store / "catalog.json"
    index = json.loads(catalog.read_bytes())
    if index["Schema"] != 1:
        raise ValueError(f"Expected an MMU schema 1 catalog: {catalog}")

    entry = next(p for p in index["Plugins"] if p["Id"] == key)
    releases = sorted(entry["Releases"], key=lambda r: ver(r["Manifest"]["Version"]), reverse=True)
    for release in releases:
        manifest = release["Manifest"]
        need = manifest["Runtime"]
        if manifest["Id"] != key or manifest["Extension"]["Api"] != 1:
            raise ValueError(f"Invalid plugin manifest: {key}")
        matches = []
        for build in index["Runtimes"]:
            host = build["Host"]
            if (host["Version"] != version if version else host["Exe"] != exe):
                continue
            if ((host["Version"] in manifest["Builds"] or host["Version"] in release.get("Modules",{}))
                    and build["Api"] == manifest["Extension"]["Api"]
                    and ver(build["Version"]) >= ver(need["Minimum"])
                    and set(need["Features"].split(",")) <= set(build["Features"].split(","))):
                matches.append(build)
        if matches:
            break
    else:
        raise ValueError(f"No compatible runtime for {key} on {version or exe}")

    build = max(matches, key=lambda b: ver(b["Version"]))
    host = build["Host"]
    adapter = release.get("Modules",{}).get(host["Version"])
    if adapter:
        path = store/"modules-v1"/key/manifest["Version"]/host["Version"]/"Plugin.dll"
        if path.stat().st_size!=adapter["Bytes"] or digest(path.read_bytes())!=adapter["Sha256"]:
            raise ValueError("Module mismatch: "+str(path))
    runtime = store / "runtimes" / build["Version"] / (host["Version"] + ".zip")
    with verified_zip(runtime, build) as z:
        core = z.read("MaaCore.dll")
        if digest(core) != host["Core"] or digest(z.read("MAA.dll")) != host["Gui"]:
            raise ValueError(f"Runtime file mismatch: {runtime}")

    plugin = store / "packages-v1" / key / (manifest["Version"] + ".zip")
    with verified_zip(plugin, release) as z:
        if json.loads(z.read("manifest.json")) != manifest:
            raise ValueError(f"Unexpected manifest: {plugin}")
        for name, expected in manifest["Resources"].items():
            data = z.read("assets/" + name)
            if digest(data) != expected:
                raise ValueError(f"Plugin file mismatch: {name}")
            if assets is not None and name.startswith(("Independent/", "Original/", "Recovery/")):
                if "\\" in name or ":" in name or set(name.split("/")) & {"", ".", ".."}:
                    raise ValueError(f"Invalid resource path: {name}")
                target = assets / name
                target.parent.mkdir(parents=True, exist_ok=True)
                with target.open("xb") as f:
                    f.write(data)
    return host, core, key
