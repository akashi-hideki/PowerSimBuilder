#!/usr/bin/env python3
"""
PowerSimBuilder Subsystem Export Tool (v5 — Phase 3)

Exports a .psbproj simulation as a reusable Python component with editing & versioning.

Features:
  - Externalized self.parameters with runtime sync into internal components
  - Per-component parameter management (disambiguates collisions as Instance.Param)
  - --description persisted to subsystem.yaml and subsystem docstring
  - --port-map for external port renaming + port description/unit metadata
  - Semantic versioning (--version / --bump / --changelog), history log,
    source_project.psbproj + port_map.json persistence, versions/vX.Y.Z snapshots
  - --restore-version <ver> CLI rollback
  - --inspect-ports CLI mode returning boundary ports JSON
  - Python identifier + reserved keyword validation
  - Safe string/YAML escaping + topological cycle detection warnings
  - Atomic staging + ast.parse validation before replacing output directory
"""
from __future__ import annotations

import argparse
import ast
import json
import keyword
import re
import shutil
import sys
import tempfile
import zipfile
from dataclasses import dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Any

RESERVED_NAMES = set(keyword.kwlist) | {"None", "True", "False"}


@dataclass
class ComponentInfo:
    instance_name: str = ""
    comp_type: str = ""
    display_name: str = ""
    input_ports: list[str] = field(default_factory=list)
    output_ports: list[str] = field(default_factory=list)
    parameters: dict[str, Any] = field(default_factory=dict)


@dataclass
class ConnectionInfo:
    source_instance: str = ""
    source_port: str = ""
    target_instance: str = ""
    target_port: str = ""


@dataclass
class ParameterBinding:
    ext_key: str
    comp_instance: str
    comp_var: str
    orig_name: str
    default: Any
    value_type: str


@dataclass
class PortMapping:
    internal: str
    external: str
    direction: str  # "input" | "output"
    description: str = ""
    unit: str = ""


@dataclass
class HistoryEntry:
    version: str
    timestamp: str
    note: str = ""


@dataclass
class SubsystemDefinition:
    name: str = "Subsystem"
    version: str = "1.0.0"
    updated_at: str = ""
    description: str = ""
    components: list[ComponentInfo] = field(default_factory=list)
    connections: list[ConnectionInfo] = field(default_factory=list)
    boundary_inputs: list[str] = field(default_factory=list)
    boundary_outputs: list[str] = field(default_factory=list)
    input_mappings: list[PortMapping] = field(default_factory=list)
    output_mappings: list[PortMapping] = field(default_factory=list)
    history: list[HistoryEntry] = field(default_factory=list)
    dependencies: list[str] = field(default_factory=list)
    t_end: float = 5.0


def validate_subsystem_name(name: str) -> str:
    """Validate that subsystem name is a safe, non-keyword Python identifier."""
    if not name or not re.match(r"^[A-Za-z_][A-Za-z0-9_]*$", name):
        raise ValueError(
            f"Invalid subsystem name {name!r}: must match ^[A-Za-z_][A-Za-z0-9_]*$"
        )
    if not name.isidentifier():
        raise ValueError(f"Invalid Python identifier for subsystem name: {name!r}")
    if name in RESERVED_NAMES:
        raise ValueError(f"Subsystem name {name!r} is a Python reserved keyword")
    return name


def py_str(value: str) -> str:
    """Return a valid double-quoted Python string literal."""
    return json.dumps(str(value), ensure_ascii=False)


def py_literal(value: Any) -> str:
    """Return a valid Python literal for parameter defaults."""
    if isinstance(value, str):
        return py_str(value)
    if isinstance(value, (bool, int, float)) or value is None:
        return repr(value)
    return py_str(str(value))


def yaml_quote(value: str) -> str:
    """Quote a YAML scalar safely."""
    s = str(value)
    if (
        s == ""
        or any(ch in s for ch in ':#{}[],&*!|>\'"%@`\n\r\t')
        or s[0] in ("-", "?", " ")
        or s[-1] == " "
        or s.lower() in {"true", "false", "null", "none", "~", "yes", "no"}
    ):
        return json.dumps(s, ensure_ascii=False)
    try:
        float(s)
        return json.dumps(s, ensure_ascii=False)
    except ValueError:
        return s


def unquote_yaml(raw: str) -> str:
    s = raw.strip()
    if len(s) >= 2 and s[0] == '"' and s[-1] == '"':
        try:
            val = json.loads(s)
            if isinstance(val, str):
                return val
        except Exception:
            return s[1:-1].replace('\\"', '"')
    if len(s) >= 2 and s[0] == "'" and s[-1] == "'":
        return s[1:-1].replace("''", "'")
    return s


def infer_param_type(value: Any) -> str:
    if isinstance(value, bool):
        return "bool"
    if isinstance(value, int):
        return "int"
    if isinstance(value, float):
        return "double"
    return "string"


def utc_now_iso() -> str:
    return datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def bump_version(prev: str, mode: str = "patch") -> str:
    """Increment semantic version X.Y.Z according to mode."""
    clean = prev.strip().lstrip("vV")
    m = re.match(r"^(\d+)\.(\d+)(?:\.(\d+))?$", clean)
    if not m:
        return prev if mode == "none" else "1.0.1"
    major, minor, patch = int(m.group(1)), int(m.group(2)), int(m.group(3) or 0)
    if mode == "none":
        return f"{major}.{minor}.{patch}"
    if mode == "major":
        return f"{major + 1}.0.0"
    if mode == "minor":
        return f"{major}.{minor + 1}.0"
    return f"{major}.{minor}.{patch + 1}"


def read_existing_version_state(output_dir: Path) -> tuple[str | None, str, list[HistoryEntry]]:
    """Read version, updated_at, and history from existing subsystem.yaml if present."""
    yaml_path = output_dir / "subsystem.yaml"
    if not yaml_path.is_file():
        return None, "", []
    text = yaml_path.read_text(encoding="utf-8-sig")
    prev_ver: str | None = None
    prev_updated = ""
    history: list[HistoryEntry] = []

    in_history = False
    cur: dict[str, str] | None = None

    def flush_cur() -> None:
        nonlocal cur
        if cur and cur.get("version"):
            history.append(
                HistoryEntry(
                    version=cur["version"],
                    timestamp=cur.get("timestamp", ""),
                    note=cur.get("note", ""),
                )
            )
        cur = None

    for raw_line in text.splitlines():
        line = raw_line.rstrip()
        if not line.startswith(" ") and not line.startswith("\t"):
            if in_history:
                flush_cur()
            in_history = line.strip() == "history:"
            if line.startswith("version:"):
                prev_ver = unquote_yaml(line.split(":", 1)[1])
            elif line.startswith("updated_at:"):
                prev_updated = unquote_yaml(line.split(":", 1)[1])
            continue
        if not in_history:
            continue
        stripped = line.strip()
        if stripped.startswith("- "):
            flush_cur()
            cur = {}
            rest = stripped[2:].strip()
            if ":" in rest:
                k, v = rest.split(":", 1)
                cur[k.strip()] = unquote_yaml(v)
        elif cur is not None and ":" in stripped:
            k, v = stripped.split(":", 1)
            cur[k.strip()] = unquote_yaml(v)
    if in_history:
        flush_cur()

    if prev_ver is None and (output_dir / "subsystem.py").is_file():
        prev_ver = "1.0.0"
    return prev_ver, prev_updated, history


def read_psbproj(path: Path) -> tuple[dict[str, Any], list[str]]:
    with zipfile.ZipFile(path, "r") as zf:
        file_list = zf.namelist()
        project_json = None
        for name in file_list:
            if name.endswith(".json") and "generated" not in name.lower():
                project_json = json.loads(zf.read(name).decode("utf-8"))
                break
        if project_json is None:
            raise ValueError("project.json not found")
        return project_json, file_list


def parse_components(project_json: dict[str, Any]) -> list[ComponentInfo]:
    components: list[ComponentInfo] = []
    for raw in project_json.get("components", []):
        info = ComponentInfo()
        info.instance_name = raw.get("instanceName", "")
        desc = raw.get("descriptor", {})
        info.comp_type = desc.get("Type", "")
        info.display_name = desc.get("Name", info.instance_name)

        def extract_ports(key: str) -> list[str]:
            ports: list[str] = []
            for p in desc.get(key, []):
                if isinstance(p, str):
                    ports.append(p)
                elif isinstance(p, dict):
                    ports.append(p.get("Name", p.get("name", "")))
            return ports

        info.input_ports = extract_ports("InputPorts")
        info.output_ports = extract_ports("OutputPorts")
        params = raw.get("parameters", {})
        if isinstance(params, dict):
            info.parameters = {k: v for k, v in params.items() if v is not None}
        if info.instance_name:
            components.append(info)
    return components


def parse_connections(project_json: dict[str, Any]) -> list[ConnectionInfo]:
    connections: list[ConnectionInfo] = []
    for raw in project_json.get("connections", []):
        conn = ConnectionInfo()
        from_str = raw.get("from", "")
        to_str = raw.get("to", "")
        if "." in from_str:
            parts = from_str.rsplit(".", 1)
            conn.source_instance, conn.source_port = parts[0], parts[1]
        if "." in to_str:
            parts = to_str.rsplit(".", 1)
            conn.target_instance, conn.target_port = parts[0], parts[1]
        if conn.source_instance and conn.target_instance:
            connections.append(conn)
    return connections


def identify_boundary_ports(
    components: list[ComponentInfo], connections: list[ConnectionInfo]
) -> tuple[list[str], list[str]]:
    connected_in = {(c.target_instance, c.target_port) for c in connections}
    connected_out = {(c.source_instance, c.source_port) for c in connections}
    b_in: list[str] = []
    b_out: list[str] = []
    for comp in components:
        for p in comp.input_ports:
            if (comp.instance_name, p) not in connected_in:
                b_in.append(f"{comp.instance_name}.{p}")
        for p in comp.output_ports:
            if (comp.instance_name, p) not in connected_out:
                b_out.append(f"{comp.instance_name}.{p}")
    return b_in, b_out


def load_port_map(port_map_arg: str) -> dict[str, Any]:
    if not port_map_arg:
        return {}
    cand = Path(port_map_arg)
    if cand.is_file():
        return json.loads(cand.read_text(encoding="utf-8-sig"))
    return json.loads(port_map_arg)


def _normalize_direction_entries(raw_section: Any) -> dict[str, dict[str, str]]:
    """Normalize dict or list port-map section into {internal: {external, description, unit}}."""
    out: dict[str, dict[str, str]] = {}
    if isinstance(raw_section, dict):
        for k, v in raw_section.items():
            if isinstance(v, str):
                out[k] = {"external": v, "description": "", "unit": ""}
            elif isinstance(v, dict):
                out[k] = {
                    "external": str(v.get("external", k)),
                    "description": str(v.get("description", "")),
                    "unit": str(v.get("unit", "")),
                }
    elif isinstance(raw_section, list):
        for item in raw_section:
            if not isinstance(item, dict):
                continue
            internal = str(item.get("internal", item.get("internalPort", "")))
            if not internal:
                continue
            out[internal] = {
                "external": str(item.get("external", item.get("externalPort", internal))),
                "description": str(item.get("description", "")),
                "unit": str(item.get("unit", "")),
            }
    return out


def build_port_mappings(
    b_in: list[str], b_out: list[str], port_map_data: dict[str, Any] | None = None
) -> tuple[list[PortMapping], list[PortMapping]]:
    data = port_map_data or {}
    in_overrides = _normalize_direction_entries(data.get("inputs"))
    out_overrides = _normalize_direction_entries(data.get("outputs"))

    for item in data.get("ports", []) if isinstance(data.get("ports"), list) else []:
        if not isinstance(item, dict):
            continue
        direction = str(item.get("direction", "")).lower()
        internal = str(item.get("internal", item.get("internalPort", "")))
        if not internal:
            continue
        entry = {
            "external": str(item.get("external", item.get("externalPort", internal))),
            "description": str(item.get("description", "")),
            "unit": str(item.get("unit", "")),
        }
        if direction == "input":
            in_overrides[internal] = entry
        elif direction == "output":
            out_overrides[internal] = entry

    def resolve_side(
        internals: list[str], overrides: dict[str, dict[str, str]], direction: str
    ) -> list[PortMapping]:
        mappings: list[PortMapping] = []
        seen_ext: set[str] = set()
        for internal in internals:
            ov = overrides.get(internal, {})
            ext = ov.get("external", internal).strip()
            if not ext:
                raise ValueError(
                    f"External port name for {direction} '{internal}' cannot be empty."
                )
            if ext in seen_ext:
                raise ValueError(
                    f"Duplicate external {direction} port name: {ext!r}"
                )
            seen_ext.add(ext)
            mappings.append(
                PortMapping(
                    internal=internal,
                    external=ext,
                    direction=direction,
                    description=ov.get("description", "").strip(),
                    unit=ov.get("unit", "").strip(),
                )
            )
        return mappings

    return (
        resolve_side(b_in, in_overrides, "input"),
        resolve_side(b_out, out_overrides, "output"),
    )


def topological_sort_with_cycles(
    components: list[ComponentInfo], connections: list[ConnectionInfo]
) -> tuple[list[ComponentInfo], list[str]]:
    deps: dict[str, set[str]] = {c.instance_name: set() for c in components}
    for conn in connections:
        if conn.target_instance in deps and conn.source_instance in deps:
            deps[conn.target_instance].add(conn.source_instance)
    result: list[ComponentInfo] = []
    remaining = list(components)
    added: set[str] = set()
    cycle_nodes: list[str] = []
    while remaining:
        progress = False
        for comp in remaining[:]:
            if deps[comp.instance_name] <= added:
                result.append(comp)
                added.add(comp.instance_name)
                remaining.remove(comp)
                progress = True
        if not progress:
            cycle_nodes = [c.instance_name for c in remaining]
            result.extend(remaining)
            break
    return result, cycle_nodes


def topological_sort(
    components: list[ComponentInfo], connections: list[ConnectionInfo]
) -> list[ComponentInfo]:
    ordered, _ = topological_sort_with_cycles(components, connections)
    return ordered


def safe_var(name: str) -> str:
    v = re.sub(r"[^a-zA-Z0-9_]", "_", name).lower()
    if not v or v[0].isdigit() or v in RESERVED_NAMES:
        return "comp_" + v
    return v


def build_var_map(components: list[ComponentInfo]) -> dict[str, str]:
    vn: dict[str, str] = {}
    used: set[str] = set()
    for c in components:
        base = safe_var(c.instance_name)
        cand = base
        idx = 2
        while cand in used:
            cand = f"{base}_{idx}"
            idx += 1
        used.add(cand)
        vn[c.instance_name] = cand
    return vn


def build_parameter_bindings(
    components: list[ComponentInfo], vn: dict[str, str]
) -> list[ParameterBinding]:
    counts: dict[str, int] = {}
    for c in components:
        for pn in c.parameters:
            counts[pn] = counts.get(pn, 0) + 1

    bindings: list[ParameterBinding] = []
    used_ext: set[str] = set()
    for c in components:
        cv = vn[c.instance_name]
        for pn, pv in c.parameters.items():
            if pv is None:
                continue
            ext_key = f"{c.instance_name}.{pn}" if counts.get(pn, 0) > 1 else pn
            if ext_key in used_ext:
                idx = 2
                base = ext_key
                while f"{base}_{idx}" in used_ext:
                    idx += 1
                ext_key = f"{base}_{idx}"
            used_ext.add(ext_key)
            bindings.append(
                ParameterBinding(
                    ext_key=ext_key,
                    comp_instance=c.instance_name,
                    comp_var=cv,
                    orig_name=pn,
                    default=pv,
                    value_type=infer_param_type(pv),
                )
            )
    return bindings


def _ensure_mappings(sub: SubsystemDefinition) -> tuple[list[PortMapping], list[PortMapping]]:
    in_maps = sub.input_mappings or [
        PortMapping(internal=bi, external=bi, direction="input") for bi in sub.boundary_inputs
    ]
    out_maps = sub.output_mappings or [
        PortMapping(internal=bo, external=bo, direction="output") for bo in sub.boundary_outputs
    ]
    return in_maps, out_maps


def find_user_components_dir(
    output_dir: Path | None = None,
    psbproj_path: Path | None = None,
    explicit_dir: str = "",
) -> Path | None:
    """Locate user_components/ directory for resolving nested subsystems."""
    candidates: list[Path] = []
    if explicit_dir:
        candidates.append(Path(explicit_dir).resolve())
    if output_dir is not None:
        od = Path(output_dir).resolve()
        if od.parent.name == "user_components":
            candidates.append(od.parent)
        for p in [od.parent, *od.parents]:
            candidates.append(p / "user_components")
    if psbproj_path is not None:
        pp = Path(psbproj_path).resolve()
        for p in [pp.parent, *pp.parents]:
            candidates.append(p / "user_components")
    candidates.append(Path.cwd() / "user_components")
    candidates.append(Path(__file__).resolve().parent.parent / "user_components")
    for c in candidates:
        if c.is_dir():
            return c
    return None


def _read_yaml_dependencies(yaml_path: Path) -> list[str]:
    if not yaml_path.is_file():
        return []
    deps: list[str] = []
    in_deps = False
    for raw in yaml_path.read_text(encoding="utf-8-sig").splitlines():
        line = raw.rstrip()
        if not line.startswith(" ") and not line.startswith("\t"):
            in_deps = line.strip() == "dependencies:"
            continue
        if in_deps and line.strip().startswith("- "):
            deps.append(unquote_yaml(line.strip()[2:]))
    return deps


def resolve_nested_subsystem(
    comp: ComponentInfo, user_components_dir: Path | None
) -> str | None:
    """Return subsystem name if comp refers to a user-registered subsystem, else None."""
    if comp.comp_type == "Subsystem":
        candidate = comp.display_name or comp.instance_name
        return re.sub(r"[^A-Za-z0-9_]", "", candidate) or None
    clean_type = re.sub(r"[^A-Za-z0-9_]", "", comp.comp_type)
    if not clean_type or user_components_dir is None:
        return None
    if (user_components_dir / clean_type / "subsystem.py").is_file():
        return clean_type
    return None


def validate_no_recursive_dependency(
    root_name: str, direct_deps: list[str], user_components_dir: Path | None
) -> None:
    """Reject direct or transitive self-containment cycles between subsystems."""
    for dep in direct_deps:
        if dep == root_name:
            raise ValueError(f"Subsystem {root_name!r} cannot contain itself recursively.")
    if user_components_dir is None:
        return
    visited: set[str] = set()
    stack = list(direct_deps)
    while stack:
        cur = stack.pop()
        if cur == root_name:
            raise ValueError(
                f"Circular subsystem dependency detected: {root_name!r} -> ... -> {cur!r}"
            )
        if cur in visited:
            continue
        visited.add(cur)
        for child_dep in _read_yaml_dependencies(user_components_dir / cur / "subsystem.yaml"):
            stack.append(child_dep)


def generate_subsystem_py(
    sub: SubsystemDefinition,
    vn: dict[str, str] | None = None,
    bindings: list[ParameterBinding] | None = None,
    cycle_nodes: list[str] | None = None,
    user_components_dir: Path | None = None,
) -> str:
    name = validate_subsystem_name(sub.name)
    cls = name
    if vn is None:
        vn = build_var_map(sub.components)
    if bindings is None:
        bindings = build_parameter_bindings(sub.components, vn)
    if cycle_nodes is None:
        sorted_comps, cycle_nodes = topological_sort_with_cycles(
            sub.components, sub.connections
        )
    else:
        sorted_comps, _ = topological_sort_with_cycles(sub.components, sub.connections)

    in_maps, out_maps = _ensure_mappings(sub)

    def v(inst: str) -> str:
        return vn.get(inst, safe_var(inst))

    doc_desc = (sub.description or f"Auto-generated subsystem: {name}").replace('"""', '\\"\\"\\"')
    L = [
        f'"""{doc_desc}"""',
        "from __future__ import annotations",
        "from typing import Any",
        "from python_runtime import Component, SimulationData",
        "",
    ]
    runtime_types: set[str] = set()
    nested_subs: set[str] = set()
    comp_class_map: dict[str, str] = {}
    for c in sub.components:
        sub_name = resolve_nested_subsystem(c, user_components_dir)
        if sub_name:
            nested_subs.add(sub_name)
            comp_class_map[c.instance_name] = sub_name
        elif c.comp_type:
            clean_ct = re.sub(r"[^a-zA-Z0-9_]", "", c.comp_type)
            if clean_ct:
                runtime_types.add(clean_ct)
                comp_class_map[c.instance_name] = clean_ct

    for ct in sorted(runtime_types):
        L.append(f"from python_runtime.components import {ct}")
    for sn in sorted(nested_subs):
        L.append(f"from user_components.{sn}.subsystem import {sn}")

    cls_doc = f"Subsystem: {name} (v{sub.version})"
    if sub.description:
        cls_doc += f" - {sub.description}"
    cls_doc = cls_doc.replace('"""', '\\"\\"\\"')

    L += [
        "",
        f"__version__ = {py_str(sub.version)}",
        "",
        "",
        f"class {cls}(Component):",
        f'    """{cls_doc}"""',
        "",
        f"    def __init__(self, comp_id: str, comp_type: str = {py_str(name)}) -> None:",
        "        super().__init__(comp_id, comp_type)",
        "",
        "        # Boundary ports",
        "        self.inputs = _BoundaryInputDict()",
    ]
    for m in in_maps:
        L.append(f"        self.inputs[{py_str(m.external)}] = 0.0")
    if in_maps:
        L.append("        self.inputs._written.clear()")
    L.append("        self.outputs = {}")
    for m in out_maps:
        L.append(f"        self.outputs[{py_str(m.external)}] = 0.0")

    has_port_meta = any(m.description or m.unit for m in in_maps + out_maps)
    if has_port_meta:
        L.append("        # Port metadata (description / unit)")
        L.append("        self.port_metadata = {")
        L.append('            "inputs": {')
        for m in in_maps:
            if m.description or m.unit:
                L.append(
                    f'                {py_str(m.external)}: {{"internal": {py_str(m.internal)}, '
                    f'"description": {py_str(m.description)}, "unit": {py_str(m.unit)}}},'
                )
        L.append("            },")
        L.append('            "outputs": {')
        for m in out_maps:
            if m.description or m.unit:
                L.append(
                    f'                {py_str(m.external)}: {{"internal": {py_str(m.internal)}, '
                    f'"description": {py_str(m.description)}, "unit": {py_str(m.unit)}}},'
                )
        L.append("            },")
        L.append("        }")

    if bindings:
        L.append("        # Externalized parameters")
        L.append("        self.parameters = {")
        for b in bindings:
            L.append(f"            {py_str(b.ext_key)}: {py_literal(b.default)},")
        L.append("        }")
    else:
        L.append("        self.parameters = {}")

    L += ["", "        # Internal components"]
    for c in sub.components:
        st = comp_class_map.get(c.instance_name) or re.sub(r"[^a-zA-Z0-9_]", "", c.comp_type)
        L.append(f"        self._{v(c.instance_name)} = {st}({py_str(c.instance_name)})")
    if sub.components:
        L.append("        self._init_child_inputs = {")
        for c in sub.components:
            cv = v(c.instance_name)
            L.append(f"            {py_str(cv)}: dict(self._{cv}.inputs),")
        L.append("        }")

    by_comp: dict[str, list[ParameterBinding]] = {}
    for b in bindings:
        by_comp.setdefault(b.comp_instance, []).append(b)
    for c in sub.components:
        comp_bindings = by_comp.get(c.instance_name, [])
        if comp_bindings:
            L.append(f"        # {c.instance_name} parameters")
            for b in comp_bindings:
                L.append(
                    f"        self._{b.comp_var}.parameters[{py_str(b.orig_name)}] = {py_literal(b.default)}"
                )

    L += [
        "",
        "    def drain_recent_events(self) -> list[dict[str, Any]]:",
        '        """Forward IRQ and StaTable state-transition events from internal components."""',
        "        events: list[dict[str, Any]] = []",
        "        for _sub in self.__dict__.values():",
        '            _drain = getattr(_sub, "drain_recent_events", None)',
        "            if callable(_drain):",
        "                _evs = _drain()",
        "                if _evs:",
        "                    events.extend(_evs)",
        "        return events",
        "",
        "    def update(self, t: float, dt: float, sim_data: SimulationData) -> None:",
        '        """Run internal simulation step."""',
    ]
    if cycle_nodes:
        joined = ", ".join(cycle_nodes)
        L.append(
            f"        # NOTE: Algebraic/feedback cycle detected among: {joined} (Jacobi 1-step delay applied)"
        )
    if bindings:
        L.append("        # Sync external parameters to internal components")
        for b in bindings:
            L.append(
                f"        self._{b.comp_var}.parameters[{py_str(b.orig_name)}] = "
                f"self.parameters.get({py_str(b.ext_key)}, {py_literal(b.default)})"
            )
    if in_maps:
        L.append("        # Feed boundary inputs (preserve internal defaults when unwired)")
        L.append('        _written_in = getattr(self.inputs, "_written", None)')
        for m in in_maps:
            inst, port = m.internal.split(".", 1)
            L.append(
                f"        if (_written_in is None or {py_str(m.external)} in _written_in) "
                f"and self.inputs.get({py_str(m.external)}) is not None:"
            )
            L.append(
                f"            self._{v(inst)}.inputs[{py_str(port)}] = self.inputs[{py_str(m.external)}]"
            )
    if sub.connections:
        L.append("        # Propagate internal connections (previous step outputs)")
        for conn in sub.connections:
            L.append(
                f"        self._{v(conn.target_instance)}.inputs[{py_str(conn.target_port)}] = "
                f"self._{v(conn.source_instance)}.outputs[{py_str(conn.source_port)}]"
            )
    if sorted_comps:
        L.append("        # Run internal components")
        for c in sorted_comps:
            L.append(f"        self._{v(c.instance_name)}.update(t, dt, sim_data)")
    if out_maps:
        L.append("        # Extract boundary outputs")
        for m in out_maps:
            inst, port = m.internal.split(".", 1)
            L.append(
                f"        self.outputs[{py_str(m.external)}] = self._{v(inst)}.outputs[{py_str(port)}]"
            )

    L += [
        "",
        "    def reset(self) -> None:",
        '        """Reset boundary I/O and internal components."""',
        "        for k in list(self.inputs.keys()):",
        "            dict.__setitem__(self.inputs, k, 0.0)",
        '        if hasattr(self.inputs, "_written"):',
        "            self.inputs._written.clear()",
        "        for k in list(self.outputs.keys()):",
        "            self.outputs[k] = 0.0",
    ]
    for c in sub.components:
        cv = v(c.instance_name)
        L.append(f"        self._{cv}.reset()")
        L.append(f"        if hasattr(self, '_init_child_inputs') and {py_str(cv)} in self._init_child_inputs:")
        L.append(f"            self._{cv}.inputs.clear()")
        L.append(f"            self._{cv}.inputs.update(self._init_child_inputs[{py_str(cv)}])")
    L += [
        "",
        "",
        "class _BoundaryInputDict(dict):",
        '    """Tracks external writes so unwired boundary inputs preserve internal defaults."""',
        "",
        "    def __init__(self) -> None:",
        "        super().__init__()",
        "        self._written: set[str] = set()",
        "",
        "    def __setitem__(self, key: str, value: Any) -> None:",
        "        super().__setitem__(key, value)",
        "        self._written.add(key)",
        "",
        "    def copy(self) -> dict[str, Any]:",
        "        return dict(self)",
    ]
    L.append("")
    return "\n".join(L)


def generate_subsystem_yaml(
    sub: SubsystemDefinition,
    bindings: list[ParameterBinding] | None = None,
    cycle_nodes: list[str] | None = None,
) -> str:
    if bindings is None:
        vn = build_var_map(sub.components)
        bindings = build_parameter_bindings(sub.components, vn)
    if cycle_nodes is None:
        _, cycle_nodes = topological_sort_with_cycles(sub.components, sub.connections)

    in_maps, out_maps = _ensure_mappings(sub)
    desc_text = sub.description.strip() if sub.description else "Exported subsystem"
    has_cycle_str = "true" if cycle_nodes else "false"
    L = [
        f"name: {yaml_quote(sub.name)}",
        f"version: {yaml_quote(sub.version)}",
        f"updated_at: {yaml_quote(sub.updated_at or utc_now_iso())}",
        f"description: {yaml_quote(desc_text)}",
        f"t_end: {sub.t_end}",
        f"has_cycle: {has_cycle_str}",
        "",
        "inputs:",
    ]
    if in_maps:
        for m in in_maps:
            L.append(f"  {yaml_quote(m.external)}: {yaml_quote(m.internal)}")
    else:
        L.append("  {}")

    L += ["", "outputs:"]
    if out_maps:
        for m in out_maps:
            L.append(f"  {yaml_quote(m.external)}: {yaml_quote(m.internal)}")
    else:
        L.append("  {}")

    L += ["", "parameters:"]
    if bindings:
        for b in bindings:
            L += [
                f"  {yaml_quote(b.ext_key)}:",
                f"    default: {yaml_quote(b.default) if isinstance(b.default, str) else ('true' if b.default is True else ('false' if b.default is False else b.default))}",
                f"    type: {b.value_type}",
                f"    component: {yaml_quote(b.comp_instance)}",
                f"    param: {yaml_quote(b.orig_name)}",
            ]
    else:
        L.append("  {}")

    meta_in = [m for m in in_maps if m.description or m.unit or m.external != m.internal]
    meta_out = [m for m in out_maps if m.description or m.unit or m.external != m.internal]
    if meta_in or meta_out:
        L += ["", "port_metadata:"]
        if meta_in:
            L.append("  inputs:")
            for m in meta_in:
                L.append(f"    {yaml_quote(m.external)}:")
                L.append(f"      internal: {yaml_quote(m.internal)}")
                if m.description:
                    L.append(f"      description: {yaml_quote(m.description)}")
                if m.unit:
                    L.append(f"      unit: {yaml_quote(m.unit)}")
        if meta_out:
            L.append("  outputs:")
            for m in meta_out:
                L.append(f"    {yaml_quote(m.external)}:")
                L.append(f"      internal: {yaml_quote(m.internal)}")
                if m.description:
                    L.append(f"      description: {yaml_quote(m.description)}")
                if m.unit:
                    L.append(f"      unit: {yaml_quote(m.unit)}")

    if sub.dependencies:
        L += ["", "dependencies:"]
        for dep in sorted(set(sub.dependencies)):
            L.append(f"  - {yaml_quote(dep)}")

    if cycle_nodes:
        L += ["", "warnings:"]
        L.append(
            f"  - {yaml_quote('Algebraic/feedback cycle detected among: ' + ', '.join(cycle_nodes))}"
        )

    if sub.history:
        L += ["", "history:"]
        for h in sub.history:
            L.append(f"  - version: {yaml_quote(h.version)}")
            L.append(f"    timestamp: {yaml_quote(h.timestamp)}")
            L.append(f"    note: {yaml_quote(h.note)}")

    L.append("")
    return "\n".join(L)


def _atomic_replace_dir(stage_dir: Path, output_dir: Path) -> None:
    """Replace output_dir atomically from stage_dir with rollback on failure."""
    output_dir.parent.mkdir(parents=True, exist_ok=True)
    backup_dir: Path | None = None
    if output_dir.exists():
        backup_dir = output_dir.parent / f".{output_dir.name}_bak_{Path(stage_dir).name}"
        if backup_dir.exists():
            shutil.rmtree(backup_dir)
        output_dir.replace(backup_dir)
    try:
        stage_dir.replace(output_dir)
    except Exception:
        if backup_dir is not None and backup_dir.exists() and not output_dir.exists():
            backup_dir.replace(output_dir)
        raise
    else:
        if backup_dir is not None and backup_dir.exists():
            shutil.rmtree(backup_dir, ignore_errors=True)


def inspect_ports(psbproj_path: Path) -> dict[str, list[str]]:
    project_json, _ = read_psbproj(psbproj_path)
    components = parse_components(project_json)
    connections = parse_connections(project_json)
    b_in, b_out = identify_boundary_ports(components, connections)
    return {"inputs": b_in, "outputs": b_out}


def _snapshot_previous_revision(output_dir: Path, stage_dir: Path, prev_ver: str) -> None:
    """Copy existing versions/ and archive current active files as versions/v<prev_ver>."""
    versions_dst = stage_dir / "versions"
    existing_versions = output_dir / "versions"
    if existing_versions.is_dir():
        shutil.copytree(existing_versions, versions_dst, dirs_exist_ok=True)

    prev_py = output_dir / "subsystem.py"
    prev_yaml = output_dir / "subsystem.yaml"
    if prev_py.is_file() and prev_yaml.is_file():
        snap_tag = f"v{prev_ver.lstrip('vV')}"
        snap_dir = versions_dst / snap_tag
        if snap_dir.exists():
            # Avoid overwriting an already archived tag by adding numeric suffix
            idx = 2
            while (versions_dst / f"{snap_tag}_{idx}").exists():
                idx += 1
            snap_dir = versions_dst / f"{snap_tag}_{idx}"
        snap_dir.mkdir(parents=True, exist_ok=True)
        for fname in ("subsystem.py", "subsystem.yaml", "source_project.psbproj", "port_map.json"):
            src_f = output_dir / fname
            if src_f.is_file():
                shutil.copy2(src_f, snap_dir / fname)


def restore_subsystem_version(output_dir: Path, version: str) -> str:
    """Restore an archived version from versions/v<version>/ into active output_dir."""
    output_dir = Path(output_dir).resolve()
    clean_ver = version.strip().lstrip("vV")
    snap_dir = output_dir / "versions" / f"v{clean_ver}"
    if not snap_dir.is_dir():
        raise FileNotFoundError(f"Snapshot for version '{version}' not found at {snap_dir}")
    snap_py = snap_dir / "subsystem.py"
    snap_yaml = snap_dir / "subsystem.yaml"
    if not snap_py.is_file() or not snap_yaml.is_file():
        raise ValueError(f"Incomplete snapshot at {snap_dir}")

    ast.parse(snap_py.read_text(encoding="utf-8"), filename="subsystem.py")

    cur_ver, cur_updated, cur_history = read_existing_version_state(output_dir)

    tmp_parent = Path(
        tempfile.mkdtemp(dir=str(output_dir.parent), prefix=f".{output_dir.name}_restore_")
    )
    stage_dir = tmp_parent / "payload"
    try:
        stage_dir.mkdir(parents=True, exist_ok=True)
        # Archive current before restoring
        if cur_ver:
            _snapshot_previous_revision(output_dir, stage_dir, cur_ver)
        elif (output_dir / "versions").is_dir():
            shutil.copytree(output_dir / "versions", stage_dir / "versions", dirs_exist_ok=True)

        for fname in ("subsystem.py", "subsystem.yaml", "source_project.psbproj", "port_map.json"):
            src_f = snap_dir / fname
            if src_f.is_file():
                shutil.copy2(src_f, stage_dir / fname)

        # Preserve full timeline and append rollback entry in restored subsystem.yaml
        restored_ver, _, restored_hist = read_existing_version_state(stage_dir)
        combined_hist = list(cur_history) if cur_history else list(restored_hist)
        combined_hist.append(
            HistoryEntry(
                version=restored_ver or clean_ver,
                timestamp=utc_now_iso(),
                note=f"Restored from v{clean_ver}",
            )
        )
        yaml_lines = (stage_dir / "subsystem.yaml").read_text(encoding="utf-8").splitlines()
        out_lines: list[str] = []
        skip_hist = False
        for line in yaml_lines:
            if not line.startswith(" ") and not line.startswith("\t"):
                skip_hist = line.strip() == "history:"
            if not skip_hist:
                out_lines.append(line)
        out_lines += ["", "history:"]
        for h in combined_hist:
            out_lines.append(f"  - version: {yaml_quote(h.version)}")
            out_lines.append(f"    timestamp: {yaml_quote(h.timestamp)}")
            out_lines.append(f"    note: {yaml_quote(h.note)}")
        (stage_dir / "subsystem.yaml").write_text("\n".join(out_lines) + "\n", encoding="utf-8")

        _atomic_replace_dir(stage_dir, output_dir)
    finally:
        if tmp_parent.exists():
            shutil.rmtree(tmp_parent, ignore_errors=True)

    print(f"[OK] Restored {output_dir.name} to version {clean_ver}")
    return clean_ver


def export_subsystem(
    psbproj_path: Path,
    name: str,
    output_dir: Path,
    description: str = "",
    port_map_data: dict[str, Any] | None = None,
    version: str = "",
    bump: str = "patch",
    changelog: str = "",
    user_components_dir: str = "",
) -> None:
    name = validate_subsystem_name(name)
    print(f"Reading: {psbproj_path}")
    project_json, file_list = read_psbproj(psbproj_path)
    components = parse_components(project_json)
    connections = parse_connections(project_json)
    print(f"  Components: {len(components)}, Connections: {len(connections)}")

    b_in, b_out = identify_boundary_ports(components, connections)
    in_maps, out_maps = build_port_mappings(b_in, b_out, port_map_data)
    ext_in = [m.external for m in in_maps]
    ext_out = [m.external for m in out_maps]
    print(f"  Boundary inputs:  {ext_in}")
    print(f"  Boundary outputs: {ext_out}")

    vn = build_var_map(components)
    bindings = build_parameter_bindings(components, vn)
    _, cycle_nodes = topological_sort_with_cycles(components, connections)
    if cycle_nodes:
        print(
            f"[WARN] Algebraic/feedback cycle detected among: {', '.join(cycle_nodes)} "
            "(Jacobi 1-step delay will be used)"
        )

    output_dir = Path(output_dir)
    prev_ver, prev_updated, prev_history = read_existing_version_state(output_dir)
    now_iso = utc_now_iso()
    if version.strip():
        target_ver = version.strip().lstrip("vV")
    elif prev_ver is not None:
        target_ver = bump_version(prev_ver, bump)
    else:
        target_ver = "1.0.0"

    history = list(prev_history)
    if prev_ver is not None and not history:
        history.append(
            HistoryEntry(
                version=prev_ver,
                timestamp=prev_updated or now_iso,
                note="Previous version",
            )
        )
    default_note = "Initial registration" if prev_ver is None else "Re-registered subsystem"
    history.append(
        HistoryEntry(
            version=target_ver,
            timestamp=now_iso,
            note=changelog.strip() or default_note,
        )
    )

    uc_dir = find_user_components_dir(output_dir, psbproj_path, user_components_dir)
    deps: list[str] = []
    for c in components:
        sn = resolve_nested_subsystem(c, uc_dir)
        if sn and sn not in deps:
            deps.append(sn)
    validate_no_recursive_dependency(name, deps, uc_dir)

    metadata = project_json.get("metadata", {})
    sub = SubsystemDefinition(
        name=name,
        version=target_ver,
        updated_at=now_iso,
        description=description.strip(),
        components=components,
        connections=connections,
        boundary_inputs=ext_in,
        boundary_outputs=ext_out,
        input_mappings=in_maps,
        output_mappings=out_maps,
        history=history,
        dependencies=deps,
        t_end=float(metadata.get("tEnd", 5.0)),
    )

    py_src = generate_subsystem_py(
        sub,
        vn=vn,
        bindings=bindings,
        cycle_nodes=cycle_nodes,
        user_components_dir=uc_dir,
    )
    yaml_src = generate_subsystem_yaml(sub, bindings=bindings, cycle_nodes=cycle_nodes)

    ast.parse(py_src, filename="subsystem.py")

    output_dir.parent.mkdir(parents=True, exist_ok=True)
    tmp_parent = Path(
        tempfile.mkdtemp(dir=str(output_dir.parent), prefix=f".{output_dir.name}_stage_")
    )
    stage_dir = tmp_parent / "payload"
    try:
        stage_dir.mkdir(parents=True, exist_ok=True)
        if prev_ver is not None:
            _snapshot_previous_revision(output_dir, stage_dir, prev_ver)

        (stage_dir / "subsystem.py").write_text(py_src, encoding="utf-8")
        (stage_dir / "subsystem.yaml").write_text(yaml_src, encoding="utf-8")

        # Save editable source project + port map for Phase 3 internal editing
        shutil.copy2(psbproj_path, stage_dir / "source_project.psbproj")
        saved_port_map = {
            "inputs": [
                {
                    "internal": m.internal,
                    "external": m.external,
                    "unit": m.unit,
                    "description": m.description,
                }
                for m in in_maps
            ],
            "outputs": [
                {
                    "internal": m.internal,
                    "external": m.external,
                    "unit": m.unit,
                    "description": m.description,
                }
                for m in out_maps
            ],
        }
        (stage_dir / "port_map.json").write_text(
            json.dumps(saved_port_map, indent=2, ensure_ascii=False), encoding="utf-8"
        )

        with zipfile.ZipFile(psbproj_path, "r") as zf:
            for n in file_list:
                if n.endswith(".py") and "generated" in n.lower():
                    bn = Path(n).name
                    if bn != "subsystem.py":
                        (stage_dir / bn).write_bytes(zf.read(n))

        _atomic_replace_dir(stage_dir, output_dir)
    finally:
        if tmp_parent.exists():
            shutil.rmtree(tmp_parent, ignore_errors=True)

    print(f'  Generated: {output_dir / "subsystem.py"}')
    print(f'\n{"=" * 52}\n Subsystem: {name} (v{target_ver})\n{"=" * 52}')
    print(f"  Description: {sub.description or '(default)'}")
    print(f"  Parameters : {[b.ext_key for b in bindings]}")
    print(f"  Inputs     : {ext_in}")
    print(f"  Outputs    : {ext_out}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Export PowerSimBuilder project as subsystem")
    parser.add_argument("project", nargs="?", default="", help="Path to .psbproj")
    parser.add_argument("--name", default="", help="Subsystem name")
    parser.add_argument("--description", default="", help="Subsystem description")
    parser.add_argument("--port-map", default="", help="JSON file or inline JSON mapping boundary ports")
    parser.add_argument("--version", default="", help="Explicit subsystem version (e.g. 1.2.0)")
    parser.add_argument("--bump", default="patch", choices=["patch", "minor", "major", "none"], help="Auto-bump mode on overwrite")
    parser.add_argument("--changelog", default="", help="Version history note")
    parser.add_argument("--restore-version", default="", help="Restore archived version into --output")
    parser.add_argument("--inspect-ports", action="store_true", help="Print boundary ports JSON and exit")
    parser.add_argument("--user-components-dir", default="", help="Path to user_components/ for resolving nested subsystems")
    parser.add_argument("--output", default="", help="Output directory")
    args = parser.parse_args()

    if args.restore_version:
        if not args.output:
            print("[ERROR] --output is required with --restore-version", file=sys.stderr)
            sys.exit(1)
        try:
            restore_subsystem_version(Path(args.output), args.restore_version)
            return
        except Exception as e:
            print(f"[ERROR] {e}", file=sys.stderr)
            sys.exit(1)

    if not args.project:
        print("[ERROR] project path is required", file=sys.stderr)
        sys.exit(1)

    pp = Path(args.project).resolve()
    if args.inspect_ports:
        try:
            print(json.dumps(inspect_ports(pp), ensure_ascii=False))
            return
        except Exception as e:
            print(f"[ERROR] {e}", file=sys.stderr)
            sys.exit(1)

    name = args.name or pp.stem
    if args.output:
        od = Path(args.output).resolve()
    else:
        rr = pp.parent
        while rr != rr.parent:
            if (rr / "PowerSimBuilder.sln").exists():
                break
            rr = rr.parent
        od = rr / "user_components" / name
    try:
        port_map_data = load_port_map(args.port_map) if args.port_map else None
        export_subsystem(
            pp,
            name,
            od,
            description=args.description,
            port_map_data=port_map_data,
            version=args.version,
            bump=args.bump,
            changelog=args.changelog,
            user_components_dir=args.user_components_dir,
        )
    except Exception as e:
        print(f"[ERROR] {e}", file=sys.stderr)
        sys.exit(1)


if __name__ == "__main__":
    main()