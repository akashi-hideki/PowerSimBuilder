#!/usr/bin/env python3
r"""
PowerSimBuilder Subsystem Packaging Tool (v1)

Packages a user_components/<Name>/subsystem.py into a shareable
.psbsubsystem file (ZIP: subsystem.py + model.yaml + README.md).

Usage:
  # Export (default): subsystem -> .psbsubsystem
  python tools/package_subsystem.py OvenController
    -> dist/OvenController.psbsubsystem

  # Import: .psbsubsystem -> user_components/<Name>/
  python tools/package_subsystem.py dist/OvenController.psbsubsystem --import

  # Custom output directory
  python tools/package_subsystem.py OvenController --output dist/v1.15
"""
from __future__ import annotations

import argparse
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
    input_ports: list[str] = field(default_factory=list)
    output_ports: list[str] = field(default_factory=list)
    internal_components: list[dict] = field(default_factory=list)
    parameters: dict[str, str] = field(default_factory=dict)


def extract_subsystem_info(subsystem_py: Path) -> SubsystemInfo:
    """Parse subsystem.py to extract metadata via regex."""
    src = subsystem_py.read_text(encoding="utf-8")
    info = SubsystemInfo()

    # Class name (e.g. class OvenController(Component):)
    m = re.search(r"class\s+(\w+)\s*\(\s*Component\s*\)", src)
    if m:
        info.class_name = m.group(1)
        info.name = info.class_name
    else:
        info.name = subsystem_py.parent.name  # fallback to directory name

    # Boundary inputs: only `self.inputs["..."] = 0.0` (assignment in __init__)
    seen_in = set()
    for m in re.finditer(r'self\.inputs\[([\"\'])([^\"\']+)\1\]\s*=\s*0\.0', src):
        name = m.group(2)
        if name not in seen_in:
            seen_in.add(name)
            info.input_ports.append(name)

    # Boundary outputs: only `self.outputs["..."] = 0.0` (assignment in __init__)
    seen_out = set()
    for m in re.finditer(r'self\.outputs\[([\"\'])([^\"\']+)\1\]\s*=\s*0\.0', src):
        name = m.group(2)
        if name not in seen_out:
            seen_out.add(name)
            info.output_ports.append(name)

    # Internal components: self._<var> = <Type>("...")
    for m in re.finditer(r"self\._(\w+)\s*=\s*(\w+)\s*\(", src):
        info.internal_components.append(
            {"var": m.group(1), "type": m.group(2)}
        )

    # Parameters: self._<comp>.parameters["<key>"] = <value>
    for m in re.finditer(
        r"self\._(\w+)\.parameters\[[\"']([^\"']+)[\"']\]\s*=\s*([^\n]+)",
        src,
    ):
        comp_var, param_name, value = m.groups()
        info.parameters[f"{comp_var}.{param_name}"] = value.strip()

    return info


def _quote_yaml(s: str) -> str:
    """Quote YAML string if it contains special chars."""
    if not s:
        return '""'
    if any(c in s for c in ' :#{}[],&*!|>\'"%@`'):
        return '"' + s.replace('"', '\\"') + '"'
    return s


def generate_model_yaml(info: SubsystemInfo) -> str:
    """Generate model.yaml in FMU-like structure."""
    lines = [
        f"name: {_quote_yaml(info.name)}",
        "type: Subsystem",
        "category: Subsystem",
        f"description: Auto-generated subsystem ({info.class_name})",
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

    if info.parameters:
        lines.append("parameters:")
        for k, v in info.parameters.items():
            lines.append(f"  {_quote_yaml(k)}: {v}")

    return "\n".join(lines) + "\n"


def generate_readme(info: SubsystemInfo) -> str:
    lines = [
        f"# {info.name}",
        "",
        "Auto-generated subsystem from PowerSimBuilder.",
        "Share this `.psbsubsystem` file and extract it into `user_components/`",
        "of another project to use it as a component.",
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


def export_package(name: str, output_dir: Path) -> Path:
    src_dir = USER_COMPONENTS / name
    subsystem_py = src_dir / "subsystem.py"
    if not subsystem_py.is_file():
        raise FileNotFoundError(f"subsystem.py not found in {src_dir}")

    info = extract_subsystem_info(subsystem_py)
    output_dir.mkdir(parents=True, exist_ok=True)
    target = output_dir / f"{name}.psbsubsystem"

    with zipfile.ZipFile(target, "w", zipfile.ZIP_DEFLATED) as zf:
        zf.write(subsystem_py, "subsystem.py")
        zf.writestr("model.yaml", generate_model_yaml(info))
        zf.writestr("README.md", generate_readme(info))

    print(f"[OK] Exported: {target}")
    print(f"     class      : {info.class_name}")
    print(f"     inputs     : {len(info.input_ports)}")
    print(f"     outputs    : {len(info.output_ports)}")
    print(f"     components : {len(info.internal_components)}")
    print(f"     parameters : {len(info.parameters)}")
    return target


def import_package(package_path: Path) -> Path:
    if not package_path.is_file():
        raise FileNotFoundError(f"Not found: {package_path}")

    name = package_path.stem  # strip ".psbsubsystem"
    target_dir = USER_COMPONENTS / name

    if target_dir.exists():
        print(f"[WARN] Target exists: {target_dir}")
        print("       Remove it manually to re-import.")
        return target_dir

    with zipfile.ZipFile(package_path, "r") as zf:
        if "subsystem.py" not in zf.namelist():
            raise ValueError("Invalid package: subsystem.py not found")
        target_dir.mkdir(parents=True)
        zf.extractall(target_dir)

    print(f"[OK] Imported: {package_path} -> {target_dir}")
    print(f"     Next: reopen PowerSimBuilder to reload user_components/")
    return target_dir


def main():
    ap = argparse.ArgumentParser(
        description=__doc__,
        formatter_class=argparse.RawDescriptionHelpFormatter,
    )
    ap.add_argument("target", help="Subsystem name (export) or .psbsubsystem path (import)")
    ap.add_argument("--import", dest="import_mode", action="store_true",
                    help="Import a .psbsubsystem into user_components/")
    ap.add_argument("--output", default=str(DEFAULT_OUT),
                    help=f"Output directory (default: {DEFAULT_OUT})")
    args = ap.parse_args()

    try:
        if args.import_mode:
            import_package(Path(args.target))
        else:
            export_package(args.target, Path(args.output))
    except Exception as e:
        print(f"[ERR] {e}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()