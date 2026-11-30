"""Recheck the two-target Glitch pilot using the packages and evidence from real Unity runs."""
import argparse
import hashlib
import json
import tarfile
from pathlib import Path
from xml.etree import ElementTree


def load(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def require(condition, problem):
    if not condition:
        raise ValueError(problem)


def verify_package(folder):
    manifest = load(folder / "ExportManifest.json")
    archive = folder / "Outfit.unitypackage"
    with archive.open("rb") as stream:
        digest = hashlib.sha256()
        for data in iter(lambda: stream.read(1048576), b""):
            digest.update(data)
    require(digest.hexdigest() == manifest["packageHash"], f"Archive hash changed: {folder}")
    with tarfile.open(archive, "r|gz") as package:
        members = []
        for entry in package:
            if entry.isfile() and entry.name.endswith("/pathname"):
                members.append(package.extractfile(entry).read().decode("utf-8-sig").rstrip("\x00\r\n"))
    require(sorted(members) == sorted(manifest["included"]), f"Unexpected archive contents: {folder}")
    require(manifest["prefab"] in members and (folder / "INSTALL.txt").is_file(), "Incomplete garment release")
    require(manifest["localOnly"], "Third-party trial assets lost the local-only label")
    require(not any("Amatousagi/" in name or name.endswith(".omochi") for name in members), "Body or converter data packed")
    return len(members)


def check_trial(run):
    v1, v2 = (load(run / name) for name in ("buyerfixed-v1.json", "buyerfixed-v2.json"))
    frozen = (run / "BuyerEvidence/v1-ids.txt").read_text(encoding="utf-8")
    require(v1["ids"] == v2["ids"] == frozen, "A buyer prefab, child file ID or scene reference changed")
    require(v2["upgrade"] and v2["instances"] == 1 and v2["missing"] == 0, "Buyer upgrade failed")
    require(v1["goggle"] != v2["goggle"] and v1["cuff"] == v2["cuff"], "Public update or target correction lost")
    b = load(run / "buyer-salt-verified.json")
    require(b["ndmf"] and b["missing"] == b["missingWeightedBones"] == 0 and not b["converterInstalled"], "Salt consumer cannot assemble")
    playback = load(run / "buyer-switch-playback.json")
    require({row["label"] for row in playback} == {"Glitch Chiffon", "Glitch Salt"}, "Missing target menu")
    require(all(row["observed"] == [True, False, True] for row in playback), "Garment did not follow menu parameter")
    pieces = load(run / "mesh-compare.json")
    require(len(pieces) == b["meshes"] == 10 and all(row["equal"] for row in pieces), "Converted mesh, weights or shapes changed")
    waiter = load(run / "salt-standalone.json")
    require(waiter["sameJob"] and waiter["refusedStale"] and waiter["originalAUnchanged"], "Cross-target handoff lost identity or isolation")
    conflict = load(run / "conflict-fixed.json")
    require(conflict["previousPreserved"] and conflict["oldVersionProtected"] and conflict["old"] != conflict["incoming"] != conflict["author"], "Conflict or release protection failed")
    project = Path(load(run / "s1.json")["project"]).parent.name
    first = load(run / "s1.json")["target"]
    second = Path(b["path"]).parent.name
    releases = run / "Author/Artifacts/AuthorWorkbench" / project
    counts = [verify_package(releases / version / target) for version, target in (("1.0.1", first), ("1.1.1", first), ("1.1.1", second))]
    tests = ElementTree.parse(run / "Author/Artifacts/AuthorWorkbench/Evidence/editmode.xml").getroot()
    require(tests.get("result") == "Passed" and int(tests.get("total")) >= 19 and tests.get("passed") == tests.get("total"), "Unity EditMode suite did not pass")
    print(f"Editor and buyer evidence verified: {tests.get('passed')} EditMode tests, 2 menu playbacks, package members {counts}.")
    print("T10 NotRun: in-game testing was skipped at the user's request for this trial.")
    print("S4 pending: a second human author session.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run", type=Path, help="Directory containing the real author and buyer trial evidence")
    check_trial(parser.parse_args().run.resolve())
