#!/usr/bin/env python3
r"""
PowerSimBuilder Subsystem Packaging Tool (v2.1)

Packages a user_components/<Name>/ subsystem into a portable, shareable
.psbsubsystem or .zip archive containing:
  - manifest.json (vendor, license, tags, ip_mode, SHA-256 checksums, safety scan)
  - subsystem.py
  - subsystem.yaml (if present)
  - source_project.psbproj / demo_main.py (when include_source=True)
  - port_map.json (if present)
  - model.yaml
  - README.md
  - controllers/<file>_powersim.py (bundled ControllerBox runtime modules)
  - dependencies/<Dep>/... (transitive child subsystems)

Usage:
  python tools/package_subsystem.py OvenController
  python tools/package_subsystem.py OvenController --output dist/Oven.zip --vendor "ACME" --license MIT
  python tools/package_subsystem.py dist/Oven.zip --inspect --json
  python tools/package_subsystem.py dist/Oven.zip --import --overwrite
"""
from __future__ import annotations

import argparse
import ast
import hashlib
import json
import re
import sys
import zipfile
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

USER_COMPONENTS = Path("user_components")
DEFAULT_OUT = Path("dist")
SCHEMA_VERSION = 2

RISKY_IMPORT_MODULES: dict[str, str] = {
    "subprocess": "Spawns external OS processes",
    "socket": "Opens raw network sockets",
    "http": "Performs HTTP network requests",
    "urllib": "Performs URL/network requests",
    "requests": "Performs HTTP network requests",
    "ftplib": "Connects to FTP servers",
    "smtplib": "Sends network email",
    "telnetlib": "Opens telnet network connections",
    "ctypes": "Calls native shared libraries / memory APIs",
    "webbrowser": "Launches external browser processes",
    "winreg": "Modifies or reads Windows Registry",
    "pickle": "Deserializes arbitrary Python objects",
    "marshal": "Deserializes Python bytecode",
}

RISKY_CALL_NAMES: dict[str, str] = {
    "eval": "Evaluates arbitrary Python expressions",
    "exec": "Executes arbitrary Python code",
    "__import__": "Dynamically imports arbitrary modules",
    "compile": "Compiles dynamic code objects",
    "os.system": "Executes OS shell commands",
    "os.popen": "Executes OS shell commands",
    "os.spawnl": "Spawns OS process",
    "os.spawnv": "Spawns OS process",
    "os.execl": "Replaces current process",
    "os.execv": "Replaces current process",
    "shutil.rmtree": "Recursively deletes directories",
}


@dataclass
class SubsystemInfo:
    name: str = ""
    class_name: str = ""
    version: str = "1.0.0"
    description: str = ""
    vendor: str = ""
    license: str = ""
    homepage: str = ""
    tags: list[str] = field(default_factory=list)
    min_app_version: str = ""
    ip_mode: str = "open"
    input_ports: list[str] = field(default_factory=list)
    output_ports: list[str] = field(default_factory=list)
    internal_components: list[dict[str, str]] = field(default_factory=list)
    parameters: dict[str, str] = field(default_factory=dict)
    dependencies: list[str] = field(default_factory=list)
    bundled_controllers: list[str] = field(default_factory=list)


def _unquote(s: str) -> str:
    s = s.strip()
    if len(s) >= 2 and s[0] == '"' and s[-1] == '"':
        try:
            v = json.loads(s)
            if isinstance(v, str):
                return v
        except Exception:
            return s[1:-1].replace('\\"', '"')
    if len(s) >= 2 and s[0] == "'" and s[-1] == "'":
        return s[1:-1].replace("''", "'")
    return s


def _parse_yaml_scalars(yaml_text: str) -> tuple[dict[str, str], list[str]]:
    scalars: dict[str, str] = {}
    deps: list[str] = []
    in_deps = False
    for raw in yaml_text.splitlines():
        line = raw.rstrip()
        if not line.startswith(" ") and not line.startswith("\t"):
            in_deps = line.strip() == "dependencies:"
            if ":" in line and not line.strip().endswith(":"):
                k, v = line.split(":", 1)
                scalars[k.strip()] = _unquote(v)
            continue
        if in_deps and line.strip().startswith("- "):
            dep = _unquote(line.strip()[2:])
            if dep and dep not in deps:
                deps.append(dep)
    return scalars, deps


def _extract_ports_from_source(src: str) -> tuple[list[str], list[str]]:
    """Extract input and output port names from both dict literals and subscript assignments."""
    ports_in: list[str] = []
    ports_out: list[str] = []

    def _add(target: list[str], key: str) -> None:
        if key and key not in target:
            target.append(key)

    try:
        tree = ast.parse(src)
        for node in ast.walk(tree):
            if isinstance(node, ast.Assign):
                for tgt in node.targets:
                    if (
                        isinstance(tgt, ast.Attribute)
                        and isinstance(tgt.value, ast.Name)
                        and tgt.value.id == "self"
                        and tgt.attr in ("inputs", "outputs")
                        and isinstance(node.value, ast.Dict)
                    ):
                        dest = ports_in if tgt.attr == "inputs" else ports_out
                        for k in node.value.keys:
                            if isinstance(k, ast.Constant) and isinstance(k.value, str):
                                _add(dest, k.value)
                    elif (
                        isinstance(tgt, ast.Subscript)
                        and isinstance(tgt.value, ast.Attribute)
                        and isinstance(tgt.value.value, ast.Name)
                        and tgt.value.value.id == "self"
                        and tgt.value.attr in ("inputs", "outputs")
                        and isinstance(tgt.slice, ast.Constant)
                        and isinstance(tgt.slice.value, str)
                    ):
                        dest = ports_in if tgt.value.attr == "inputs" else ports_out
                        _add(dest, tgt.slice.value)
    except SyntaxError:
        pass

    for match in re.finditer(r'self\.inputs\[(["\'])([^"\']+)\1\]\s*=\s*0\.0', src):
        _add(ports_in, match.group(2))
    for match in re.finditer(r'self\.outputs\[(["\'])([^"\']+)\1\]\s*=\s*0\.0', src):
        _add(ports_out, match.group(2))
    return ports_in, ports_out


def extract_subsystem_info(subsystem_py: Path) -> SubsystemInfo:
    """Parse subsystem.py, subsystem.yaml, and manifest.json (if present) for metadata."""
    src = subsystem_py.read_text(encoding="utf-8")
    info = SubsystemInfo()

    m = re.search(r"class\s+(\w+)\s*\(\s*Component\s*\)", src)
    if m:
        info.class_name = m.group(1)
        info.name = info.class_name
    else:
        info.name = subsystem_py.parent.name
        info.class_name = info.name

    info.input_ports, info.output_ports = _extract_ports_from_source(src)

    for match in re.finditer(r"self\._(\w+)\s*=\s*(\w+)\s*\(", src):
        info.internal_components.append({"var": match.group(1), "type": match.group(2)})

    for match in re.finditer(
        r"self\._(\w+)\.parameters\[[\"']([^\"']+)[\"']\]\s*=\s*([^\n]+)", src
    ):
        comp_var, param_name, value = match.groups()
        info.parameters[f"{comp_var}.{param_name}"] = value.strip()

    for match in re.finditer(r"from\s+user_components\.(\w+)\.subsystem\s+import", src):
        dep = match.group(1)
        if dep not in info.dependencies:
            info.dependencies.append(dep)

    yaml_path = subsystem_py.parent / "subsystem.yaml"
    if yaml_path.is_file():
        scalars, deps = _parse_yaml_scalars(yaml_path.read_text(encoding="utf-8-sig"))
        if scalars.get("version"):
            info.version = scalars["version"]
        if scalars.get("description"):
            info.description = scalars["description"]
        if scalars.get("vendor"):
            info.vendor = scalars["vendor"]
        if scalars.get("license"):
            info.license = scalars["license"]
        if scalars.get("homepage"):
            info.homepage = scalars["homepage"]
        for dep in deps:
            if dep not in info.dependencies:
                info.dependencies.append(dep)

    manifest_path = subsystem_py.parent / "manifest.json"
    if manifest_path.is_file():
        try:
            man = json.loads(manifest_path.read_text(encoding="utf-8-sig"))
            if isinstance(man, dict):
                info.vendor = str(man.get("vendor") or info.vendor or "")
                info.license = str(man.get("license") or info.license or "")
                info.homepage = str(man.get("homepage") or info.homepage or "")
                info.min_app_version = str(
                    man.get("min_app_version") or info.min_app_version or ""
                )
                if isinstance(man.get("tags"), list) and not info.tags:
                    info.tags = [str(t) for t in man["tags"] if str(t).strip()]
        except Exception:
            pass

    return info


def scan_python_ast_safety(source: str, rel_path: str) -> list[dict[str, Any]]:
    """Static AST check highlighting risky OS/network/dynamic execution calls in packages."""
    warnings: list[dict[str, Any]] = []
    try:
        tree = ast.parse(source)
    except SyntaxError as ex:
        warnings.append(
            {
                "file": rel_path,
                "line": int(ex.lineno or 1),
                "symbol": "SyntaxError",
                "reason": str(ex.msg or "Unable to parse Python source"),
            }
        )
        return warnings

    for node in ast.walk(tree):
        if isinstance(node, ast.Import):
            for alias in node.names:
                top = alias.name.split(".")[0]
                if top in RISKY_IMPORT_MODULES:
                    warnings.append(
                        {
                            "file": rel_path,
                            "line": int(getattr(node, "lineno", 1)),
                            "symbol": alias.name,
                            "reason": RISKY_IMPORT_MODULES[top],
                        }
                    )
        elif isinstance(node, ast.ImportFrom):
            mod = (node.module or "").split(".")[0]
            if mod in RISKY_IMPORT_MODULES:
                warnings.append(
                    {
                        "file": rel_path,
                        "line": int(getattr(node, "lineno", 1)),
                        "symbol": node.module or mod,
                        "reason": RISKY_IMPORT_MODULES[mod],
                    }
                )
        elif isinstance(node, ast.Call):
            target_name = ""
            if isinstance(node.func, ast.Name):
                target_name = node.func.id
            elif isinstance(node.func, ast.Attribute) and isinstance(
                node.func.value, ast.Name
            ):
                target_name = f"{node.func.value.id}.{node.func.attr}"
            if target_name in RISKY_CALL_NAMES:
                warnings.append(
                    {
                        "file": rel_path,
                        "line": int(getattr(node, "lineno", 1)),
                        "symbol": target_name,
                        "reason": RISKY_CALL_NAMES[target_name],
                    }
                )

    return warnings


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _quote_yaml(s: str) -> str:
    if not s:
        return '""'
    if any(c in s for c in ' :#{}[],&*!|>\'"%@`\n\r'):
        return json.dumps(s, ensure_ascii=False)
    return s


def generate_model_yaml(info: SubsystemInfo) -> str:
    desc = info.description or f"Auto-generated subsystem ({info.class_name})"
    lines = [
        f"name: {_quote_yaml(info.name)}",
        f"version: {_quote_yaml(info.version)}",
        "type: Subsystem",
        "category: Subsystem",
        f"description: {_quote_yaml(desc)}",
    ]
    if info.vendor:
        lines.append(f"vendor: {_quote_yaml(info.vendor)}")
    if info.license:
        lines.append(f"license: {_quote_yaml(info.license)}")
    if info.homepage:
        lines.append(f"homepage: {_quote_yaml(info.homepage)}")
    lines.append("interface:")

    if info.input_ports:
        lines.append("  inputs:")
        for p in info.input_ports:
            lines.append(f"    - {_quote_yaml(p)}")
    else:
        lines.append("  inputs: []")

    if info.output_ports:
        lines.append("  outputs:")
        for p in info.output_ports:
            lines.append(f"    - {_quote_yaml(p)}")
    else:
        lines.append("  outputs: []")

    if info.internal_components:
        lines.append("internal_components:")
        for c in info.internal_components:
            lines.append(f"  - var: {_quote_yaml(c['var'])}")
            lines.append(f"    type: {_quote_yaml(c['type'])}")

    if info.dependencies:
        lines.append("dependencies:")
        for d in info.dependencies:
            lines.append(f"  - {_quote_yaml(d)}")

    if info.bundled_controllers:
        lines.append("bundled_controllers:")
        for bc in info.bundled_controllers:
            lines.append(f"  - {_quote_yaml(bc)}")

    if info.parameters:
        lines.append("parameters:")
        for k, v in info.parameters.items():
            lines.append(f"  {_quote_yaml(k)}: {v}")

    return "\n".join(lines) + "\n"


def generate_readme(info: SubsystemInfo) -> str:
    lines = [
        f"# {info.name} (v{info.version})",
        "",
        info.description or "Auto-generated subsystem from PowerSimBuilder.",
        "",
    ]
    if info.vendor or info.license or info.homepage:
        lines.append("## Package Metadata")
        if info.vendor:
            lines.append(f"- Vendor / Author: {info.vendor}")
        if info.license:
            lines.append(f"- License: {info.license}")
        if info.homepage:
            lines.append(f"- Homepage: {info.homepage}")
        lines.append(f"- IP Mode: {info.ip_mode}")
        lines.append("")

    lines.extend(
        [
            f"## Boundary Ports ({len(info.input_ports)} in / {len(info.output_ports)} out)",
            "",
        ]
    )
    if info.input_ports:
        lines.append("### Inputs")
        for p in info.input_ports:
            lines.append(f"- `{p}`")
        lines.append("")
    if info.output_ports:
        lines.append("### Outputs")
        for p in info.output_ports:
            lines.append(f"- `{p}`")
        lines.append("")
    if info.dependencies:
        lines.append("## Child Subsystem Dependencies")
        for d in info.dependencies:
            lines.append(f"- `{d}`")
        lines.append("")
    if info.bundled_controllers:
        lines.append("## Bundled Controller Modules")
        for c in info.bundled_controllers:
            lines.append(f"- `controllers/{c}`")
        lines.append("")
    if info.internal_components:
        lines.append("## Internal Components")
        for c in info.internal_components:
            lines.append(f"- `{c['type']}` (var: `self._{c['var']}`)")
        lines.append("")
    if info.parameters:
        lines.append("## Parameters")
        for k, v in info.parameters.items():
            lines.append(f"- `{k}` = `{v}`")

    return "\n".join(lines) + "\n"


def _collect_transitive_deps(
    root_name: str, direct_deps: list[str], uc_root: Path
) -> list[str]:
    ordered: list[str] = []
    visited: set[str] = {root_name}
    stack = list(direct_deps)
    while stack:
        dep = stack.pop(0)
        if dep in visited:
            continue
        visited.add(dep)
        dep_py = uc_root / dep / "subsystem.py"
        if dep_py.is_file():
            ordered.append(dep)
            dep_info = extract_subsystem_info(dep_py)
            for sub_dep in dep_info.dependencies:
                if sub_dep not in visited:
                    stack.append(sub_dep)
    return ordered


def _collect_controller_modules(
    sub_dirs: list[Path], uc_root: Path
) -> dict[str, Path]:
    """Locate referenced ControllerBox generated *_powersim.py modules to bundle."""
    found: dict[str, Path] = {}
    gen_pattern = re.compile(
        r'parameters\[["\']generated_path["\']\]\s*=\s*(["\'])([^"\']*)\1'
    )
    for sdir in sub_dirs:
        py_path = sdir / "subsystem.py"
        if not py_path.is_file():
            continue
        src = py_path.read_text(encoding="utf-8", errors="replace")
        for match in gen_pattern.finditer(src):
            raw_val = match.group(2).strip()
            if not raw_val:
                continue
            raw_path = Path(raw_val)
            fname = raw_path.name
            if not fname or not fname.endswith(".py") or fname in found:
                continue
            candidates = [
                sdir / "controllers" / fname,
                sdir / fname,
                raw_path,
                uc_root.parent / "generated" / fname,
                Path.cwd() / "generated" / fname,
            ]
            for cand in candidates:
                try:
                    if cand.is_file():
                        found[fname] = cand.resolve()
                        break
                except OSError:
                    pass
    return found


def _make_package_id(vendor: str, name: str) -> str:
    clean_name = re.sub(r"[^a-zA-Z0-9_.-]+", "_", name).strip("_") or "subsystem"
    if vendor:
        clean_vendor = (
            re.sub(r"[^a-zA-Z0-9_.-]+", "_", vendor.lower()).strip("_") or "vendor"
        )
        return f"{clean_vendor}.{clean_name}"
    return clean_name


def _rewrite_packaged_controller_paths(src: str, bundled_names: set[str]) -> str:
    if not bundled_names:
        return src
    gen_pattern = re.compile(
        r'(parameters\[["\']generated_path["\']\]\s*=\s*)(["\'])([^"\']*)\2'
    )

    def _repl(match: re.Match[str]) -> str:
        prefix, quote, raw_val = match.groups()
        fname = Path(raw_val).name if raw_val else ""
        if fname in bundled_names:
            return f"{prefix}{quote}controllers/{fname}{quote}"
        return match.group(0)

    return gen_pattern.sub(_repl, src)


def export_package(
    name: str,
    output_dir: Path,
    user_components_dir: Path = USER_COMPONENTS,
    include_deps: bool = True,
    output_file: Path | None = None,
    *,
    include_source: bool = True,
    vendor: str = "",
    pkg_license: str = "",
    homepage: str = "",
    tags: list[str] | None = None,
    min_app_version: str = "",
) -> Path:
    uc_root = Path(user_components_dir)
    src_dir = uc_root / name
    subsystem_py = src_dir / "subsystem.py"
    if not subsystem_py.is_file():
        raise FileNotFoundError(f"subsystem.py not found in {src_dir}")

    info = extract_subsystem_info(subsystem_py)
    if vendor.strip():
        info.vendor = vendor.strip()
    if pkg_license.strip():
        info.license = pkg_license.strip()
    if homepage.strip():
        info.homepage = homepage.strip()
    if tags is not None:
        cleaned = [t.strip() for t in tags if t and t.strip()]
        if cleaned:
            info.tags = cleaned
    if min_app_version.strip():
        info.min_app_version = min_app_version.strip()
    info.ip_mode = "open" if include_source else "runtime_only"

    if output_file is not None:
        target = Path(output_file)
        target.parent.mkdir(parents=True, exist_ok=True)
    else:
        output_dir.mkdir(parents=True, exist_ok=True)
        target = output_dir / f"{name}.psbsubsystem"

    bundled_deps = (
        _collect_transitive_deps(name, info.dependencies, uc_root)
        if include_deps
        else []
    )
    all_sub_dirs = [src_dir] + [uc_root / dep for dep in bundled_deps]
    controllers = _collect_controller_modules(all_sub_dirs, uc_root)
    info.bundled_controllers = sorted(controllers.keys())
    bundled_ctrl_set = set(info.bundled_controllers)

    entries: dict[str, bytes] = {}
    base_files = ("subsystem.py", "subsystem.yaml", "port_map.json")
    source_files = ("source_project.psbproj", "demo_main.py") if include_source else ()

    for fname in (*base_files, *source_files):
        fpath = src_dir / fname
        if fpath.is_file():
            raw = fpath.read_bytes()
            if fname == "subsystem.py" and bundled_ctrl_set:
                text = _rewrite_packaged_controller_paths(
                    raw.decode("utf-8", errors="replace"), bundled_ctrl_set
                )
                raw = text.encode("utf-8")
            entries[fname] = raw

    for dep in bundled_deps:
        dep_dir = uc_root / dep
        for fname in (*base_files, *source_files):
            fpath = dep_dir / fname
            if fpath.is_file():
                raw = fpath.read_bytes()
                if fname == "subsystem.py" and bundled_ctrl_set:
                    text = _rewrite_packaged_controller_paths(
                        raw.decode("utf-8", errors="replace"), bundled_ctrl_set
                    )
                    raw = text.encode("utf-8")
                entries[f"dependencies/{dep}/{fname}"] = raw

    for ctrl_name, ctrl_path in sorted(controllers.items()):
        entries[f"controllers/{ctrl_name}"] = ctrl_path.read_bytes()

    entries["model.yaml"] = generate_model_yaml(info).encode("utf-8")
    entries["README.md"] = generate_readme(info).encode("utf-8")

    all_safety_warnings: list[dict[str, Any]] = []
    for rel_path, content in sorted(entries.items()):
        if rel_path.endswith(".py"):
            py_text = content.decode("utf-8", errors="replace")
            all_safety_warnings.extend(scan_python_ast_safety(py_text, rel_path))

    checksums = {rel_path: _sha256_bytes(data) for rel_path, data in sorted(entries.items())}
    manifest = {
        "schema_version": SCHEMA_VERSION,
        "package_id": _make_package_id(info.vendor, info.name),
        "name": info.name,
        "class_name": info.class_name or info.name,
        "version": info.version or "1.0.0",
        "description": info.description,
        "vendor": info.vendor,
        "license": info.license,
        "homepage": info.homepage,
        "tags": info.tags,
        "min_app_version": info.min_app_version,
        "ip_mode": info.ip_mode,
        "dependencies": bundled_deps,
        "bundled_controllers": info.bundled_controllers,
        "inputs": info.input_ports,
        "outputs": info.output_ports,
        "parameters": info.parameters,
        "safety_scan": {
            "level": "caution" if all_safety_warnings else "clean",
            "warning_count": len(all_safety_warnings),
            "warnings": all_safety_warnings,
        },
        "files": checksums,
        "created_at_utc": datetime.now(timezone.utc).isoformat().replace("+00:00", "Z"),
    }
    entries["manifest.json"] = json.dumps(manifest, indent=2, ensure_ascii=False).encode(
        "utf-8"
    )

    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zf:
        for rel_path, data in sorted(entries.items()):
            zf.writestr(rel_path, data)

    print(f"[OK] Exported: {target}")
    print(f"     class        : {info.class_name} (v{info.version})")
    print(f"     vendor       : {info.vendor or '(unspecified)'}")
    print(f"     ip_mode      : {info.ip_mode}")
    print(f"     inputs       : {len(info.input_ports)}")
    print(f"     outputs      : {len(info.output_ports)}")
    print(f"     dependencies : {bundled_deps}")
    print(f"     controllers  : {info.bundled_controllers}")
    return target


def _is_safe_zip_entry(entry: str) -> bool:
    if not entry or entry.startswith("/") or entry.startswith("\\"):
        return False
    norm = entry.replace("\\", "/")
    parts = [p for p in norm.split("/") if p]
    if not parts:
        return False
    if ".." in parts:
        return False
    if ":" in parts[0]:
        return False
    return True


def inspect_package(package_path: Path) -> dict[str, Any]:
    """Inspect .psbsubsystem / .zip without writing to disk; verify checksums & Python AST safety."""
    if not package_path.is_file():
        raise FileNotFoundError(f"Not found: {package_path}")

    with zipfile.ZipFile(package_path, "r") as zf:
        names = [n for n in zf.namelist() if not n.endswith("/")]
        unsafe = [n for n in names if not _is_safe_zip_entry(n)]
        if unsafe:
            raise ValueError(f"Unsafe archive entry path(s): {unsafe}")
        if "subsystem.py" not in names:
            raise ValueError("Invalid package: subsystem.py not found")

        py_src = zf.read("subsystem.py").decode("utf-8", errors="replace")
        m_cls = re.search(r"class\s+(\w+)\s*\(\s*Component\s*\)", py_src)
        cls_name = m_cls.group(1) if m_cls else package_path.stem

        yaml_scalars: dict[str, str] = {}
        yaml_deps: list[str] = []
        if "subsystem.yaml" in names:
            yaml_scalars, yaml_deps = _parse_yaml_scalars(
                zf.read("subsystem.yaml").decode("utf-8-sig", errors="replace")
            )
        model_scalars: dict[str, str] = {}
        if "model.yaml" in names:
            model_scalars, model_deps = _parse_yaml_scalars(
                zf.read("model.yaml").decode("utf-8-sig", errors="replace")
            )
            for d in model_deps:
                if d not in yaml_deps:
                    yaml_deps.append(d)

        manifest: dict[str, Any] = {}
        checksum_status = "legacy_no_manifest"
        mismatched_files: list[str] = []
        if "manifest.json" in names:
            try:
                manifest = json.loads(zf.read("manifest.json").decode("utf-8-sig"))
                if not isinstance(manifest, dict):
                    manifest = {}
            except Exception:
                manifest = {}

        declared_files = manifest.get("files") if isinstance(manifest, dict) else None
        if isinstance(declared_files, dict) and declared_files:
            all_ok = True
            for rel_path, expected_hex in declared_files.items():
                if rel_path not in names:
                    mismatched_files.append(f"{rel_path} (missing)")
                    all_ok = False
                    continue
                actual_hex = _sha256_bytes(zf.read(rel_path))
                if str(expected_hex).lower() != actual_hex.lower():
                    mismatched_files.append(rel_path)
                    all_ok = False
            checksum_status = "verified" if all_ok else "mismatch"

        ports_in, ports_out = _extract_ports_from_source(py_src)

        safety_warnings: list[dict[str, Any]] = []
        for n in sorted(names):
            if n.endswith(".py"):
                code = zf.read(n).decode("utf-8", errors="replace")
                safety_warnings.extend(scan_python_ast_safety(code, n))

        readme_text = (
            zf.read("README.md").decode("utf-8", errors="replace")
            if "README.md" in names
            else ""
        )
        deps_in_zip = sorted(
            {
                n.split("/", 2)[1]
                for n in names
                if n.startswith("dependencies/") and len(n.split("/")) >= 3
            }
        )
        for d in yaml_deps:
            if d not in deps_in_zip:
                deps_in_zip.append(d)

        ctrls_in_zip = sorted(
            n.split("/", 1)[1] for n in names if n.startswith("controllers/")
        )

        has_source_project = "source_project.psbproj" in names
        name = str(manifest.get("name") or cls_name)
        version = str(
            manifest.get("version")
            or yaml_scalars.get("version")
            or model_scalars.get("version")
            or "1.0.0"
        )
        description = str(
            manifest.get("description")
            or yaml_scalars.get("description")
            or model_scalars.get("description")
            or ""
        )
        vendor = str(
            manifest.get("vendor")
            or yaml_scalars.get("vendor")
            or model_scalars.get("vendor")
            or ""
        )
        pkg_license = str(
            manifest.get("license")
            or yaml_scalars.get("license")
            or model_scalars.get("license")
            or ""
        )
        homepage = str(
            manifest.get("homepage")
            or yaml_scalars.get("homepage")
            or model_scalars.get("homepage")
            or ""
        )
        ip_mode = str(
            manifest.get("ip_mode") or ("open" if has_source_project else "runtime_only")
        )
        tags = manifest.get("tags") if isinstance(manifest.get("tags"), list) else []

        return {
            "package_path": str(package_path),
            "package_id": str(manifest.get("package_id") or _make_package_id(vendor, name)),
            "name": name,
            "class_name": cls_name,
            "version": version,
            "description": description,
            "vendor": vendor,
            "license": pkg_license,
            "homepage": homepage,
            "tags": [str(t) for t in tags],
            "ip_mode": ip_mode,
            "has_source_project": has_source_project,
            "checksum_status": checksum_status,
            "mismatched_files": mismatched_files,
            "safety_level": "caution" if safety_warnings else "clean",
            "safety_warnings": safety_warnings,
            "inputs": ports_in,
            "outputs": ports_out,
            "dependencies": deps_in_zip,
            "bundled_controllers": ctrls_in_zip,
            "readme": readme_text,
            "file_count": len(names),
        }


def _rename_subsystem_source(py_src: str, old_name: str, new_name: str) -> str:
    if old_name == new_name:
        return py_src
    out = re.sub(
        rf"(class\s+){re.escape(old_name)}(\s*\(\s*Component\s*\))",
        rf"\g<1>{new_name}\g<2>",
        py_src,
        count=1,
    )
    out = re.sub(
        rf'(comp_type:\s*str\s*=\s*["\']){re.escape(old_name)}(["\'])',
        rf"\g<1>{new_name}\g<2>",
        out,
        count=1,
    )
    out = out.replace(f"Subsystem: {old_name}", f"Subsystem: {new_name}")
    return out


def import_package(
    package_path: Path,
    user_components_dir: Path = USER_COMPONENTS,
    overwrite: bool = False,
    *,
    alias: str = "",
    allow_unverified: bool = False,
) -> Path:
    info = inspect_package(package_path)
    if info["checksum_status"] == "mismatch" and not allow_unverified:
        raise ValueError(
            "Package checksum verification failed for: "
            + ", ".join(info["mismatched_files"])
        )

    uc_root = Path(user_components_dir)
    orig_name = info["class_name"] or info["name"]
    final_name = orig_name
    clean_alias = alias.strip()
    if clean_alias:
        if not re.match(r"^[A-Za-z_][A-Za-z0-9_]*$", clean_alias):
            raise ValueError(
                f"Invalid subsystem alias '{clean_alias}': must match [A-Za-z_][A-Za-z0-9_]*"
            )
        final_name = clean_alias

    target_dir = uc_root / final_name
    if target_dir.exists() and not overwrite:
        raise FileExistsError(
            f"Subsystem '{final_name}' already exists at {target_dir}. Use --overwrite to replace."
        )

    gen_dir = uc_root.parent / "generated"
    with zipfile.ZipFile(package_path, "r") as zf:
        names = [n for n in zf.namelist() if not n.endswith("/")]
        target_dir.mkdir(parents=True, exist_ok=True)
        for entry in names:
            if not _is_safe_zip_entry(entry):
                continue
            data = zf.read(entry)
            if entry.startswith("dependencies/"):
                parts = Path(entry).parts
                if len(parts) >= 3:
                    dep_name = parts[1]
                    rel_file = Path(*parts[2:])
                    dep_dir = uc_root / dep_name
                    dep_target = dep_dir / rel_file
                    if not dep_target.exists() or overwrite:
                        dep_target.parent.mkdir(parents=True, exist_ok=True)
                        dep_target.write_bytes(data)
            elif entry.startswith("controllers/"):
                ctrl_rel = Path(entry)
                sub_ctrl = target_dir / ctrl_rel
                sub_ctrl.parent.mkdir(parents=True, exist_ok=True)
                sub_ctrl.write_bytes(data)
                if gen_dir.parent.exists():
                    gen_target = gen_dir / ctrl_rel.name
                    if not gen_target.exists() or overwrite:
                        gen_dir.mkdir(parents=True, exist_ok=True)
                        gen_target.write_bytes(data)
            else:
                out_file = target_dir / entry
                out_file.parent.mkdir(parents=True, exist_ok=True)
                out_file.write_bytes(data)

    if final_name != orig_name:
        sub_py = target_dir / "subsystem.py"
        if sub_py.is_file():
            renamed = _rename_subsystem_source(
                sub_py.read_text(encoding="utf-8", errors="replace"),
                orig_name,
                final_name,
            )
            sub_py.write_text(renamed, encoding="utf-8")
        sub_yaml = target_dir / "subsystem.yaml"
        if sub_yaml.is_file():
            ytxt = sub_yaml.read_text(encoding="utf-8-sig", errors="replace")
            ytxt = re.sub(
                rf"^(name:\s*).+$",
                rf"\g<1>{final_name}",
                ytxt,
                count=1,
                flags=re.MULTILINE,
            )
            sub_yaml.write_text(ytxt, encoding="utf-8")
        man_path = target_dir / "manifest.json"
        if man_path.is_file():
            try:
                man = json.loads(man_path.read_text(encoding="utf-8-sig"))
                if isinstance(man, dict):
                    man["name"] = final_name
                    man["class_name"] = final_name
                    man_path.write_text(
                        json.dumps(man, indent=2, ensure_ascii=False), encoding="utf-8"
                    )
            except Exception:
                pass

    print(f"[OK] Imported: {package_path} -> {target_dir}")
    return target_dir


def main() -> None:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    ap.add_argument("target", help="Subsystem name (export) or .psbsubsystem/.zip path (import/inspect)")
    ap.add_argument("--import", dest="import_mode", action="store_true",
                    help="Import a .psbsubsystem/.zip into user_components/")
    ap.add_argument("--inspect", action="store_true",
                    help="Inspect package metadata, SHA-256 integrity, and AST safety without installing")
    ap.add_argument("--json", action="store_true",
                    help="Output inspection summary as JSON (use with --inspect)")
    ap.add_argument("--overwrite", action="store_true",
                    help="Overwrite existing subsystem when importing")
    ap.add_argument("--alias", default="",
                    help="Rename imported subsystem on install to avoid name collision")
    ap.add_argument("--allow-unverified", action="store_true",
                    help="Allow importing even if SHA-256 checksum mismatches")
    ap.add_argument("--no-deps", action="store_true",
                    help="Do not bundle child subsystem dependencies")
    ap.add_argument("--runtime-only", action="store_true",
                    help="Exclude source_project.psbproj and demo_main.py (IP protection)")
    ap.add_argument("--vendor", default="", help="Vendor / author metadata for manifest.json")
    ap.add_argument("--license", default="", help="License metadata (e.g. MIT, Proprietary)")
    ap.add_argument("--homepage", default="", help="Homepage / documentation URL or contact")
    ap.add_argument("--tags", default="", help="Comma-separated package tags")
    ap.add_argument("--min-app-version", default="", help="Minimum compatible PowerSimBuilder version")
    ap.add_argument("--user-components-dir", default=str(USER_COMPONENTS),
                    help="Path to user_components/ directory")
    ap.add_argument("--output", default=str(DEFAULT_OUT),
                    help=f"Output directory or .psbsubsystem/.zip file path (default: {DEFAULT_OUT})")
    args = ap.parse_args()

    try:
        if args.inspect:
            report = inspect_package(Path(args.target))
            if args.json:
                print(json.dumps(report, indent=2, ensure_ascii=False))
            else:
                print(
                    f"{report['name']} v{report['version']} "
                    f"[{report['checksum_status']}, safety={report['safety_level']}, ip={report['ip_mode']}]"
                )
        elif args.import_mode:
            import_package(
                Path(args.target),
                user_components_dir=Path(args.user_components_dir),
                overwrite=args.overwrite,
                alias=args.alias,
                allow_unverified=args.allow_unverified,
            )
        else:
            out_arg = Path(args.output)
            tag_list = [t.strip() for t in args.tags.split(",") if t.strip()] if args.tags else None
            if out_arg.suffix.lower() in (".psbsubsystem", ".zip"):
                export_package(
                    args.target,
                    out_arg.parent,
                    user_components_dir=Path(args.user_components_dir),
                    include_deps=not args.no_deps,
                    output_file=out_arg,
                    include_source=not args.runtime_only,
                    vendor=args.vendor,
                    pkg_license=args.license,
                    homepage=args.homepage,
                    tags=tag_list,
                    min_app_version=args.min_app_version,
                )
            else:
                export_package(
                    args.target,
                    out_arg,
                    user_components_dir=Path(args.user_components_dir),
                    include_deps=not args.no_deps,
                    include_source=not args.runtime_only,
                    vendor=args.vendor,
                    pkg_license=args.license,
                    homepage=args.homepage,
                    tags=tag_list,
                    min_app_version=args.min_app_version,
                )
    except Exception as e:
        print(f"[ERR] {e}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()
