#!/usr/bin/env python3
"""
StaTable Role Function Authoring Assistant for PowerSimBuilder.

Helps users implement # STABLE_USER_CODE_START:<Layer>.<Func> stubs in *_powersim.py via:
  1. C-to-Python quick conversion (when pasted hint contains C syntax / ctx->data.)
  2. Offline domain heuristic & GLOBAL_VARIABLES matcher (zero external dependencies)
  3. Optional Gemini API synthesis (google-genai Interactions API + gemini-4-hydrogen)

Usage:
  python tools/role_function_assistant.py --list --code-file generated/CookingHeaterController_powersim.py
  python tools/role_function_assistant.py --suggest --code-file generated/CookingHeaterController_powersim.py --layer MwOven --func F_SetTopHeaterDuty
  python tools/role_function_assistant.py --suggest-batch --code-file generated/CookingHeaterController_powersim.py
"""
from __future__ import annotations

import argparse
import ast
import json
import os
import re
import sys
import textwrap
import xml.etree.ElementTree as ET
from pathlib import Path
from typing import Any


MARKER_START_RE = re.compile(r"^\s*#\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$")
MARKER_END_RE = re.compile(r"^\s*#\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$")
SOURCE_FILE_RE = re.compile(r"^Source file:\s*(.+)$", re.MULTILINE)

ROLE_PATHS_CACHE_FILENAME = ".psbrole_paths.json"
SKIP_SCAN_DIRS = {"bin", "obj", ".git", "node_modules", "__pycache__", ".venv", "venv", "tmp", ".vs"}


def _path_cache_file(code_file: Path | None) -> Path | None:
    if code_file is None:
        return None
    base = code_file.parent if code_file.is_file() or code_file.suffix else code_file
    if not base.exists():
        # Climb to nearest existing parent directory
        cur = base
        while cur and not cur.exists():
            p = cur.parent
            if p == cur:
                return None
            cur = p
        base = cur
    return base / ROLE_PATHS_CACHE_FILENAME


def _cache_key(code_file: Path | None) -> str:
    if code_file is None:
        return "default"
    return code_file.stem or code_file.name or "default"


def load_saved_paths(code_file: Path | None) -> dict[str, Any]:
    cache_path = _path_cache_file(code_file)
    if cache_path is None or not cache_path.is_file():
        return {}
    try:
        data = json.loads(cache_path.read_text(encoding="utf-8"))
        entry = data.get(_cache_key(code_file)) or data.get("default") or {}
        return entry if isinstance(entry, dict) else {}
    except Exception:
        return {}


def save_resolved_paths(
    code_file: Path | None,
    xml_path: str = "",
    c_dirs: list[str] | None = None,
) -> str:
    cache_path = _path_cache_file(code_file)
    if cache_path is None:
        return ""
    try:
        data = json.loads(cache_path.read_text(encoding="utf-8")) if cache_path.is_file() else {}
        if not isinstance(data, dict):
            data = {}
    except Exception:
        data = {}
    key = _cache_key(code_file)
    entry = dict(data.get(key) or {})
    if xml_path:
        entry["xml_path"] = str(Path(xml_path).resolve())
    if c_dirs is not None:
        clean_dirs: list[str] = []
        for d in c_dirs:
            if d and str(d) not in clean_dirs:
                clean_dirs.append(str(d))
        entry["c_dirs"] = clean_dirs
    data[key] = entry
    cache_path.write_text(json.dumps(data, indent=2, ensure_ascii=False), encoding="utf-8")
    return str(cache_path)


def _find_repo_root_from(start: Path | None) -> Path | None:
    cur = start
    while cur is not None:
        if (cur / "PowerSimBuilder.sln").is_file() or (cur / "tools" / "role_function_assistant.py").is_file():
            return cur
        p = cur.parent
        if p == cur:
            break
        cur = p
    return Path(__file__).resolve().parent.parent


def _bounded_search_filename(root: Path, filename: str, max_depth: int = 4) -> Path | None:
    if not root.is_dir() or not filename:
        return None
    root_depth = len(root.parts)
    try:
        for p in root.rglob(filename):
            if any(part in SKIP_SCAN_DIRS for part in p.parts):
                continue
            if len(p.parts) - root_depth <= max_depth and p.is_file():
                return p
    except Exception:
        return None
    return None



def _strip_indent(lines: list[str]) -> str:
    raw = "\n".join(lines)
    dedented = textwrap.dedent(raw).strip("\n")
    return dedented


def is_stub_body(body: str) -> bool:
    """Return True if a role function body is an unimplemented stub (return 0 / pass / TODO)."""
    meaningful: list[str] = []
    for ln in body.splitlines():
        s = ln.strip()
        if not s or s.startswith("#"):
            continue
        meaningful.append(s)
    if not meaningful:
        return True
    if meaningful in (["return 0"], ["pass"], ["return 0", "pass"], ["pass", "return 0"]):
        return True
    return False


def parse_globals_from_code(code: str) -> dict[str, Any]:
    """Parse GLOBAL_VARIABLES dict literal safely via ast."""
    try:
        tree = ast.parse(code)
    except SyntaxError:
        tree = None
    if tree is not None:
        for node in tree.body:
            if isinstance(node, ast.Assign):
                for target in node.targets:
                    if isinstance(target, ast.Name) and target.id == "GLOBAL_VARIABLES":
                        try:
                            val = ast.literal_eval(node.value)
                            if isinstance(val, dict):
                                return val
                        except Exception:
                            pass
    m = re.search(r"GLOBAL_VARIABLES\s*=\s*\{(.*?)\}", code, re.DOTALL)
    if not m:
        return {}
    keys = re.findall(r'"([A-Za-z_][A-Za-z0-9_]*)":', m.group(1))
    return {k: 0 for k in keys}


def parse_xml_metadata(xml_path: Path | None) -> dict[str, Any]:
    """Read RoleFunction descriptions, SystemVariables metadata, and caller transitions from StaTable XML."""
    info: dict[str, Any] = {"xml_path": "", "role_meta": {}, "transitions": {}, "called_by": {}, "var_meta": {}}
    if xml_path is None or not xml_path.is_file():
        return info
    try:
        tree = ET.parse(xml_path)
        root = tree.getroot()
    except Exception:
        return info

    info["xml_path"] = str(xml_path)
    role_meta: dict[tuple[str, str], dict[str, str]] = {}
    transitions: dict[str, list[str]] = {}
    called_by: dict[tuple[str, str], list[str]] = {}
    var_meta: dict[str, dict[str, str]] = {}

    for v in root.findall(".//GlobalDefinitions/SystemVariables/Variable"):
        vname = (v.attrib.get("name") or "").strip()
        if vname:
            var_meta[vname] = {
                "type": (v.attrib.get("type") or "").strip(),
                "unit": (v.attrib.get("unit") or "").strip(),
                "default_value": (v.attrib.get("default_value") or "").strip(),
                "description": (v.attrib.get("description") or v.attrib.get("title") or "").strip(),
                "group": (v.attrib.get("group") or "").strip(),
            }

    for rf in root.findall(".//SharedLibraries/RoleFunctionLibrary/RoleFunction"):
        ns = (rf.attrib.get("namespace") or "").strip()
        nm = (rf.attrib.get("name") or "").strip()
        if nm:
            fn = nm if nm.startswith("F_") else f"F_{nm}"
            role_meta[(ns, fn)] = {
                "title": (rf.attrib.get("title") or "").strip(),
                "description": (rf.attrib.get("description") or "").strip(),
            }

    for tab in root.findall("./Tab"):
        layer = tab.attrib.get("name") or ""
        sm = tab.find("./StateMachine")
        if sm is not None and not layer:
            layer = sm.attrib.get("layer_name") or ""
        for rf in tab.findall(".//RoleFunction"):
            nm = (rf.attrib.get("name") or "").strip()
            if nm:
                fn = nm if nm.startswith("F_") else f"F_{nm}"
                role_meta[(layer, fn)] = {
                    "title": (rf.attrib.get("title") or "").strip(),
                    "description": (rf.attrib.get("description") or "").strip(),
                }
        t_list: list[str] = []
        raw_trans: list[tuple[str, str, str]] = []
        for tr in tab.findall(".//Transition"):
            src = tr.attrib.get("source", "")
            ev = tr.attrib.get("event", "")
            tgt = tr.attrib.get("target", "")
            cond = tr.attrib.get("condition", "")
            act = tr.attrib.get("action", "")
            if cond or act:
                formatted = f"{src} --[{ev} | {cond} / {act}]--> {tgt}"
                t_list.append(formatted)
                raw_trans.append((cond, act, formatted))
        transitions[layer] = t_list[:15]

        # Build per-function caller index for this layer
        layer_funcs = [fn for (ly, fn) in role_meta if ly == layer]
        for fn in layer_funcs:
            bare = fn[2:] if fn.startswith("F_") else fn
            pat = re.compile(rf"\b(?:{re.escape(fn)}|{re.escape(bare)})\s*\(")
            matched = [fmt for (c, a, fmt) in raw_trans if pat.search(c) or pat.search(a)]
            if matched:
                called_by[(layer, fn)] = matched[:10]

    info["role_meta"] = role_meta
    info["transitions"] = transitions
    info["called_by"] = called_by
    info["var_meta"] = var_meta
    return info


def discover_xml_path_info(
    code: str,
    code_file: Path | None,
    xml_override: str = "",
) -> dict[str, Any]:
    """Resolve companion StaTable XML across recorded path, saved cache, and relocated folders."""
    m = SOURCE_FILE_RE.search(code)
    expected_str = m.group(1).strip() if m else ""
    expected_name = Path(expected_str).name if expected_str else ""

    if xml_override:
        p = Path(xml_override)
        if p.is_file():
            resolved = str(p.resolve())
            status = "found" if expected_str and Path(expected_str).resolve() == p.resolve() else "relocated"
            return {
                "status": status,
                "expected_path": expected_str,
                "resolved_path": resolved,
                "method": "override",
            }

    if expected_str:
        cand = Path(expected_str)
        if cand.is_file():
            return {
                "status": "found",
                "expected_path": expected_str,
                "resolved_path": str(cand.resolve()),
                "method": "recorded",
            }

    saved = load_saved_paths(code_file)
    saved_xml = saved.get("xml_path", "")
    if saved_xml and Path(saved_xml).is_file():
        return {
            "status": "relocated",
            "expected_path": expected_str,
            "resolved_path": str(Path(saved_xml).resolve()),
            "method": "saved_cache",
        }

    search_roots: list[Path] = []
    if code_file is not None:
        base = code_file.parent if (code_file.is_file() or code_file.suffix) else code_file
        search_roots.extend([base, base.parent])
    repo_root = _find_repo_root_from(code_file)
    if repo_root is not None:
        search_roots.extend([
            repo_root / "tests" / "data" / "scenarios",
            repo_root / "examples",
            repo_root.parent,
        ])

    if expected_name:
        seen_roots: set[str] = set()
        for root in search_roots:
            rkey = str(root)
            if rkey in seen_roots or not root.is_dir():
                continue
            seen_roots.add(rkey)
            direct = root / expected_name
            if direct.is_file():
                return {
                    "status": "relocated",
                    "expected_path": expected_str,
                    "resolved_path": str(direct.resolve()),
                    "method": "relocated_search",
                }
            found = _bounded_search_filename(root, expected_name, max_depth=4)
            if found is not None:
                return {
                    "status": "relocated",
                    "expected_path": expected_str,
                    "resolved_path": str(found.resolve()),
                    "method": "relocated_search",
                }
            # Also check sibling StaTable* folders -> samples/<name>
            try:
                for sib in root.iterdir():
                    if sib.is_dir() and "statable" in sib.name.lower():
                        for sub in (sib / expected_name, sib / "samples" / expected_name):
                            if sub.is_file():
                                return {
                                    "status": "relocated",
                                    "expected_path": expected_str,
                                    "resolved_path": str(sub.resolve()),
                                    "method": "relocated_search",
                                }
            except Exception:
                pass

    return {
        "status": "missing",
        "expected_path": expected_str,
        "resolved_path": "",
        "method": "missing",
    }


def discover_xml_path(code: str, code_file: Path | None, xml_override: str = "") -> Path | None:
    info = discover_xml_path_info(code, code_file, xml_override=xml_override)
    rp = info.get("resolved_path", "")
    return Path(rp) if rp else None



C_FUNC_HEADER_RE = re.compile(
    r"(?:^|\n)[ \t]*"
    r"(?:(?:static|inline|extern)\s+)*"
    r"(?:const\s+)?[A-Za-z_][A-Za-z0-9_\s\*]*?\s+"
    r"([A-Za-z_][A-Za-z0-9_]*)\s*"
    r"\(([^;{}()]*)\)\s*(\{|;)",
    re.MULTILINE,
)
C_CONTROL_WORDS = {"if", "else", "for", "while", "switch", "return", "sizeof", "typedef"}
C_USER_BLOCK_START_RE = re.compile(
    r"/\*\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*\*/"
    r"|//\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\b"
)
C_USER_BLOCK_END_RE = re.compile(
    r"/\*\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*\*/"
    r"|//\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\b"
)


def _extract_balanced_brace_block(text: str, open_idx: int) -> tuple[str, int]:
    """Return content inside `{ ... }` starting at `open_idx`, ignoring comments and strings."""
    n = len(text)
    if open_idx >= n or text[open_idx] != "{":
        return "", open_idx
    depth = 1
    i = open_idx + 1
    in_sl = False
    in_ml = False
    in_str = ""
    while i < n and depth > 0:
        ch = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if in_sl:
            if ch == "\n":
                in_sl = False
        elif in_ml:
            if ch == "*" and nxt == "/":
                in_ml = False
                i += 1
        elif in_str:
            if ch == "\\":
                i += 1
            elif ch == in_str:
                in_str = ""
        else:
            if ch == "/" and nxt == "/":
                in_sl = True
                i += 1
            elif ch == "/" and nxt == "*":
                in_ml = True
                i += 1
            elif ch in ('"', "'"):
                in_str = ch
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    return text[open_idx + 1 : i], i + 1
        i += 1
    return text[open_idx + 1 :], n


def _mask_c_comments(text: str) -> str:
    """Replace C `//` and `/* ... */` comments with spaces while keeping newlines & offsets."""
    out = list(text)
    n = len(text)
    i = 0
    in_sl = False
    in_ml = False
    in_str = ""
    while i < n:
        ch = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if in_sl:
            if ch == "\n":
                in_sl = False
            else:
                out[i] = " "
        elif in_ml:
            if ch == "*" and nxt == "/":
                out[i] = " "
                out[i + 1] = " "
                in_ml = False
                i += 1
            elif ch != "\n":
                out[i] = " "
        elif in_str:
            if ch == "\\" and i + 1 < n:
                i += 1
            elif ch == in_str:
                in_str = ""
        else:
            if ch == "/" and nxt == "/":
                out[i] = " "
                out[i + 1] = " "
                in_sl = True
                i += 1
            elif ch == "/" and nxt == "*":
                out[i] = " "
                out[i + 1] = " "
                in_ml = True
                i += 1
            elif ch in ('"', "'"):
                in_str = ch
        i += 1
    return "".join(out)


def classify_c_body(raw_body: str, is_prototype: bool = False) -> tuple[str, str]:
    """Distinguish real C implementation ('c_implemented') from unimplemented stub ('c_stub')."""
    if is_prototype:
        return "c_stub", "header prototype only (no C body)"
    has_todo = bool(re.search(r"\b(?:TODO|FIXME|STUB|NOT_IMPLEMENTED)\b", raw_body, re.IGNORECASE))
    cleaned = re.sub(r"/\*.*?\*/", "", raw_body, flags=re.DOTALL)
    cleaned = re.sub(r"//[^\n]*", "", cleaned)
    # Strip unused-parameter boilerplate anywhere (even on same line as return 0;)
    cleaned = re.sub(r"\(void\)\s*[A-Za-z_][A-Za-z0-9_]*\s*;", "", cleaned)
    cleaned = re.sub(r"\bUNUSED\s*\([^)]+\)\s*;", "", cleaned, flags=re.IGNORECASE)

    stmts: list[str] = []
    for ln in cleaned.splitlines():
        s = ln.strip()
        if not s or s in ("{", "}"):
            continue
        stmts.append(s)

    if not stmts:
        return "c_stub", "empty C body" + (" (TODO)" if has_todo else "")

    joined = " ".join(stmts).strip()
    if re.match(r"^return\s*(?:0|0U|0L|true|false|NULL)?\s*;?$", joined):
        return "c_stub", "trivial return stub only" + (" (TODO)" if has_todo else "")

    return "c_implemented", "C implementation detected"


def extract_c_functions_from_file(path: Path) -> list[dict[str, Any]]:
    """Extract marked StaTable C blocks and standard C function definitions/prototypes."""
    try:
        text = path.read_text(encoding="utf-8", errors="replace").replace("\r\n", "\n")
    except Exception:
        return []

    entries: list[dict[str, Any]] = []

    # 1. Explicit /* STABLE_USER_CODE_START:Layer.Func */ blocks
    for ms in C_USER_BLOCK_START_RE.finditer(text):
        layer = ms.group(1) or ms.group(3) or ""
        func = ms.group(2) or ms.group(4) or ""
        tail = text[ms.end() :]
        end_m = None
        for me in C_USER_BLOCK_END_RE.finditer(tail):
            elayer = me.group(1) or me.group(3) or ""
            efunc = me.group(2) or me.group(4) or ""
            if elayer == layer and efunc == func:
                end_m = me
                break
        if end_m is None:
            continue
        raw_body = textwrap.dedent(tail[: end_m.start()]).strip("\n")
        c_status, reason = classify_c_body(raw_body, is_prototype=False)
        entries.append({
            "kind": "marker",
            "layer": layer,
            "name": func,
            "file": str(path),
            "line": text[: ms.start()].count("\n") + 1,
            "is_prototype": False,
            "c_status": c_status,
            "reason": reason,
            "raw_body": raw_body,
        })

    # 2. Standard C function definitions & prototypes (header scanned with comments masked)
    masked = _mask_c_comments(text)
    for m in C_FUNC_HEADER_RE.finditer(masked):
        fname = m.group(1).strip()
        if fname in C_CONTROL_WORDS:
            continue
        term = m.group(3)
        start_line = text[: m.start(1)].count("\n") + 1
        if term == ";":
            c_status, reason = classify_c_body("", is_prototype=True)
            entries.append({
                "kind": "prototype",
                "layer": "",
                "name": fname,
                "file": str(path),
                "line": start_line,
                "is_prototype": True,
                "c_status": c_status,
                "reason": reason,
                "raw_body": "",
            })
        else:
            open_idx = m.end() - 1
            raw_block, _ = _extract_balanced_brace_block(text, open_idx)
            raw_body = textwrap.dedent(raw_block).strip("\n")
            c_status, reason = classify_c_body(raw_body, is_prototype=False)
            entries.append({
                "kind": "definition",
                "layer": "",
                "name": fname,
                "file": str(path),
                "line": start_line,
                "is_prototype": False,
                "c_status": c_status,
                "reason": reason,
                "raw_body": raw_body,
            })

    return entries


def discover_c_sources(
    code_file: Path | None,
    xml_resolved: Path | None,
    c_paths: list[str] | None = None,
) -> dict[str, Any]:
    """Find C/H source files from explicit inputs, saved cache, or relocated XML/code siblings."""
    explicit_missing: list[str] = []
    explicit_dirs: list[str] = []
    explicit_files: list[Path] = []
    relocated_cache = False

    for raw in (c_paths or []):
        if not raw:
            continue
        p = Path(raw)
        if p.is_file():
            explicit_files.append(p.resolve())
            if str(p.parent.resolve()) not in explicit_dirs:
                explicit_dirs.append(str(p.parent.resolve()))
        elif p.is_dir():
            if str(p.resolve()) not in explicit_dirs:
                explicit_dirs.append(str(p.resolve()))
        else:
            explicit_missing.append(raw)

    saved = load_saved_paths(code_file)
    saved_dirs = saved.get("c_dirs") or []
    valid_saved_dirs: list[str] = []
    missing_saved_dirs: list[str] = []
    for d in saved_dirs:
        if Path(d).is_dir():
            valid_saved_dirs.append(str(Path(d).resolve()))
        else:
            missing_saved_dirs.append(d)

    candidate_dirs: list[Path] = [Path(d) for d in explicit_dirs]
    candidate_dirs.extend(Path(d) for d in valid_saved_dirs)

    if xml_resolved is not None and xml_resolved.is_file():
        xp = xml_resolved.parent
        for d in (xp, xp / "src", xp / "role", xp.parent / "src", xp.parent / "role", xp.parent / "include", xp.parent / "common"):
            if d.is_dir():
                candidate_dirs.append(d.resolve())
    if code_file is not None:
        cp = code_file.parent if (code_file.is_file() or code_file.suffix) else code_file
        for d in (cp / "c_src", cp / "role_c", cp.parent / "c_src", cp.parent / "role_c", cp.parent / "statable_c"):
            if d.is_dir():
                candidate_dirs.append(d.resolve())

    # If a saved C dir went missing, try searching siblings near code_file/repo root
    if missing_saved_dirs and not explicit_dirs:
        repo_root = _find_repo_root_from(code_file)
        if repo_root is not None:
            for d in (repo_root / "tests" / "data" / "scenarios", repo_root / "examples"):
                if d.is_dir():
                    for sub in d.iterdir():
                        if sub.is_dir():
                            candidate_dirs.append(sub.resolve())

    dedup_dirs: list[Path] = []
    seen_dirs: set[str] = set()
    for d in candidate_dirs:
        key = str(d)
        if key not in seen_dirs and d.is_dir():
            seen_dirs.add(key)
            dedup_dirs.append(d)

    files: list[Path] = list(explicit_files)
    seen_files: set[str] = {str(f) for f in files}
    for d in dedup_dirs:
        root_depth = len(d.parts)
        for ext in ("*.c", "*.h"):
            try:
                for fp in d.rglob(ext):
                    if any(part in SKIP_SCAN_DIRS for part in fp.parts):
                        continue
                    if len(fp.parts) - root_depth <= 3 and fp.is_file():
                        s = str(fp.resolve())
                        if s not in seen_files:
                            seen_files.add(s)
                            files.append(fp.resolve())
            except Exception:
                pass

    c_only_count = sum(1 for f in files if f.suffix.lower() == ".c")
    if explicit_missing or missing_saved_dirs:
        relocated_cache = bool(files)

    if not files:
        status = "missing"
    elif relocated_cache or (not explicit_dirs and valid_saved_dirs):
        status = "relocated"
    else:
        status = "found"

    return {
        "status": status,
        "search_dirs": [str(d) for d in dedup_dirs],
        "files": [str(f) for f in sorted(files)],
        "file_count": len(files),
        "c_file_count": c_only_count,
        "missing_paths": explicit_missing + missing_saved_dirs,
    }


def _match_priority(entry: dict[str, Any], layer: str, func: str) -> int | None:
    bare = func[2:] if func.startswith("F_") else func
    name = entry["name"]
    elayer = entry["layer"]
    if entry["kind"] == "marker" and elayer == layer and name in (func, bare):
        base = 100
    elif name == f"{layer}_{func}" or name == f"{layer}_{bare}":
        base = 90
    elif name == func:
        base = 80
    elif name == bare:
        base = 70
    elif name.lower() in (func.lower(), bare.lower(), f"{layer}_{bare}".lower()):
        base = 60
    else:
        return None
    if entry["c_status"] == "c_implemented":
        return base + 10
    if not entry["is_prototype"]:
        return base + 5
    return base


def scan_c_role_functions(
    code: str,
    code_file: Path | None = None,
    xml_path: str = "",
    c_paths: list[str] | None = None,
    save_paths: bool = False,
) -> dict[str, Any]:
    """Resolve XML & C sources, classify every role function's C status, and preview conversions."""
    xml_res = discover_xml_path_info(code, code_file, xml_override=xml_path)
    xml_p = Path(xml_res["resolved_path"]) if xml_res.get("resolved_path") else None
    xml_info = parse_xml_metadata(xml_p)
    globals_dict = parse_globals_from_code(code)
    items = parse_role_functions(code, xml_info)

    c_src_info = discover_c_sources(code_file, xml_p, c_paths=c_paths)
    if save_paths and code_file is not None:
        save_dirs = [d for d in (c_paths or []) if Path(d).is_dir()]
        if not save_dirs and c_src_info["search_dirs"] and c_paths:
            save_dirs = [str(Path(p).resolve()) for p in c_paths if Path(p).is_dir()]
        save_resolved_paths(
            code_file,
            xml_path=xml_res.get("resolved_path", ""),
            c_dirs=save_dirs if c_paths is not None else None,
        )

    c_entries: list[dict[str, Any]] = []
    for fp_str in c_src_info["files"]:
        c_entries.extend(extract_c_functions_from_file(Path(fp_str)))

    results: list[dict[str, Any]] = []
    counts = {"total": len(items), "py_implemented": 0, "c_implemented": 0, "c_stub": 0, "missing_in_c": 0}

    for item in items:
        layer = item["layer"]
        func = item["func"]
        py_status = item["status"]
        if py_status == "implemented":
            counts["py_implemented"] += 1

        best_entry: dict[str, Any] | None = None
        best_score = -1
        for e in c_entries:
            sc = _match_priority(e, layer, func)
            if sc is not None and sc > best_score:
                best_score = sc
                best_entry = e

        if best_entry is None:
            c_status = "missing_in_c"
            c_reason = "not found in C sources"
            c_file = ""
            c_line = 0
            c_body = ""
            candidate_py = ""
            syntax_ok = False
            syntax_error = ""
            counts["missing_in_c"] += 1
        else:
            c_status = best_entry["c_status"]
            c_reason = best_entry["reason"]
            c_file = best_entry["file"]
            c_line = best_entry["line"]
            c_body = best_entry["raw_body"]
            if c_status == "c_implemented":
                counts["c_implemented"] += 1
                candidate_py = convert_c_snippet_to_python(c_body, globals_dict)
                syntax_ok, syntax_error = validate_python_body(candidate_py)
            else:
                counts["c_stub"] += 1
                candidate_py = ""
                syntax_ok = False
                syntax_error = ""

        results.append({
            "layer": layer,
            "func": func,
            "title": item["title"],
            "description": item["description"],
            "called_by": item.get("called_by", []),
            "py_status": py_status,
            "current_body": item["current_body"],
            "c_status": c_status,
            "c_reason": c_reason,
            "c_file": c_file,
            "c_line": c_line,
            "c_body": c_body,
            "candidate_python": candidate_py,
            "syntax_ok": syntax_ok,
            "syntax_error": syntax_error,
            "protected": py_status == "implemented",
        })

    return {
        "xml": xml_res,
        "c_sources": c_src_info,
        "summary": counts,
        "var_meta": xml_info.get("var_meta", {}),
        "globals": list(globals_dict.keys()),
        "functions": results,
    }


def parse_role_functions(code: str, xml_info: dict[str, Any] | None = None) -> list[dict[str, Any]]:
    """Extract all STABLE_USER_CODE role functions from *_powersim.py source."""
    lines = code.replace("\r\n", "\n").split("\n")
    items: list[dict[str, Any]] = []
    role_meta = (xml_info or {}).get("role_meta", {})
    called_by_map = (xml_info or {}).get("called_by", {})

    i = 0
    while i < len(lines):
        m = MARKER_START_RE.match(lines[i])
        if m:
            layer, func = m.group(1), m.group(2)
            body_lines: list[str] = []
            j = i + 1
            while j < len(lines):
                me = MARKER_END_RE.match(lines[j])
                if me and me.group(1) == layer and me.group(2) == func:
                    break
                body_lines.append(lines[j])
                j += 1
            body = _strip_indent(body_lines)
            meta = role_meta.get((layer, func)) or {}
            items.append({
                "layer": layer,
                "func": func,
                "status": "stub" if is_stub_body(body) else "implemented",
                "title": meta.get("title", ""),
                "description": meta.get("description", ""),
                "called_by": called_by_map.get((layer, func), []),
                "current_body": body,
                "start_line": i + 1,
            })
            i = j + 1
        else:
            i += 1
    return items


def validate_python_body(body: str) -> tuple[bool, str]:
    """Validate that generated body compiles cleanly inside def _f(self):."""
    clean = textwrap.dedent(body).strip("\n")
    if not clean:
        return False, "Empty body"
    wrapped = "def _f(self):\n" + textwrap.indent(clean, "    ") + "\n"
    try:
        ast.parse(wrapped)
        return True, ""
    except SyntaxError as exc:
        return False, f"SyntaxError line {exc.lineno}: {exc.msg}"


def looks_like_c_code(hint: str) -> bool:
    if not hint:
        return False
    c_markers = ["ctx->data.", "->", ";", "&&", "||", "/*", "//", "uint8_t", "uint16_t"]
    if any(tok in hint for tok in c_markers):
        return True
    if re.search(r"\bif\s*\([^)]+\)\s*\{?", hint):
        return True
    return False


def _convert_c_ternary(expr: str) -> str:
    """Convert C `cond ? true_val : false_val` (including parenthesized) to Python conditional expression."""
    s = expr.strip()
    if "?" not in s or ":" not in s:
        return s
    while s.startswith("(") and s.endswith(")"):
        depth = 0
        enclosed = True
        in_str = ""
        i = 0
        while i < len(s):
            ch = s[i]
            if in_str:
                if ch == "\\":
                    i += 2
                    continue
                if ch == in_str:
                    in_str = ""
            else:
                if ch in ('"', "'"):
                    in_str = ch
                elif ch in ("(", "["):
                    depth += 1
                elif ch in (")", "]"):
                    depth -= 1
                    if depth == 0 and i < len(s) - 1:
                        enclosed = False
                        break
            i += 1
        if enclosed and depth == 0:
            s = s[1:-1].strip()
        else:
            break

    depth = 0
    in_str = ""
    q_idx = -1
    c_idx = -1
    i = 0
    while i < len(s):
        ch = s[i]
        if in_str:
            if ch == "\\":
                i += 2
                continue
            if ch == in_str:
                in_str = ""
            i += 1
            continue
        if ch in ('"', "'"):
            in_str = ch
        elif ch in ("(", "["):
            depth += 1
        elif ch in (")", "]"):
            depth = max(0, depth - 1)
        elif depth == 0:
            if ch == "?" and q_idx < 0:
                q_idx = i
            elif ch == ":" and q_idx >= 0 and c_idx < 0:
                c_idx = i
                break
        i += 1
    if q_idx > 0 and c_idx > q_idx:
        cond = _convert_c_ternary(s[:q_idx].strip())
        t_val = _convert_c_ternary(s[q_idx + 1 : c_idx])
        f_val = _convert_c_ternary(s[c_idx + 1 :])
        return f"({t_val} if {cond} else {f_val})"
    return s


def convert_c_snippet_to_python(hint: str, globals_dict: dict[str, Any]) -> str:
    """Enhanced converter from StaTable C expressions/statements to PowerSimBuilder Python."""
    raw = hint.replace("\r\n", "\n")
    raw = re.sub(r"/\*.*?\*/", "", raw, flags=re.DOTALL)

    lines_out: list[str] = []
    indent = 0
    known_vars = set(globals_dict.keys())
    c_cast_re = re.compile(
        r"\(\s*(?:const\s+)?(?:unsigned\s+|signed\s+)?"
        r"(?:uint(?:8|16|32|64)_t|int(?:8|16|32|64)_t|float|double|bool|int|long|short|char)\s*\)"
    )

    def _conv_expr(expr: str) -> str:
        s = expr.strip()
        s = c_cast_re.sub("", s)
        s = re.sub(r"\b(\d+)[uUlLfF]+\b", r"\1", s)
        s = re.sub(r"ctx->data\.([A-Za-z_][A-Za-z0-9_]*)", r'self.globals.get("\1", 0)', s)
        s = re.sub(r"\bMIN\s*\(", "min(", s)
        s = re.sub(r"\bMAX\s*\(", "max(", s)
        s = re.sub(r"\bABS\s*\(", "abs(", s)
        s = re.sub(
            r"\bCLAMP\s*\(\s*([^,]+)\s*,\s*([^,]+)\s*,\s*([^)]+)\s*\)",
            r"max(\2, min(\3, \1))",
            s,
        )
        s = s.replace("&&", " and ").replace("||", " or ")
        s = re.sub(r"!(?!=)", " not ", s)
        s = re.sub(r"\btrue\b", "True", s)
        s = re.sub(r"\bfalse\b", "False", s)
        s = re.sub(r"\bNULL\b", "None", s)
        # Bare known globals -> self.globals.get(...)
        for var in sorted(known_vars, key=len, reverse=True):
            s = re.sub(
                rf'(?<!["\'.])\b{re.escape(var)}\b(?!["\'])',
                f'self.globals.get("{var}", 0)',
                s,
            )
        s = _convert_c_ternary(s)
        return re.sub(r"\s+", " ", s).strip()

    for raw_ln in raw.split("\n"):
        ln = raw_ln.strip()
        if not ln:
            continue
        if ln.startswith("//"):
            lines_out.append("    " * indent + "# " + ln[2:].strip())
            continue

        while ln.startswith("}"):
            indent = max(0, indent - 1)
            ln = ln[1:].strip()
        if not ln:
            continue

        inline_comment = ""
        if "//" in ln:
            ln, c_part = ln.split("//", 1)
            ln = ln.strip()
            inline_comment = "  # " + c_part.strip()

        if re.match(r"^\(void\)\s*[A-Za-z_][A-Za-z0-9_]*\s*;$", ln):
            lines_out.append("    " * indent + f"# {ln}{inline_comment}")
            continue

        m_else_if = re.match(r"^(?:else\s+if|elif)\s*\((.+)\)\s*\{?$", ln)
        if m_else_if:
            cond_py = _conv_expr(m_else_if.group(1))
            lines_out.append("    " * indent + f"elif {cond_py}:" + inline_comment)
            indent += 1
            continue

        m_if = re.match(r"^if\s*\((.+)\)\s*\{$", ln)
        if m_if:
            cond_py = _conv_expr(m_if.group(1))
            lines_out.append("    " * indent + f"if {cond_py}:" + inline_comment)
            indent += 1
            continue

        m_one = re.match(r"^if\s*\((.+)\)(?!\s*\{)\s*(.+?);?$", ln)
        if m_one:
            cond_py = _conv_expr(m_one.group(1))
            lines_out.append("    " * indent + f"if {cond_py}:" + inline_comment)
            inner = convert_c_snippet_to_python(m_one.group(2), globals_dict)
            for sub in inner.splitlines():
                if sub.strip() != "return 0":
                    lines_out.append("    " * (indent + 1) + sub)
            continue

        m_if_open = re.match(r"^if\s*\((.+)\)\s*$", ln)
        if m_if_open:
            cond_py = _conv_expr(m_if_open.group(1))
            lines_out.append("    " * indent + f"if {cond_py}:" + inline_comment)
            indent += 1
            continue

        if re.match(r"^else\s*\{?$", ln):
            lines_out.append("    " * indent + "else:" + inline_comment)
            indent += 1
            continue

        # Flag complex C control blocks instead of emitting invalid Python
        if re.match(r"^(?:for|while|switch)\s*\(", ln) or re.match(r"^(?:case\b|default\s*:|#define\b|#if)", ln):
            lines_out.append("    " * indent + f"# [C-REVIEW] {ln}{inline_comment}")
            if ln.endswith("{"):
                indent += 1
            continue

        ln = ln.rstrip(";").strip()
        if ln.endswith("{"):
            ln = ln[:-1].strip()

        # Increment / decrement: ctx->data.x++ / x--
        m_inc = re.match(r"^(?:ctx->data\.)?([A-Za-z_][A-Za-z0-9_]*)\s*(\+\+|--)$", ln)
        if m_inc:
            var, op = m_inc.group(1), m_inc.group(2)
            delta = "+ 1" if op == "++" else "- 1"
            lines_out.append(
                "    " * indent + f'self.globals["{var}"] = self.globals.get("{var}", 0) {delta}{inline_comment}'
            )
            continue

        # Assignment: ctx->data.foo = rhs  or  += -= *= /= &= |=
        m_asgn = re.match(r"^(?:ctx->data\.)?([A-Za-z_][A-Za-z0-9_]*)\s*([+\-*/&|]?=)\s*(.+)$", ln)
        if m_asgn:
            lhs = m_asgn.group(1)
            op = m_asgn.group(2)
            rhs = _conv_expr(m_asgn.group(3))
            if op == "=":
                lines_out.append("    " * indent + f'self.globals["{lhs}"] = {rhs}{inline_comment}')
            else:
                base_op = op[0]
                lines_out.append(
                    "    " * indent
                    + f'self.globals["{lhs}"] = self.globals.get("{lhs}", 0) {base_op} ({rhs}){inline_comment}'
                )
            continue

        if ln == "return":
            lines_out.append("    " * indent + f"return 0{inline_comment}")
            continue

        m_ret = re.match(r"^return\s+(.+)$", ln)
        if m_ret:
            lines_out.append("    " * indent + f"return {_conv_expr(m_ret.group(1))}{inline_comment}")
            continue

        lines_out.append("    " * indent + f"{_conv_expr(ln)}{inline_comment}")

    has_return = any(l.strip().startswith("return ") for l in lines_out)
    if not has_return:
        lines_out.append("return 0")
    return "\n".join(lines_out)


def _extract_number(hint: str, default: float) -> float | int:
    m = re.search(r"(-?\d+(?:\.\d+)?)", hint or "")
    if not m:
        return default
    val = float(m.group(1))
    return int(val) if val.is_integer() else val


def _pick_existing(g: dict[str, Any], *names: str) -> list[str]:
    return [n for n in names if n in g]


def synthesize_heuristic_body(
    layer: str,
    func: str,
    globals_dict: dict[str, Any],
    description: str = "",
    hint: str = "",
) -> tuple[str, str]:
    """Generate an executable, domain-aligned Python body without needing external API access."""
    g = globals_dict
    fn = func if func.startswith("F_") else f"F_{func}"
    short = fn[2:]
    low = short.lower()
    hint_low = (hint or "").lower()

    # 1. Oven / Thermistor / PID heating rules
    if low == "readthermistors" or ("thermistor" in low and "read" in low):
        lines = ['# Sample oven_current_temp and compute virtual thermistor channels',
                 'temp = float(self.inputs.get("oven_current_temp", self.globals.get("oven_current_temp", 25.0)) or 25.0)']
        if "thermistor_top" in g:
            lines.append('self.globals["thermistor_top"] = temp + 5.0')
        if "thermistor_middle" in g:
            lines.append('self.globals["thermistor_middle"] = temp')
        if "thermistor_bottom" in g:
            lines.append('self.globals["thermistor_bottom"] = temp - 5.0')
        lines.append("return 0")
        return "\n".join(lines), "Evaluates thermistor channels from measured oven_current_temp."

    if low == "startovenpid" or (low.startswith("start") and "pid" in low and "steam" not in low):
        lines = ["# Enable oven top heater PID control"]
        for k in _pick_existing(g, "heater_top_on"):
            lines.append(f'self.globals["{k}"] = 1')
        if not _pick_existing(g, "heater_top_on"):
            lines.append('self.globals["heater_top_on"] = 1')
        lines.append("return 0")
        return "\n".join(lines), "Enables oven PID heating flag."

    if low == "stopovenpid" or (low.startswith("stop") and "pid" in low and "steam" not in low):
        lines = ["# Disable oven heater PID and zero duty cycle"]
        for k in _pick_existing(g, "heater_top_on", "heater_middle_on", "heater_bottom_on"):
            lines.append(f'self.globals["{k}"] = 0')
        for k in _pick_existing(g, "heater_top_duty", "heater_middle_duty", "heater_bottom_duty"):
            lines.append(f'self.globals["{k}"] = 0')
        lines.append("return 0")
        return "\n".join(lines), "Stops oven PID control and zeroes heater duty."

    if low in ("settopheaterduty", "setbottomheaterduty", "setbackheaterduty", "setheaterpwm"):
        target_duty = "heater_top_duty"
        target_on = "heater_top_on"
        if "bottom" in low and "heater_bottom_duty" in g:
            target_duty = "heater_bottom_duty"
            target_on = "heater_bottom_on" if "heater_bottom_on" in g else "heater_top_on"
        elif "middle" in low or "back" in low:
            if "heater_middle_duty" in g:
                target_duty = "heater_middle_duty"
                target_on = "heater_middle_on" if "heater_middle_on" in g else "heater_top_on"
        return "\n".join([
            f"# Scale normalized heater_command (0.0-1.0) to PWM duty (0-100) while gated by {target_on}",
            f'if not self.globals.get("{target_on}", 0):',
            f'    self.globals["{target_duty}"] = 0',
            "    return 0",
            'cmd = float(self.inputs.get("heater_command", 0.0) or 0.0)',
            'duty = int(max(0, min(100, round(cmd * 100.0))))',
            f'self.globals["{target_duty}"] = duty',
            "return 0",
        ]), f"Converts heater_command (0..1) into clamped 0..100% duty on {target_duty}."

    if "overheat" in low and low.startswith("check"):
        thresh = _extract_number(hint, 250)
        sensor = "thermistor_top" if "thermistor_top" in g else "oven_current_temp"
        if "steam" in low and "boiler_temp" in g:
            sensor = "boiler_temp"
            thresh = _extract_number(hint, 130)
        elif "grill" in low and "oven_current_temp" in g:
            sensor = "oven_current_temp"
        lines = [
            f"# Safety overheat trip at > {thresh} degC",
            f'temp = float(self.globals.get("{sensor}", self.inputs.get("oven_current_temp", 25.0)) or 25.0)',
            f"if temp > {thresh}:",
        ]
        if "steam" in low and "pump_on" in g:
            lines.append('    self.globals["pump_on"] = 0')
        for k in _pick_existing(g, "heater_top_on", "heater_middle_on", "heater_bottom_on", "mag_on"):
            lines.append(f'    self.globals["{k}"] = 0')
        for k in _pick_existing(g, "heater_top_duty", "heater_middle_duty", "heater_bottom_duty"):
            lines.append(f'    self.globals["{k}"] = 0')
        if "error_code" in g or not lines:
            lines.append('    self.globals["error_code"] = 1')
        lines.append("return 0")
        return "\n".join(lines), f"Safety overheat interlock on {sensor} > {thresh} degC."

    if "dooropen" in low:
        lines = [
            "# Immediate hardware safety shutdown when door is open",
            'if self.inputs.get("door_open", self.globals.get("door_open", 0)):',
        ]
        for k in _pick_existing(g, "heater_top_on", "heater_middle_on", "heater_bottom_on",
                                "mag_on", "pump_on", "fan_on",
                                "heater_top_duty", "heater_middle_duty", "heater_bottom_duty", "mw_power"):
            lines.append(f'    self.globals["{k}"] = 0')
        if "error_code" in g:
            lines.append('    self.globals["error_code"] = 2')
        lines.append("return 0")
        return "\n".join(lines), "Immediate safety cutoff of heaters/magnetron on door_open."

    if low == "setheateron":
        duty = _extract_number(hint, 100)
        lines = [f"# Turn heaters ON at {duty}% duty"]
        for k in _pick_existing(g, "heater_top_on", "heater_middle_on", "heater_bottom_on"):
            lines.append(f'self.globals["{k}"] = 1')
        for k in _pick_existing(g, "heater_top_duty", "heater_middle_duty", "heater_bottom_duty"):
            lines.append(f'self.globals["{k}"] = {int(duty)}')
        lines.append("return 0")
        return "\n".join(lines), "Activates heaters at full or hinted duty."

    if low == "setheateroff":
        lines = ["# Turn all heaters OFF"]
        for k in _pick_existing(g, "heater_top_on", "heater_middle_on", "heater_bottom_on"):
            lines.append(f'self.globals["{k}"] = 0')
        for k in _pick_existing(g, "heater_top_duty", "heater_middle_duty", "heater_bottom_duty"):
            lines.append(f'self.globals["{k}"] = 0')
        lines.append("return 0")
        return "\n".join(lines), "Deactivates all heaters."

    # 2. Fan / Pump / Grill / Microwave / Steam
    if "fan" in low and ("on" in low or "off" in low or "pwm" in low):
        lines = ["# Control convection fan"]
        if low.endswith("off"):
            for k in _pick_existing(g, "fan_on", "fan_duty"):
                lines.append(f'self.globals["{k}"] = 0')
        elif "pwm" in low or "convection" in low:
            default_duty = int(_extract_number(hint, 80))
            if "fan_on" in g:
                lines.append('self.globals["fan_on"] = 1')
            lines.append(f'duty = int(max(0, min(100, self.inputs.get("fan_duty", {default_duty}) or 0)))')
            lines.append('self.globals["fan_duty"] = duty')
        else:
            if "fan_on" in g:
                lines.append('self.globals["fan_on"] = 1')
            if "fan_duty" in g:
                lines.append(f'self.globals["fan_duty"] = {int(_extract_number(hint, 100))}')
        lines.append("return 0")
        return "\n".join(lines), "Controls convection fan flag and PWM duty."

    if "pump" in low:
        lines = ["# Control boiler water pump"]
        if "off" in low:
            lines.append('self.globals["pump_on"] = 0')
        elif "pulse" in low:
            lines.extend([
                'self.globals["pump_on"] = 1',
                'self.globals["pump_pulse_count"] = int(self.globals.get("pump_pulse_count", 0)) + 1',
            ])
        else:
            lines.append('self.globals["pump_on"] = 1')
        lines.append("return 0")
        return "\n".join(lines), "Controls steam boiler pump output / pulse counter."

    if "steam" in low and "pid" in low:
        kp = _extract_number(hint, 5.0)
        lines = [
            "# Proportional steam boiler heater control",
            'target = float(self.inputs.get("steam_target_temp", self.globals.get("steam_target_temp", 100.0)) or 100.0)',
            'temp = float(self.globals.get("boiler_temp", self.inputs.get("boiler_temp", 25.0)) or 25.0)',
            f'duty = int(max(0, min(100, round((target - temp) * {kp}))))',
            'self.globals["heater_bottom_duty"] = duty' if "heater_bottom_duty" in g else 'self.globals["heater_top_duty"] = duty',
            "return 0",
        ]
        return "\n".join(lines), "Computes proportional boiler heater duty toward steam_target_temp."

    if "boiler" in low and ("start" in low or "stop" in low or "read" in low):
        if "read" in low:
            lines = [
                'raw = float(self.inputs.get("steam_sensor", self.globals.get("steam_sensor", 25.0)) or 25.0)',
                'self.globals["boiler_temp"] = raw',
                "return 0",
            ]
        elif "stop" in low:
            lines = ['self.globals["heater_bottom_on"] = 0', 'self.globals["heater_bottom_duty"] = 0', "return 0"]
        else:
            lines = ['self.globals["heater_bottom_on"] = 1', "return 0"]
        return "\n".join(lines), "Manages steam boiler heater state or temperature reading."

    if ("mag" in low or "mw" in low or "magnetron" in low) and ("on" in low or "off" in low or "pwm" in low or "start" in low or "stop" in low or "power" in low):
        if "off" in low or "stop" in low:
            lines = ['self.globals["mag_on"] = 0', 'self.globals["mw_power"] = 0', "return 0"]
        else:
            lines = [
                'self.globals["mag_on"] = 1',
                'target_w = int(self.inputs.get("mw_target_power", self.globals.get("mw_target_power", 600)) or 600)',
                'self.globals["mw_power"] = max(0, min(1200, target_w))',
                "return 0",
            ]
        return "\n".join(lines), "Controls magnetron ON/OFF state and microwave power level."

    if "anodecurrent" in low:
        limit = _extract_number(hint, 350)
        lines = [
            f"# Over-current protection on magnetron anode current (> {limit} mA)",
            'anode_ma = float(self.inputs.get("mw_anode_current", self.globals.get("mw_anode_current", 0.0)) or 0.0)',
            f"if anode_ma > {limit}:",
            '    self.globals["mag_on"] = 0',
            '    self.globals["mw_power"] = 0',
            '    self.globals["error_code"] = 3',
            "return 0",
        ]
        return "\n".join(lines), f"Trips magnetron if mw_anode_current exceeds {limit} mA."

    if "grill" in low:
        if "stop" in low or "off" in low:
            lines = ['self.globals["heater_middle_on"] = 0', 'self.globals["heater_middle_duty"] = 0', "return 0"]
        elif "duty" in low:
            duty = int(_extract_number(hint, 75))
            lines = [
                'self.globals["heater_middle_on"] = 1',
                f'self.globals["heater_middle_duty"] = int(max(0, min(100, self.inputs.get("heater_command", {duty / 100.0}) * 100)))',
                "return 0",
            ]
        else:
            lines = ['self.globals["heater_middle_on"] = 1', "return 0"]
        return "\n".join(lines), "Controls grill heating layer outputs."

    if "movingavg" in low or "readsensors" in low:
        lines = [
            "# Read physical sensor inputs with simple 1st-order smoothing",
            'alpha = 0.25',
            'cur_temp = float(self.inputs.get("oven_current_temp", self.globals.get("oven_current_temp", 25.0)) or 25.0)',
            'prev_temp = getattr(self, "_ma_temp", cur_temp)',
            'self._ma_temp = prev_temp + alpha * (cur_temp - prev_temp)',
            'self.globals["oven_current_temp"] = round(self._ma_temp, 3)',
        ]
        if "ir_value" in g:
            lines.append('self.globals["ir_value"] = float(self.inputs.get("ir_value", self.globals.get("ir_value", 0.0)) or 0.0)')
        lines.append("return 0")
        return "\n".join(lines), "Reads sensors with exponential moving average filter."

    if low.startswith("clear") and ("fault" in low or "error" in low):
        return "\n".join([
            "# Clear latched error code",
            'self.globals["error_code"] = 0',
            "return 0",
        ]), "Clears error_code to 0."

    if low.startswith("log") and ("fault" in low or "error" in low):
        return "\n".join([
            f'# Record fault in {layer}',
            'if not self.globals.get("error_code", 0):',
            '    self.globals["error_code"] = 1',
            "return 0",
        ]), f"Records non-zero fault code in layer {layer}."

    # 3. Generic camelCase token + GLOBAL_VARIABLES + hint matcher for custom projects
    tokens = [t.lower() for t in re.findall(r"[A-Z][a-z0-9]*", short) if len(t) >= 3]
    hint_words = [w.lower() for w in re.findall(r"[A-Za-z_][A-Za-z0-9_]*", (hint or "") + " " + (description or ""))]
    search_terms = set(tokens + hint_words)
    matched_vars = [
        k for k in g.keys()
        if any(term in k.lower() for term in search_terms if term not in {"set", "get", "read", "check", "start", "stop", "init", "self"})
    ][:4]

    lines = [f"# {layer}.{fn}: {description or 'Custom StaTable role function'}"]
    if hint and not looks_like_c_code(hint):
        lines.append(f"# Spec: {hint.strip().splitlines()[0][:80]}")
    val_num = _extract_number(hint, 1)
    if matched_vars:
        for mv in matched_vars:
            if low.startswith(("read", "get", "check", "monitor")):
                lines.append(f'val_{mv} = self.inputs.get("{mv}", self.globals.get("{mv}", 0))')
                lines.append(f'self.globals["{mv}"] = val_{mv}')
            elif low.startswith(("stop", "clear", "reset", "off")):
                lines.append(f'self.globals["{mv}"] = 0')
            else:
                lines.append(f'self.globals["{mv}"] = {val_num}')
    else:
        lines.append("# TODO: refine signal logic using self.inputs / self.globals")
    lines.append("return 0")
    return "\n".join(lines), f"Generated template matched against variables: {', '.join(matched_vars) or 'none'}."


def suggest_with_gemini(
    layer: str,
    func: str,
    globals_dict: dict[str, Any],
    description: str = "",
    hint: str = "",
    transitions: list[str] | None = None,
    model: str = "gemini-4-hydrogen",
) -> tuple[str, str]:
    """Call Gemini Interactions API to synthesize Python role function body."""
    if not (os.environ.get("GEMINI_API_KEY") or os.environ.get("GOOGLE_API_KEY")):
        raise RuntimeError("GEMINI_API_KEY (or GOOGLE_API_KEY) is not set.")
    try:
        from google import genai
    except ImportError as exc:
        raise RuntimeError("google-genai package is not installed.") from exc

    schema = {
        "type": "object",
        "properties": {
            "python_body": {"type": "string"},
            "explanation": {"type": "string"},
        },
        "required": ["python_body", "explanation"],
    }

    prompt = (
        "You are an embedded control engineer writing Python simulation code for a PowerSimBuilder StaTable Role Function.\n"
        f"Target method: def {func}(self) inside layer `{layer}`.\n"
        f"Role title/description: {description or '(none)'}\n"
        f"Available GLOBAL_VARIABLES keys: {list(globals_dict.keys())}\n"
        f"Layer transitions:\n{chr(10).join(transitions or [])}\n\n"
        f"User requirement / hint / C snippet:\n{hint or '(implement standard safe control/diagnostic behavior)'}\n\n"
        "Constraints:\n"
        "- Return ONLY valid indented Python statements for the body inside `def ... (self):` (NO `def` line).\n"
        "- Access signals via `self.inputs.get(name, default)` and mutate shared state via `self.globals[name] = ...`.\n"
        "- End execution paths with `return 0` (unless returning an integer status for a guard).\n"
        "- Do not import dangerous modules or block with I/O.\n"
    )

    client = genai.Client()
    interaction = client.interactions.create(
        model=model,
        input=prompt,
        response_format={
            "type": "text",
            "mime_type": "application/json",
            "schema": schema,
        },
        store=False,
    )
    if not interaction.output_text:
        raise RuntimeError("Gemini returned empty response.")
    payload = json.loads(interaction.output_text)
    body = textwrap.dedent(payload["python_body"]).strip("\n")
    ok, err = validate_python_body(body)
    if not ok:
        raise ValueError(f"Gemini generated invalid syntax: {err}")
    return body, str(payload.get("explanation", "Generated with Gemini API."))


def suggest_role_function(
    code: str,
    layer: str,
    func: str,
    hint: str = "",
    mode: str = "auto",
    xml_path: str = "",
    code_file: Path | None = None,
) -> dict[str, Any]:
    globals_dict = parse_globals_from_code(code)
    xml_p = discover_xml_path(code, code_file, xml_path)
    xml_info = parse_xml_metadata(xml_p)
    role_meta = xml_info.get("role_meta", {}).get((layer, func), {})
    description = role_meta.get("description") or role_meta.get("title") or ""
    transitions = xml_info.get("transitions", {}).get(layer, [])

    source = "heuristic"
    warning = ""
    if mode in ("auto", "heuristic") and looks_like_c_code(hint):
        body = convert_c_snippet_to_python(hint, globals_dict)
        explanation = "Converted pasted C logic / ctx->data expressions to Python."
        source = "c_convert"
    elif mode == "gemini":
        body, explanation = suggest_with_gemini(
            layer, func, globals_dict, description=description, hint=hint, transitions=transitions
        )
        source = "gemini"
    elif mode == "auto" and (os.environ.get("GEMINI_API_KEY") or os.environ.get("GOOGLE_API_KEY")):
        try:
            body, explanation = suggest_with_gemini(
                layer, func, globals_dict, description=description, hint=hint, transitions=transitions
            )
            source = "gemini"
        except Exception as exc:
            msg = str(exc)
            if "API_KEY_INVALID" in msg or "API key not valid" in msg:
                msg = "invalid API key"
            elif len(msg) > 80:
                msg = msg[:77] + "..."
            warning = f"Gemini fallback to offline ({msg})"
            body, explanation = synthesize_heuristic_body(
                layer, func, globals_dict, description=description, hint=hint
            )
    else:
        body, explanation = synthesize_heuristic_body(
            layer, func, globals_dict, description=description, hint=hint
        )

    ok, err = validate_python_body(body)
    return {
        "layer": layer,
        "func": func,
        "source": source,
        "description": description,
        "body": body,
        "explanation": explanation,
        "syntax_ok": ok,
        "syntax_error": err,
        "warning": warning,
        "xml_path": xml_info.get("xml_path", ""),
    }


def suggest_batch_stubs(code: str, xml_path: str = "", code_file: Path | None = None) -> dict[str, Any]:
    globals_dict = parse_globals_from_code(code)
    xml_p = discover_xml_path(code, code_file, xml_path)
    xml_info = parse_xml_metadata(xml_p)
    items = parse_role_functions(code, xml_info)

    suggestions: list[dict[str, Any]] = []
    for item in items:
        if item["status"] != "stub":
            continue
        res = suggest_role_function(
            code=code,
            layer=item["layer"],
            func=item["func"],
            hint="",
            mode="heuristic",
            xml_path=str(xml_p) if xml_p else "",
            code_file=code_file,
        )
        if res["syntax_ok"] and not is_stub_body(res["body"]) and "# TODO:" not in res["body"]:
            suggestions.append(res)

    return {
        "count": len(suggestions),
        "total_stubs": sum(1 for x in items if x["status"] == "stub"),
        "globals": list(globals_dict.keys()),
        "suggestions": suggestions,
    }


def batch_convert_c_sources(
    code: str,
    code_file: Path | None = None,
    xml_path: str = "",
    c_paths: list[str] | None = None,
    fallback_heuristic: bool = False,
    include_protected: bool = False,
) -> dict[str, Any]:
    """Build staged conversion candidates for all role functions with C-stub & Python protection rules."""
    scan = scan_c_role_functions(
        code=code,
        code_file=code_file,
        xml_path=xml_path,
        c_paths=c_paths,
        save_paths=False,
    )
    globals_dict = parse_globals_from_code(code)
    staged: list[dict[str, Any]] = []
    counts = {
        "total": len(scan["functions"]),
        "c_converted": 0,
        "default_checked": 0,
        "c_stub": 0,
        "missing_in_c": 0,
        "protected_existing": 0,
    }

    for fn in scan["functions"]:
        layer = fn["layer"]
        func = fn["func"]
        py_status = fn["py_status"]
        c_status = fn["c_status"]
        protected = bool(fn["protected"])
        if protected:
            counts["protected_existing"] += 1

        proposed_py = ""
        syntax_ok = False
        syntax_err = ""
        source_kind = c_status
        apply_default = False
        note = ""

        if c_status == "c_implemented":
            proposed_py = fn["candidate_python"]
            syntax_ok = bool(fn["syntax_ok"])
            syntax_err = fn["syntax_error"]
            counts["c_converted"] += 1
            if protected and not include_protected:
                source_kind = "c_protected"
                apply_default = False
                note = "Converted from C, but Python body already exists (protected by default)."
            else:
                source_kind = "c_convert"
                apply_default = syntax_ok
                note = f"Converted from {Path(fn['c_file']).name}:{fn['c_line']}" if fn.get("c_file") else "Converted from C"
        elif c_status == "c_stub":
            counts["c_stub"] += 1
            if fallback_heuristic:
                body, expl = synthesize_heuristic_body(
                    layer, func, globals_dict,
                    description=fn.get("description") or fn.get("title") or "",
                    hint="",
                )
                ok, err = validate_python_body(body)
                if ok and not is_stub_body(body) and "# TODO:" not in body:
                    proposed_py = body
                    syntax_ok = True
                    source_kind = "heuristic_for_c_stub"
                    apply_default = False
                    note = f"C stub ({fn['c_reason']}); offline heuristic candidate ready: {expl}"
                else:
                    source_kind = "c_stub_skipped"
                    note = f"C stub only ({fn['c_reason']}); no automatic draft"
            else:
                source_kind = "c_stub_skipped"
                note = f"C stub skipped ({fn['c_reason']})"
        else:
            counts["missing_in_c"] += 1
            if fallback_heuristic:
                body, expl = synthesize_heuristic_body(
                    layer, func, globals_dict,
                    description=fn.get("description") or fn.get("title") or "",
                    hint="",
                )
                ok, err = validate_python_body(body)
                if ok and not is_stub_body(body) and "# TODO:" not in body:
                    proposed_py = body
                    syntax_ok = True
                    source_kind = "heuristic_for_missing"
                    apply_default = False
                    note = f"Not found in C; offline heuristic candidate ready: {expl}"
                else:
                    source_kind = "missing_in_c"
                    note = "Not found in C sources"
            else:
                source_kind = "missing_in_c"
                note = "Not found in C sources"

        if apply_default:
            counts["default_checked"] += 1

        staged.append({
            "layer": layer,
            "func": func,
            "title": fn.get("title", ""),
            "description": fn.get("description", ""),
            "py_status": py_status,
            "c_status": c_status,
            "c_reason": fn.get("c_reason", ""),
            "c_file": fn.get("c_file", ""),
            "c_line": fn.get("c_line", 0),
            "c_body": fn.get("c_body", ""),
            "original_python": fn.get("current_body", ""),
            "proposed_python": proposed_py,
            "source_kind": source_kind,
            "syntax_ok": syntax_ok,
            "syntax_error": syntax_err,
            "protected": protected,
            "apply_default": apply_default,
            "note": note,
        })

    return {
        "xml": scan["xml"],
        "c_sources": scan["c_sources"],
        "summary": counts,
        "globals": scan["globals"],
        "items": staged,
    }


def validate_python_batch(items: list[dict[str, Any]]) -> dict[str, Any]:
    """Validate syntax of multiple proposed Python function bodies via ast.parse."""
    results: list[dict[str, Any]] = []
    all_ok = True
    for entry in items:
        layer = str(entry.get("layer", ""))
        func = str(entry.get("func", ""))
        body = str(entry.get("body", ""))
        ok, err = validate_python_body(body)
        if not ok:
            all_ok = False
        results.append({
            "layer": layer,
            "func": func,
            "syntax_ok": ok,
            "syntax_error": err,
        })
    return {"all_ok": all_ok, "results": results}


def render_temp_preview_python(items: list[dict[str, Any]], source_name: str = "") -> str:
    """Render staged conversions into a standalone temporary .py file for human inspection."""
    src_clean = (source_name or "(PowerSimBuilder Role Function Assistant)").replace("\\", "/")
    lines = [
        '"""Temporary Role Function Conversion Preview (NOT applied to *_powersim.py).',
        f"Source: {src_clean}",
        'Review or edit below, then apply checked items in PowerSimBuilder.',
        '"""',
        "",
    ]
    by_layer: dict[str, list[dict[str, Any]]] = {}
    for item in items:
        by_layer.setdefault(item.get("layer", "UnknownLayer"), []).append(item)

    for layer, grp in by_layer.items():
        safe_cls = re.sub(r"[^A-Za-z0-9_]", "_", layer) or "Layer"
        lines.append(f"class Preview_{safe_cls}:")
        for it in grp:
            fn = re.sub(r"[^A-Za-z0-9_]", "_", it.get("func", "func"))
            lines.append(
                f"    # Status: c={it.get('c_status', '')} | py={it.get('py_status', '')} "
                f"| kind={it.get('source_kind', '')} | default_apply={it.get('apply_default', False)}"
            )
            if it.get("c_file"):
                lines.append(f"    # C Source: {it['c_file']}:{it.get('c_line', 0)}")
            lines.append(f"    def {fn}(self):")
            lines.append(f"        # STABLE_USER_CODE_START:{layer}.{fn}")
            body = (it.get("proposed_python") or "").strip("\n")
            if body:
                lines.append(textwrap.indent(textwrap.dedent(body), "        "))
            else:
                lines.append(f"        return 0  # {it.get('note', 'skipped')}")
            lines.append(f"        # STABLE_USER_CODE_END:{layer}.{fn}")
            lines.append("")
        lines.append("")
    return "\n".join(lines).rstrip() + "\n"


def _parse_override_value(raw: str) -> Any:
    s = raw.strip()
    low = s.lower()
    if low == "true":
        return True
    if low == "false":
        return False
    try:
        return int(s)
    except ValueError:
        pass
    try:
        return float(s)
    except ValueError:
        return s


def parse_overrides_string(text: str) -> dict[str, Any]:
    """Parse `key=val, key2=val2` string into typed dict for quick role testing."""
    out: dict[str, Any] = {}
    if not text or not text.strip():
        return out
    for part in re.split(r"[,;\n]+", text):
        p = part.strip()
        if not p or "=" not in p:
            continue
        k, v = p.split("=", 1)
        k = k.strip()
        if k:
            out[k] = _parse_override_value(v)
    return out


def find_referenced_global_keys(body: str) -> list[str]:
    """Find string keys referenced on self.globals[...] / self.globals.get(...)."""
    keys: list[str] = []
    for pat in (
        r'self\.globals\s*\[\s*["\']([A-Za-z_][A-Za-z0-9_]*)["\']\s*\]',
        r'self\.globals\.get\s*\(\s*["\']([A-Za-z_][A-Za-z0-9_]*)["\']',
    ):
        for m in re.finditer(pat, body):
            k = m.group(1)
            if k not in keys:
                keys.append(k)
    return keys


def test_role_function_body(
    code: str,
    body: str,
    layer: str = "",
    func: str = "",
    overrides: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Execute one Role Function body in an isolated sandbox and report global diffs & warnings."""
    ok, err = validate_python_body(body)
    if not ok:
        return {
            "layer": layer,
            "func": func,
            "syntax_ok": False,
            "runtime_ok": False,
            "error": err,
            "return_value": None,
            "changed_globals": [],
            "undefined_globals": [],
        }

    base_globals = dict(parse_globals_from_code(code))
    ref_keys = find_referenced_global_keys(body)
    undefined_globals = [k for k in ref_keys if base_globals and k not in base_globals]

    run_globals = dict(base_globals)
    run_inputs = dict(base_globals)
    for k, v in (overrides or {}).items():
        run_globals[k] = v
        run_inputs[k] = v

    before = dict(run_globals)

    class _SandboxController:
        def __init__(self, g: dict[str, Any], inp: dict[str, Any]) -> None:
            self.globals = g
            self.inputs = inp
            self.outputs: dict[str, Any] = {}
            self.current_state = ""

        def emit_event(self, *_a: Any, **_kw: Any) -> None:
            return None

    ctrl = _SandboxController(run_globals, run_inputs)
    clean = textwrap.dedent(body).strip("\n")
    wrapped = "def _sandbox_role_fn(self):\n" + textwrap.indent(clean, "    ") + "\n"
    ns: dict[str, Any] = {}
    try:
        exec(compile(wrapped, "<role_sandbox>", "exec"), ns, ns)
        ret = ns["_sandbox_role_fn"](ctrl)
    except Exception as exc:
        return {
            "layer": layer,
            "func": func,
            "syntax_ok": True,
            "runtime_ok": False,
            "error": f"{type(exc).__name__}: {exc}",
            "return_value": None,
            "changed_globals": [],
            "undefined_globals": undefined_globals,
        }

    changed: list[dict[str, Any]] = []
    all_keys = sorted(set(before.keys()) | set(ctrl.globals.keys()))
    for k in all_keys:
        bval = before.get(k, "<unset>")
        aval = ctrl.globals.get(k, "<unset>")
        if bval != aval:
            changed.append({"name": k, "before": bval, "after": aval})

    return {
        "layer": layer,
        "func": func,
        "syntax_ok": True,
        "runtime_ok": True,
        "error": "",
        "return_value": ret,
        "changed_globals": changed,
        "undefined_globals": undefined_globals,
    }


def export_role_pack(code: str, xml_path: str = "", code_file: Path | None = None) -> dict[str, Any]:
    """Export all implemented role function bodies to a portable psbrole/v1 dict."""
    xml_p = discover_xml_path(code, code_file, xml_path)
    xml_info = parse_xml_metadata(xml_p)
    items = parse_role_functions(code, xml_info)
    exported: list[dict[str, Any]] = []
    for it in items:
        if it["status"] != "implemented":
            continue
        exported.append({
            "layer": it["layer"],
            "func": it["func"],
            "title": it.get("title", ""),
            "description": it.get("description", ""),
            "body": it["current_body"],
        })
    return {
        "format": "psbrole/v1",
        "exported_count": len(exported),
        "total_functions": len(items),
        "xml_path": xml_info.get("xml_path", "").replace("\\", "/"),
        "functions": exported,
    }


def stage_import_role_pack(
    code: str,
    pack_data: dict[str, Any],
    xml_path: str = "",
    code_file: Path | None = None,
    include_protected: bool = False,
) -> dict[str, Any]:
    """Match a psbrole/v1 pack against the current controller file and stage for Temp Window."""
    xml_p = discover_xml_path(code, code_file, xml_path)
    xml_info = parse_xml_metadata(xml_p)
    current_items = parse_role_functions(code, xml_info)
    cur_map = {(x["layer"], x["func"]): x for x in current_items}

    staged: list[dict[str, Any]] = []
    counts = {"total": 0, "ready": 0, "protected": 0, "unmatched": 0, "default_checked": 0}
    for entry in (pack_data.get("functions") or []):
        layer = str(entry.get("layer", ""))
        func = str(entry.get("func", ""))
        body = str(entry.get("body", "")).strip("\n")
        if not layer or not func or not body:
            continue
        counts["total"] += 1
        cur = cur_map.get((layer, func))
        ok, err = validate_python_body(body)
        if cur is None:
            counts["unmatched"] += 1
            staged.append({
                "layer": layer,
                "func": func,
                "py_status": "missing",
                "c_status": "missing_in_c",
                "c_reason": "Role Pack item not present in target controller",
                "c_file": "",
                "c_line": 0,
                "c_body": "",
                "original_python": "",
                "proposed_python": body,
                "source_kind": "role_pack",
                "syntax_ok": ok,
                "syntax_error": err,
                "protected": False,
                "apply_default": False,
                "note": "Not declared in target *_powersim.py",
            })
            continue

        protected = cur["status"] == "implemented"
        apply_default = ok and (not protected or include_protected)
        if protected:
            counts["protected"] += 1
        else:
            counts["ready"] += 1
        if apply_default:
            counts["default_checked"] += 1

        staged.append({
            "layer": layer,
            "func": func,
            "py_status": cur["status"],
            "c_status": "c_implemented",
            "c_reason": "Imported from .psbrole.json pack",
            "c_file": "role_pack.psbrole.json",
            "c_line": 0,
            "c_body": "",
            "original_python": cur["current_body"],
            "proposed_python": body,
            "source_kind": "role_pack" if not protected else "c_protected",
            "syntax_ok": ok,
            "syntax_error": err,
            "protected": protected,
            "apply_default": apply_default,
            "note": "Protected (already implemented in editor)" if protected else "Ready from .psbrole.json pack",
        })

    return {"summary": counts, "items": staged}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--code-file", default="", help="Path to *_powersim.py")
    ap.add_argument("--code-path", default="", help="Original disk path hint when reading --code-stdin")
    ap.add_argument("--code-stdin", action="store_true", help="Read Python code from stdin")
    ap.add_argument("--xml", default="", help="Optional companion StaTable XML path")
    ap.add_argument("--c-dir", action="append", default=[], help="C source directory (repeatable)")
    ap.add_argument("--c-file", action="append", default=[], help="C/H source file (repeatable)")
    ap.add_argument("--save-paths", action="store_true", help="Persist located XML/C paths to .psbrole_paths.json")
    ap.add_argument("--list", action="store_true", help="List role functions and globals as JSON")
    ap.add_argument("--scan-c", action="store_true", help="Resolve XML/C sources and classify C role functions")
    ap.add_argument("--batch-convert-c", action="store_true", help="Convert C implementations to staged Python JSON")
    ap.add_argument("--fallback-heuristic", action="store_true", help="Include heuristic drafts for C stubs/missing items")
    ap.add_argument("--include-protected", action="store_true", help="Allow default apply even if Python body already exists")
    ap.add_argument("--write-temp", default="", help="Optional output path for standalone temp .py review script")
    ap.add_argument("--validate-batch", action="store_true", help="Validate JSON array of {layer, func, body} from stdin")
    ap.add_argument("--test-func", action="store_true", help="Run single role function body in sandbox")
    ap.add_argument("--body-file", default="", help="UTF-8 file containing body for --test-func")
    ap.add_argument("--overrides", default="", help="key=val overrides for --test-func")
    ap.add_argument("--export-pack", default="", help="Export implemented role bodies to .psbrole.json file (or '-' for stdout)")
    ap.add_argument("--import-pack", default="", help="Stage a .psbrole.json pack against current controller")
    ap.add_argument("--suggest", action="store_true", help="Generate draft body for one role function")
    ap.add_argument("--suggest-batch", action="store_true", help="Generate safe drafts for all domain-recognized stubs")
    ap.add_argument("--layer", default="", help="Target layer name")
    ap.add_argument("--func", default="", help="Target function name (e.g. F_SetTopHeaterDuty)")
    ap.add_argument("--hint", default="", help="User requirement, threshold, or C snippet")
    ap.add_argument("--hint-file", default="", help="Read hint text from UTF-8 file")
    ap.add_argument("--mode", default="auto", choices=["auto", "heuristic", "gemini"])
    args = ap.parse_args()

    if args.validate_batch:
        try:
            raw = sys.stdin.read()
            items = json.loads(raw) if raw.strip() else []
            if isinstance(items, dict) and "items" in items:
                items = items["items"]
            print(json.dumps(validate_python_batch(items), indent=2, ensure_ascii=False))
            return 0
        except Exception as exc:
            print(f"[ERROR] {exc}", file=sys.stderr)
            return 1

    code_file = Path(args.code_file).resolve() if args.code_file else (
        Path(args.code_path) if args.code_path else None
    )
    if args.code_stdin:
        code = sys.stdin.read()
    elif code_file and code_file.is_file():
        code = code_file.read_text(encoding="utf-8")
    else:
        print("[ERROR] Provide --code-file or --code-stdin", file=sys.stderr)
        return 2

    hint = args.hint
    if args.hint_file:
        hint = Path(args.hint_file).read_text(encoding="utf-8")

    c_inputs = [p for p in (list(args.c_dir or []) + list(args.c_file or [])) if p]

    try:
        if args.test_func:
            body_text = Path(args.body_file).read_text(encoding="utf-8") if args.body_file else hint
            ov = parse_overrides_string(args.overrides)
            payload = test_role_function_body(
                code=code,
                body=body_text,
                layer=args.layer,
                func=args.func,
                overrides=ov,
            )
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        if args.export_pack:
            pack = export_role_pack(code, xml_path=args.xml, code_file=code_file)
            if args.export_pack != "-":
                out_p = Path(args.export_pack)
                out_p.parent.mkdir(parents=True, exist_ok=True)
                out_p.write_text(json.dumps(pack, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
            print(json.dumps(pack, indent=2, ensure_ascii=False))
            return 0

        if args.import_pack:
            pack_data = json.loads(Path(args.import_pack).read_text(encoding="utf-8"))
            staged = stage_import_role_pack(
                code=code,
                pack_data=pack_data,
                xml_path=args.xml,
                code_file=code_file,
                include_protected=args.include_protected,
            )
            print(json.dumps(staged, indent=2, ensure_ascii=False))
            return 0

        if args.batch_convert_c:
            payload = batch_convert_c_sources(
                code=code,
                code_file=code_file,
                xml_path=args.xml,
                c_paths=c_inputs or None,
                fallback_heuristic=args.fallback_heuristic,
                include_protected=args.include_protected,
            )
            if args.write_temp:
                temp_path = Path(args.write_temp)
                temp_path.parent.mkdir(parents=True, exist_ok=True)
                temp_text = render_temp_preview_python(
                    payload["items"],
                    source_name=str(code_file) if code_file else "",
                )
                temp_path.write_text(temp_text, encoding="utf-8")
                payload["temp_file"] = str(temp_path)
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        if args.scan_c:
            payload = scan_c_role_functions(
                code=code,
                code_file=code_file,
                xml_path=args.xml,
                c_paths=c_inputs or None,
                save_paths=args.save_paths,
            )
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        if args.list:
            xml_res = discover_xml_path_info(code, code_file, args.xml)
            xml_p = Path(xml_res["resolved_path"]) if xml_res.get("resolved_path") else None
            if args.save_paths and code_file is not None and xml_res.get("resolved_path"):
                save_resolved_paths(code_file, xml_path=xml_res["resolved_path"])
            xml_info = parse_xml_metadata(xml_p)
            items = parse_role_functions(code, xml_info)
            payload = {
                "xml_path": xml_info.get("xml_path", ""),
                "xml_status": xml_res.get("status", "missing"),
                "xml_expected_path": xml_res.get("expected_path", ""),
                "xml_resolved_path": xml_res.get("resolved_path", ""),
                "var_meta": xml_info.get("var_meta", {}),
                "globals": list(parse_globals_from_code(code).keys()),
                "functions": items,
            }
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        if args.suggest_batch:
            payload = suggest_batch_stubs(code, xml_path=args.xml, code_file=code_file)
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        if args.suggest:
            if not args.layer or not args.func:
                print("[ERROR] --suggest requires --layer and --func", file=sys.stderr)
                return 2
            payload = suggest_role_function(
                code=code,
                layer=args.layer,
                func=args.func,
                hint=hint,
                mode=args.mode,
                xml_path=args.xml,
                code_file=code_file,
            )
            print(json.dumps(payload, indent=2, ensure_ascii=False))
            return 0

        ap.print_help()
        return 1
    except Exception as exc:
        print(f"[ERROR] {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
