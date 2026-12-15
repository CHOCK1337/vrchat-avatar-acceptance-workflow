"""Audit native Workbench receipts for one outfit. Visual acceptance requires reviewing the original frames."""
import argparse
import hashlib
import json
import math
from pathlib import Path


def read(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def number(value):
    return type(value) in (int, float) and math.isfinite(value)


def angular_distance(a, b):
    norm = math.sqrt(sum(x*x for x in a) * sum(x*x for x in b))
    if not norm:
        raise ValueError("Invalid bone rotation")
    return 2 * math.degrees(math.acos(min(1, abs(sum(x*y for x, y in zip(a, b)) / norm))))


def audit(plan, directory):
    gaps, defects = [], []
    identity = tuple(plan[k] for k in ("project", "asset_path", "dependency_hash"))
    outfit = plan["outfit"]
    if not outfit or not all(identity):
        raise ValueError("Missing candidate or outfit identity")

    sampled_parameters = set()

    def receipt(name):
        entry = read(directory / name)
        if entry.get("ok") is not True or tuple(entry.get(k) for k in ("project", "asset_path", "dependency_hash")) != identity:
            raise ValueError("Wrong candidate or unsuccessful receipt: " + name)
        if (entry.get("controls") or {}).get("outfit") != outfit:
            raise ValueError("Different selected outfit in " + name)
        wardrobe = entry["controls"].get("wardrobe_values") or {}
        parameters = (entry.get("sample") or {}).get("parameters") or {}
        sampled_parameters.update(k for k, v in parameters.items() if number(v) and k not in wardrobe)
        return entry

    def measure_pairs(native, pairs, label):
        skins = {row["path"]: row for row in native["renderers"]}
        values = []
        for pair in pairs:
            body, cloth = (skins.get(pair[which], {}) for which in ("body", "cloth"))
            a, b = (row.get("shapes", {}).get(pair[key]) for row, key in ((body, "body_key"), (cloth, "cloth_key")))
            subject = label + " / " + pair["cloth"] + " / " + pair["cloth_key"]
            if not body.get("found") or not cloth.get("active"):
                gaps.append(subject + ": renderer missing or garment hidden")
            elif not number(a) or not number(b):
                defects.append(subject + ": expected shape missing")
            else:
                start, end = pair.get("cloth_at_body_0_100", [0, 100])
                if abs(b - (start + (end - start) * a / 100)) > 1:
                    defects.append(subject + ": body " + str(round(a, 2)) + ", cloth " + str(round(b, 2)))
            values.append(a if number(a) and cloth.get("active") else None)
        return values

    controls = plan.get("controls", [])
    if not controls:
        gaps.append("No reviewed body controls")
    for control in controls:
        parameter = control["parameter"]
        pairs = control.get("pairs", [])
        def pair_id(pair):
            return tuple(pair[k] for k in ("body", "body_key", "cloth", "cloth_key"))
        expected = control.get("expected_pairs")
        if expected is None:
            gaps.append(parameter + ": missing independent source inventory")
        else:
            tested = {pair_id(pair) for pair in pairs}
            for pair in expected:
                if pair_id(pair) not in tested:
                    gaps.append(parameter + " / " + pair["cloth"] + " / " + pair["cloth_key"] + ": expected pair omitted from plan")
        samples = control.get("samples", [])
        if not pairs or not {0, .5, 1}.issubset({s["value"] for s in samples}):
            gaps.append(parameter + ": missing reviewed shape pairs or 0 / 0.5 / 1")
        spans = [[] for pair in pairs]
        for sample in samples:
            hit = receipt(sample["file"])
            if hit["controls"].get("settled") is not True:
                gaps.append(parameter + ": animation still settling")
                continue
            native = hit["sample"]
            actual = native["parameters"].get(parameter)
            if not number(actual) or abs(actual - sample["value"]) > .01:
                gaps.append(parameter + ": native menu value did not reach request")
                continue
            for span, value in zip(spans, measure_pairs(native, pairs, parameter)):
                if value is not None:
                    span.append(value)
        for pair, values in zip(pairs, spans):
            if values and max(values) - min(values) <= 1:
                gaps.append(parameter + " / " + pair["body_key"] + ": source shape never changed")

    motion = plan.get("motion", {})
    if motion.get("scope") == "no_garment_chain":
        if not motion.get("inventory"):
            gaps.append("No evidence for garment without an authored chain")
        else:
            inventory = read(directory / motion["inventory"])
            if inventory.get("asset_path") != identity[1] or inventory.get("dependency_hash") != identity[2] or inventory.get("outfit") != outfit or inventory.get("garment_chains") != []:
                gaps.append("No-chain inventory does not identify this garment and candidate")
    else:
        probes = motion.get("probes", [])
        files = motion.get("samples", [])
        states = [receipt(file) for file in files]
        clocks = [state["controls"].get("physics_sample_time") for state in states]
        if len(states) < 2 or not all(number(t) for t in clocks) or not all(b > a for a, b in zip(clocks, clocks[1:])):
            gaps.append("Native SDK simulation time did not advance")
        if not states or not all(s["controls"].get("physics_running") and s["controls"].get("physics_simulated")
                and s["controls"].get("physics_engine") == "vrchat_sdk_native_physbone" and (s["controls"].get("physbone_chains") or 0) > 0
                and not s["controls"].get("physics_error") for s in states):
            gaps.append("Missing native PhysBone evaluation")
        pose_names = {s["controls"].get("pose") for s in states}
        if len(pose_names) != 1 or not all(s["controls"].get("settled") for s in states):
            gaps.append("Motion probes require one settled pose")
        if not any(s["controls"].get("physics_stimulus") == "temporary_root_sway" for s in states):
            gaps.append("No garment sample was captured during native sway")
        if not probes:
            gaps.append("No garment-weighted probe")
        planned_probes = {(p["renderer"], p["bone"]) for p in probes}
        captured_probes = {(r["renderer"], r["bone"]) for state in states
                           for r in state["sample"].get("probe_bindings", [])}
        for renderer, bone in sorted(captured_probes - planned_probes):
            gaps.append(f"{renderer} / {bone}: sampled probe omitted from review")
        seen_probes = set()
        for probe in probes:
            key = (probe["renderer"], probe["bone"])
            if key in seen_probes:
                gaps.append(probe["bone"] + ": shared probe cannot establish independent chain responses")
                continue
            seen_probes.add(key)
            rows = []
            for state in states:
                hits = [h for h in state["sample"].get("probe_bindings", []) if (h["renderer"], h["bone"]) == (probe["renderer"], probe["bone"])]
                if not hits or any(hit != hits[0] for hit in hits[1:]):
                    break
                if not hits[0].get("active") or not hits[0].get("weighted") or not hits[0].get("chains"):
                    break
                if probe.get("chain") and probe["chain"] not in hits[0]["chains"]:
                    break
                rows.append(hits[0])
            if len(rows) < 2 or len(rows) != len(states):
                gaps.append(probe["bone"] + ": missing active weighted garment/chain association")
            elif not any(angular_distance(rows[0]["local_rotation"], row["local_rotation"]) > .15 or
                         math.dist(rows[0]["local_position"], row["local_position"]) > .00025 for row in rows[1:]):
                gaps.append(probe["bone"] + ": no measured relative response")

    corners = [receipt(name) for name in plan.get("cross", [])]
    by_parameter = {control["parameter"]: control for control in controls}
    # A fit_sample names the requested native parameters. Keep unrelated context only when the authoring plan explains it.
    context = {row["parameter"] for row in plan.get("context_parameters", []) if (row.get("reason") or "").strip()}
    parameters = sorted(set(by_parameter) | set(plan.get("fit_parameters", [])) | (sampled_parameters - context))
    for parameter in set(parameters) - set(by_parameter):
        gaps.append(parameter + ": sampled or inventoried fit parameter omitted from review")
    coverage = []
    for i, first in enumerate(parameters):
        for second in parameters[i+1:]:
            seen = set()
            for row in corners:
                values = row["sample"]["parameters"]
                a, b = values.get(first), values.get(second)
                if not number(a) or not number(b) or not row["controls"].get("settled"):
                    continue
                for x, y in ((0, 1), (1, 0)):
                    if abs(a-x) <= .01 and abs(b-y) <= .01:
                        seen.add((x, y))
                        pairs = by_parameter.get(first, {}).get("pairs", []) + by_parameter.get(second, {}).get("pairs", [])
                        measure_pairs(row["sample"], pairs, "cross " + str((x, y)))
            coverage.append({"parameters": [first, second], "verified": sorted(seen)})
            if len(seen) != 2:
                gaps.append(first + " / " + second + ": opposite corners untested")

    original_gaps, visual_gaps = [], []
    elbow_views = {}
    def verified(row):
        path = Path(row.get("image") or "")
        return path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == row.get("image_sha256")
    views = plan.get("views", [])
    for view in views:
        hit = receipt(view["receipt"])
        if not verified(hit):
            original_gaps.append("Missing or changed original image: " + str(hit.get("image")))
            continue
        pose = hit.get("stress_pose")
        if pose not in ("elbow_left", "elbow_right"):
            continue
        side = pose.split("_")[1]
        angles = elbow_views.setdefault(side, set())
        diagnostic = hit.get("diagnostic") or {}
        if not diagnostic.get("renderer_hidden") or not verified(diagnostic):
            visual_gaps.append(side + ": missing verified body-hidden elbow image")
            continue
        yaw = (hit.get("view") or {}).get("yaw")
        if number(yaw) and (hit.get("view") or {}).get("focus") == "上身":
            angles.add(yaw)
    declared = plan.get("long_sleeves")
    if declared is None:
        visual_gaps.append("Author's long-sleeve coverage not recorded")
    elif not isinstance(declared, list) or any(side not in ("left", "right") for side in declared):
        raise ValueError("long_sleeves must list left and/or right")
    for side in set(declared or []) | set(elbow_views):
        angles = elbow_views.get(side, set())
        if not any(-90 < angle <= -15 for angle in angles) or not any(15 <= angle < 90 for angle in angles):
            visual_gaps.append(side + ": opposite oblique upper-body elbow views with body-hidden pairs missing")
    if not views:
        visual_gaps.append("No original images supplied")
    gaps.extend(original_gaps)
    return {"outfit": outfit, "shape_or_motion": "defect" if defects else ("incomplete" if gaps else "measured"),
            "defects": sorted(set(defects)), "gaps": sorted(set(gaps)),
            "fit_parameters": parameters, "opposite_corners": coverage,
            "originals_verified": len(views) if not original_gaps else None,
            "elbow_yaws": {side: sorted(angles) for side, angles in elbow_views.items()},
            "appearance_gaps": sorted(set(visual_gaps + original_gaps)),
            "appearance": "requires_original_image_review"}


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("plan", type=Path)
    args = parser.parse_args()
    result = audit(read(args.plan), args.plan.resolve().parent)
    print(json.dumps(result, indent=2, ensure_ascii=False))
    raise SystemExit(0 if result["shape_or_motion"] == "measured" else 1)
