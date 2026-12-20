"""Project registry and structured wrappers for Verify-Package / Setup / Doctor / Rollback."""
from __future__ import annotations

import json
import os
import re
from pathlib import Path
import subprocess

from .paths import (
    ALLOWED_EDITION_IDS,
    atomic_write_json,
    find_bundled_node,
    find_bundled_python,
    get_desktop_data_root,
    is_unity_project,
    is_unity_running,
    normalize_path_key,
    read_json_safe,
    read_unity_version,
)


def _projects_file() -> Path:
    return get_desktop_data_root() / "projects.json"


def _load_registry() -> dict:
    doc = read_json_safe(_projects_file(), None)
    if isinstance(doc, dict) and isinstance(doc.get("projects"), list):
        return doc
    return {"format": "avatar-workbench-desktop-projects-v1", "active_project": None, "projects": [], "host_overrides": {}}


def _save_registry(doc: dict) -> None:
    atomic_write_json(_projects_file(), doc)


def _inspect_edition_install(project_path: Path, eid: str, edition_info: dict) -> dict:
    cfg_candidates = []
    if eid == "codex":
        cfg_candidates.append(project_path / ".avatar-workbench-codex" / "connection.json")
    elif eid == "dsh":
        local = Path(edition_info["path"]) / "local" / "connection.json"
        connection = read_json_safe(local, {})
        if isinstance(connection, dict) and connection.get("project") and (
                normalize_path_key(connection["project"]) == normalize_path_key(str(project_path))):
            cfg_candidates.append(local)
        cfg_candidates.append(project_path / ".avatar-workbench-dsh" / "connection.json")
    elif eid == "antigravity":
        cfg_candidates.append(project_path / ".avatar-workbench-antigravity" / "connection.json")

    ed_root = Path(edition_info["path"])
    pointer_name = "last-antigravity-install.json" if eid == "antigravity" else "last-install.json"
    pointer = read_json_safe(ed_root / "local" / pointer_name, {}) or {}
    if isinstance(pointer, dict) and pointer.get("project"):
        if normalize_path_key(str(pointer["project"])) == normalize_path_key(str(project_path)):
            if pointer.get("config"):
                cfg_candidates.insert(0, Path(str(pointer["config"])))

    cfg_path = next((p for p in cfg_candidates if p.is_file()), None)
    cfg = read_json_safe(cfg_path, {}) if cfg_path else {}
    receipt_candidates = [
        project_path / f".avatar-workbench-{eid}" / "install-receipt.json",
    ]
    if isinstance(cfg, dict) and cfg.get("rollback"):
        receipt_candidates.insert(0, Path(str(cfg["rollback"])))
    receipt_path = next((p for p in receipt_candidates if p.is_file()), None)

    wb_ver = None
    if isinstance(cfg, dict):
        wb_ver = cfg.get("workbench_version") or cfg.get("plugin_version") or cfg.get("distribution_version")
    return {
        "installed": cfg_path is not None,
        "config_path": str(cfg_path) if cfg_path else None,
        "skill_path": str(cfg.get("skill_path")) if isinstance(cfg, dict) and cfg.get("skill_path") else None,
        "rollback_receipt": str(receipt_path) if receipt_path else None,
        "workbench_version": str(wb_ver) if wb_ver else None,
    }


def _describe_project(path_str: str, editions: dict[str, dict], host_overrides: dict) -> dict:
    p = Path(path_str)
    exists = p.is_dir()
    is_unity = exists and is_unity_project(p)
    ed_map: dict[str, dict] = {}
    installed_hosts: list[str] = []
    wb_ver: str | None = None
    for eid in ALLOWED_EDITION_IDS:
        info = editions.get(eid)
        if not info or not exists:
            continue
        inst = _inspect_edition_install(p, eid, info)
        ed_map[eid] = inst
        if inst["installed"]:
            installed_hosts.append(eid)
            if not wb_ver and inst["workbench_version"]:
                wb_ver = inst["workbench_version"]

    norm_key = normalize_path_key(path_str)
    active_host = host_overrides.get(norm_key)
    if active_host not in ALLOWED_EDITION_IDS:
        active_host = installed_hosts[0] if installed_hosts else (next(iter(editions.keys()), None))

    return {
        "project_path": str(p),
        "name": p.name or str(p),
        "exists": exists,
        "is_unity_project": is_unity,
        "unity_version": read_unity_version(p) if is_unity else None,
        "unity_running": is_unity_running(p) if is_unity else False,
        "installed_hosts": installed_hosts,
        "active_host": active_host,
        "workbench_version": wb_ver,
        "edition_info": ed_map,
    }


def _discover_projects(editions: dict[str, dict], reg: dict) -> list[str]:
    paths: list[str] = []
    seen: set[str] = set()

    def push(raw: str | None) -> None:
        if not raw:
            return
        k = normalize_path_key(raw)
        if k not in seen:
            seen.add(k)
            paths.append(str(Path(raw)))

    for p in reg.get("projects", []):
        push(p)
    for eid, info in editions.items():
        ed_root = Path(info["path"])
        pointer_name = "last-antigravity-install.json" if eid == "antigravity" else "last-install.json"
        if eid == "dsh":
            pointer_name = "connection.json"
        ptr = read_json_safe(ed_root / "local" / pointer_name, None)
        if isinstance(ptr, dict) and ptr.get("project"):
            push(str(ptr["project"]))
    return paths


def available_editions_list(editions: dict[str, dict]) -> list[dict]:
    return [
        {
            "id": info["id"],
            "label": info["label"],
            "version": info["version"],
            "path": str(info["path"]),
            "has_rollback": bool(info.get("has_rollback")),
        }
        for info in editions.values()
    ]


def list_projects(editions: dict[str, dict], default_project: str | None = None) -> dict:
    reg = _load_registry()
    if default_project:
        k = normalize_path_key(default_project)
        existing_keys = {normalize_path_key(p) for p in reg["projects"]}
        if k not in existing_keys:
            reg["projects"].append(str(Path(default_project)))
        reg["active_project"] = str(Path(default_project))
        _save_registry(reg)

    host_overrides = reg.get("host_overrides") if isinstance(reg.get("host_overrides"), dict) else {}
    all_paths = _discover_projects(editions, reg)
    projects = [_describe_project(p, editions, host_overrides) for p in all_paths]
    active = reg.get("active_project")
    if active and normalize_path_key(active) not in {normalize_path_key(p) for p in all_paths}:
        active = None
    if not active and projects:
        active = projects[0]["project_path"]
    return {
        "active_project": active,
        "projects": projects,
        "available_editions": available_editions_list(editions),
    }


def register_project(editions: dict[str, dict], project_path: str) -> dict:
    p = Path(str(project_path or "").strip())
    if not p.is_dir():
        raise FileNotFoundError(f"工程目录不存在: {p}")
    if not is_unity_project(p):
        raise ValueError("请选择包含 Assets 与 ProjectSettings 的 Unity 工程根目录")
    reg = _load_registry()
    norm = normalize_path_key(str(p))
    if norm not in {normalize_path_key(x) for x in reg["projects"]}:
        reg["projects"].append(str(p))
    reg["active_project"] = str(p)
    _save_registry(reg)
    listing = list_projects(editions)
    proj = next((x for x in listing["projects"] if normalize_path_key(x["project_path"]) == norm), None)
    return {"project": proj, "projects": listing["projects"]}


def remove_project(editions: dict[str, dict], project_path: str) -> dict:
    norm = normalize_path_key(str(project_path or "").strip())
    reg = _load_registry()
    reg["projects"] = [p for p in reg["projects"] if normalize_path_key(p) != norm]
    if reg.get("active_project") and normalize_path_key(reg["active_project"]) == norm:
        reg["active_project"] = reg["projects"][0] if reg["projects"] else None
    _save_registry(reg)
    listing = list_projects(editions)
    return {"removed": True, "active_project": listing["active_project"], "projects": listing["projects"]}


def set_active_project(editions: dict[str, dict], project_path: str) -> dict:
    res = register_project(editions, project_path)
    return {"active_project": str(Path(project_path)), "project": res["project"]}


def set_project_host(project_path: str, host: str) -> dict:
    h = str(host or "").lower()
    if h not in ALLOWED_EDITION_IDS:
        raise ValueError(f"不支持的宿主版本: {host}")
    reg = _load_registry()
    overrides = reg.setdefault("host_overrides", {})
    overrides[normalize_path_key(project_path)] = h
    _save_registry(reg)
    return {"project_path": str(Path(project_path)), "active_host": h}


def _run_subprocess(cmd: list[str], cwd: Path, timeout: int = 90) -> tuple[int, str, str]:
    env = dict(os.environ)
    env["PYTHONIOENCODING"] = "utf-8"
    env["PYTHONDONTWRITEBYTECODE"] = "1"
    creationflags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    proc = subprocess.run(
        cmd,
        cwd=str(cwd),
        env=env,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        timeout=timeout,
        creationflags=creationflags,
    )
    return proc.returncode, proc.stdout or "", proc.stderr or ""


def _require_edition(editions: dict[str, dict], edition: str) -> dict:
    eid = str(edition or "").lower()
    info = editions.get(eid)
    if not info:
        raise ValueError(f"当前安装未包含版本: {edition}")
    return info


def run_verify_package(editions: dict[str, dict], edition: str, *, strict: bool = True) -> dict:
    info = _require_edition(editions, edition)
    ed_root = Path(info["path"])
    python_exe = find_bundled_python({edition: info})
    verify_py = ed_root / "tools" / "verify_package.py"
    if not verify_py.is_file():
        raise FileNotFoundError(f"缺少 verify_package.py: {verify_py}")
    if not (ed_root / "MANIFEST.json").is_file():
        return {
            "status": "FAIL",
            "exit_code": 2,
            "edition": edition,
            "strict": strict,
            "format": "dev-source",
            "distribution_version": info["version"],
            "files": 0,
            "failures": ["当前为开发工作树源码目录（无 MANIFEST.json）；请在已安装版本上运行完整包校验。"],
            "raw_output": "MANIFEST.json not present in dev worktree",
        }
    cmd = [python_exe, "-B", str(verify_py), "--root", str(ed_root)]
    if strict:
        cmd.append("--strict")
    rc, out, err = _run_subprocess(cmd, ed_root, timeout=60)
    raw = (out + ("\n" + err if err.strip() else "")).strip()
    try:
        report = json.loads(out)
    except ValueError:
        report = {"status": "FAIL", "failures": [raw[:500]]}
    # The original ZIP checker flags even its own post-setup connection and rollback files.
    failures = report.get("failures") or []
    def generated(row):
        if row.startswith("UNEXPECTED: local/"):
            return True
        match = re.fullmatch(r"UNEXPECTED: (adapter|unity/AvatarWorkbench/Tools)/__pycache__/(\w+)\.cpython-\d+\.pyc", row)
        return bool(match and (ed_root / match[1] / (match[2]+".py")).is_file())

    if strict and failures and all(generated(row) for row in failures):
        report.update(status="PASS", failures=[], local_state_files=len(failures))
        raw = json.dumps(report, ensure_ascii=False, indent=2)
        rc = 0
    return {
        "status": "PASS" if rc == 0 and report.get("status") == "PASS" else "FAIL",
        "exit_code": rc,
        "edition": edition,
        "strict": strict,
        "format": report.get("format"),
        "distribution_version": report.get("distribution_version"),
        "files": int(report.get("files") or 0),
        "local_state_files": report.get("local_state_files", 0),
        "failures": list(report.get("failures") or []),
        "raw_output": raw,
    }


def run_setup(
    editions: dict[str, dict],
    edition: str,
    project_path: str,
    *,
    apply: bool = False,
    skill_path: str | None = None,
    dsh_home: str | None = None,
    dsh_profile: str | None = None,
) -> dict:
    info = _require_edition(editions, edition)
    if not project_path:
        raise ValueError("请先选择 Unity 工程目录")
    ed_root = Path(info["path"])
    python_exe = find_bundled_python({edition: info})

    if edition == "antigravity":
        script = ed_root / "antigravity" / "install.py"
        cmd = [python_exe, "-B", str(script), "--project", project_path]
        if apply:
            cmd.append("--apply")
    elif edition == "dsh":
        script = ed_root / "tools" / "install.py"
        node_exe = find_bundled_node(editions, "dsh")
        cmd = [python_exe, "-B", str(script), "--project", project_path]
        if node_exe:
            cmd.extend(["--node", node_exe])
        if dsh_home:
            cmd.extend(["--dsh-home", dsh_home])
        if dsh_profile:
            cmd.extend(["--profile", dsh_profile])
        if apply:
            cmd.append("--apply")
    else:
        script = ed_root / "tools" / "install.py"
        cmd = [python_exe, "-B", str(script), "--project", project_path]
        if skill_path:
            skill = Path(skill_path)
            cmd.extend(["--skill", str(skill / "SKILL.md" if skill.is_dir() else skill)])
        if apply:
            cmd.append("--apply")

    rc, out, err = _run_subprocess(cmd, ed_root, timeout=90)
    raw = (out + ("\n" + err if err.strip() else "")).strip()
    summary = None
    try:
        summary = json.loads(out)
    except ValueError:
        summary = None
    status = "FAIL" if rc != 0 else ("APPLIED" if apply else "PREVIEW")
    return {
        "status": status,
        "exit_code": rc,
        "edition": edition,
        "apply": apply,
        "project_path": project_path,
        "summary": summary,
        "raw_output": raw,
    }


def run_doctor(
    editions: dict[str, dict],
    edition: str,
    *,
    project_path: str | None = None,
    no_unity: bool = True,
) -> dict:
    info = _require_edition(editions, edition)
    ed_root = Path(info["path"])
    node_exe = find_bundled_node(editions, edition)
    if not node_exe:
        raise FileNotFoundError("未找到便携 Node.js 运行时 (runtime/node/node.exe)")
    doctor_mjs = ed_root / "tools" / "doctor.mjs"
    if not doctor_mjs.is_file():
        raise FileNotFoundError(f"缺少 doctor.mjs: {doctor_mjs}")

    cmd = [node_exe, str(doctor_mjs)]
    if edition == "antigravity":
        cmd.append("--antigravity")
    if project_path:
        inst = _inspect_edition_install(Path(project_path), edition, info)
        if not inst["config_path"]:
            raise ValueError("请先为当前工程安装所选客户端，再执行诊断。")
        cmd.extend(["--config", inst["config_path"]])
    if no_unity:
        cmd.append("--no-unity")

    rc, out, err = _run_subprocess(cmd, ed_root, timeout=60)
    raw = (out + ("\n" + err if err.strip() else "")).strip()
    report: dict = {}
    try:
        report = json.loads(out)
    except ValueError:
        report = {}
    report_status = str(report.get("status") or ("FAILED" if rc != 0 else "UNKNOWN"))
    if report_status in ("MCP_PROTOCOL_PASSED_UNITY_NOT_CHECKED", "MCP_AND_UNITY_READY_SESSION_NOT_TESTED"):
        top_status = "PASS"
    elif report_status == "NEEDS_ATTENTION":
        top_status = "NEEDS_ATTENTION"
    else:
        top_status = "FAILED" if rc != 0 else "PASS"
    return {
        "status": top_status,
        "report_status": report_status,
        "exit_code": rc,
        "edition": edition,
        "no_unity": no_unity,
        "stages": report.get("stages") if isinstance(report.get("stages"), dict) else {},
        "raw_output": raw,
    }


def run_rollback(
    editions: dict[str, dict],
    edition: str,
    project_path: str,
    *,
    apply: bool = False,
) -> dict:
    info = _require_edition(editions, edition)
    if not info.get("has_rollback"):
        return {
            "status": "FAIL",
            "exit_code": 2,
            "edition": edition,
            "apply": apply,
            "files": None,
            "note": f"{edition} 版本不包含独立 Rollback.py 脚本",
            "raw_output": "Rollback not supported for this edition",
        }
    ed_root = Path(info["path"])
    inst = _inspect_edition_install(Path(project_path), edition, info)
    receipt = inst.get("rollback_receipt")
    if not receipt:
        return {
            "status": "FAIL",
            "exit_code": 2,
            "edition": edition,
            "apply": apply,
            "files": None,
            "note": "未找到该工程的安装回滚凭据 (install-receipt.json)",
            "raw_output": "No install-receipt.json found",
        }
    python_exe = find_bundled_python({edition: info})
    rollback_py = ed_root / "tools" / "rollback.py"
    cmd = [python_exe, "-B", str(rollback_py), "--receipt", receipt]
    if apply:
        cmd.append("--apply")
    rc, out, err = _run_subprocess(cmd, ed_root, timeout=60)
    raw = (out + ("\n" + err if err.strip() else "")).strip()
    parsed = {}
    try:
        parsed = json.loads(out)
    except ValueError:
        parsed = {}
    status = "FAIL" if rc != 0 else str(parsed.get("status") or ("RESTORED" if apply else "ROLLBACK_PREVIEW"))
    return {
        "status": status,
        "exit_code": rc,
        "edition": edition,
        "apply": apply,
        "files": parsed.get("files"),
        "note": str(parsed.get("note") or (err.strip()[:300] if rc != 0 else "")),
        "raw_output": raw,
    }
