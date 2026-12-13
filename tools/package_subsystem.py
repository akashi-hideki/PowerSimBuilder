#!/usr/bin/env python3
r"""
PowerSimBuilder Subsystem Packaging Tool (v2 — Phase 4)

Packages a user_components/<Name>/ subsystem into a shareable .psbsubsystem
archive (ZIP) containing:
  - subsystem.py
  - subsystem.yaml (if present)
  - source_project.psbproj (if present)
  - port_map.json (if present)
  - model.yaml
  - README.md
  - dependencies/<Dep>/... (transitive child subsystems for hierarchical packages)

Usage:
  python tools/package_subsystem.py OvenController
  python tools/package_subsystem.py OvenController --output dist --user-components-dir user_components
  python tools/package_subsystem.py dist/OvenController.psbsubsystem --import --overwrite
"""
from __future__ import annotations

import argparse
import json
import re
import sys
import zipfile
from dataclasses import dataclass, field
from pathlib import Path

USER_COMPONENTS = Path("user_components")
DEFAULT_OUT = Path("dist")


@dataclass
class SubsystemInfo:
    name: str = ""
    class_name: str = ""
    version: str = "1.0.0"
    description: str = ""
    input_ports: list[str] = field(default_factory=list)
    output_ports: list[str] = field(default_factory=list)
    internal_components: list[dict] = field(default_factory=list)
    parameters: dict[str, str] = field(default_factory=dict)
    dependencies: list[str] = field(default_factory=list)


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


def extract_subsystem_info(subsystem_py: Path) -> SubsystemInfo:
    """Parse subsystem.py and subsystem.yaml (if present) to extract metadata."""
    src = subsystem_py.read_text(encoding="utf-8")
    info = SubsystemInfo()

    m = re.search(r"class\s+(\w+)\s*\(\s*Component\s*\)", src)
    if m:
        info.class_name = m.group(1)
        info.name = info.class_name
    else:
        info.name = subsystem_py.parent.name

    seen_in: set[str] = set()
    for m in re.finditer(r'self\.inputs\[(["\'])([^"\']+)\1\]\s*=\s*0\.0', src):
        name = m.group(2)
        if name not in seen_in:
            seen_in.add(name)
            info.input_ports.append(name)

    seen_out: set[str] = set()
    for m in re.finditer(r'self\.outputs\[(["\'])([^"\']+)\1\]\s*=\s*0\.0', src):
        name = m.group(2)
        if name not in seen_out:
            seen_out.add(name)
            info.output_ports.append(name)

    for m in re.finditer(r"self\._(\w+)\s*=\s*(\w+)\s*\(", src):
        info.internal_components.append({"var": m.group(1), "type": m.group(2)})

    for m in re.finditer(
        r"self\._(\w+)\.parameters\[[\"']([^\"']+)[\"']\]\s*=\s*([^\n]+)", src
    ):
        comp_var, param_name, value = m.groups()
        info.parameters[f"{comp_var}.{param_name}"] = value.strip()

    for m in re.finditer(r"from\s+user_components\.(\w+)\.subsystem\s+import", src):
        dep = m.group(1)
        if dep not in info.dependencies:
            info.dependencies.append(dep)

    yaml_path = subsystem_py.parent / "subsystem.yaml"
    if yaml_path.is_file():
        in_deps = False
        for raw in yaml_path.read_text(encoding="utf-8-sig").splitlines():
            line = raw.rstrip()
            if not line.startswith(" ") and not line.startswith("\t"):
                in_deps = line.strip() == "dependencies:"
                if line.startswith("version:"):
                    info.version = _unquote(line.split(":", 1)[1])
                elif line.startswith("description:"):
                    info.description = _unquote(line.split(":", 1)[1])
                continue
            if in_deps and line.strip().startswith("- "):
                dep = _unquote(line.strip()[2:])
                if dep and dep not in info.dependencies:
                    info.dependencies.append(dep)

    return info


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
        "interface:",
    ]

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
        f"## Boundary Ports ({len(info.input_ports)} in / {len(info.output_ports)} out)",
        "",
    ]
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


def export_package(
    name: str,
    output_dir: Path,
    user_components_dir: Path = USER_COMPONENTS,
    include_deps: bool = True,
    output_file: Path | None = None,
) -> Path:
    uc_root = Path(user_components_dir)
    src_dir = uc_root / name
    subsystem_py = src_dir / "subsystem.py"
    if not subsystem_py.is_file():
        raise FileNotFoundError(f"subsystem.py not found in {src_dir}")

    info = extract_subsystem_info(subsystem_py)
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

    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zf:
        for fname in ("subsystem.py", "subsystem.yaml", "source_project.psbproj", "port_map.json"):
            fpath = src_dir / fname
            if fpath.is_file():
                zf.write(fpath, fname)
        zf.writestr("model.yaml", generate_model_yaml(info))
        zf.writestr("README.md", generate_readme(info))

        for dep in bundled_deps:
            dep_dir = uc_root / dep
            for fname in ("subsystem.py", "subsystem.yaml", "source_project.psbproj", "port_map.json"):
                fpath = dep_dir / fname
                if fpath.is_file():
                    zf.write(fpath, f"dependencies/{dep}/{fname}")

    print(f"[OK] Exported: {target}")
    print(f"     class        : {info.class_name} (v{info.version})")
    print(f"     inputs       : {len(info.input_ports)}")
    print(f"     outputs      : {len(info.output_ports)}")
    print(f"     dependencies : {bundled_deps}")
    return target


def import_package(
    package_path: Path,
    user_components_dir: Path = USER_COMPONENTS,
    overwrite: bool = False,
) -> Path:
    if not package_path.is_file():
        raise FileNotFoundError(f"Not found: {package_path}")

    uc_root = Path(user_components_dir)
    name = package_path.stem

    with zipfile.ZipFile(package_path, "r") as zf:
        names = zf.namelist()
        if "subsystem.py" not in names:
            raise ValueError("Invalid package: subsystem.py not found")

        # Prefer canonical name from subsystem.py class if available
        py_src = zf.read("subsystem.py").decode("utf-8", errors="replace")
        m = re.search(r"class\s+(\w+)\s*\(\s*Component\s*\)", py_src)
        if m:
            name = m.group(1)

        target_dir = uc_root / name
        if target_dir.exists() and not overwrite:
            raise FileExistsError(
                f"Subsystem '{name}' already exists at {target_dir}. Use --overwrite to replace."
            )

        target_dir.mkdir(parents=True, exist_ok=True)
        for entry in names:
            if entry.endswith("/") or ".." in Path(entry).parts:
                continue
            if entry.startswith("dependencies/"):
                parts = Path(entry).parts
                if len(parts) >= 3:
                    dep_name = parts[1]
                    rel_file = Path(*parts[2:])
                    dep_dir = uc_root / dep_name
                    dep_target = dep_dir / rel_file
                    if not dep_target.exists() or overwrite:
                        dep_target.parent.mkdir(parents=True, exist_ok=True)
                        dep_target.write_bytes(zf.read(entry))
            else:
                out_file = target_dir / entry
                out_file.parent.mkdir(parents=True, exist_ok=True)
                out_file.write_bytes(zf.read(entry))

    print(f"[OK] Imported: {package_path} -> {target_dir}")
    return target_dir


def main() -> None:
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    ap.add_argument("target", help="Subsystem name (export) or .psbsubsystem path (import)")
    ap.add_argument("--import", dest="import_mode", action="store_true",
                    help="Import a .psbsubsystem into user_components/")
    ap.add_argument("--overwrite", action="store_true",
                    help="Overwrite existing subsystem when importing")
    ap.add_argument("--no-deps", action="store_true",
                    help="Do not bundle child subsystem dependencies")
    ap.add_argument("--user-components-dir", default=str(USER_COMPONENTS),
                    help="Path to user_components/ directory")
    ap.add_argument("--output", default=str(DEFAULT_OUT),
                    help=f"Output directory or .psbsubsystem file path (default: {DEFAULT_OUT})")
    args = ap.parse_args()

    try:
        if args.import_mode:
            import_package(
                Path(args.target),
                user_components_dir=Path(args.user_components_dir),
                overwrite=args.overwrite,
            )
        else:
            out_arg = Path(args.output)
            if out_arg.suffix.lower() == ".psbsubsystem":
                export_package(
                    args.target,
                    out_arg.parent,
                    user_components_dir=Path(args.user_components_dir),
                    include_deps=not args.no_deps,
                    output_file=out_arg,
                )
            else:
                export_package(
                    args.target,
                    out_arg,
                    user_components_dir=Path(args.user_components_dir),
                    include_deps=not args.no_deps,
                )
    except Exception as e:
        print(f"[ERR] {e}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()