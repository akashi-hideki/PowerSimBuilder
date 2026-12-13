#!/usr/bin/env python3
"""
Gemini API Subsystem Assistant for PowerSimBuilder.

Uses the official `google-genai` SDK (Interactions API + `gemini-4-hydrogen`)
to inspect a `.psbproj` archive and suggest:
  - A concise technical description for subsystem registration
  - Human-readable external port aliases for boundary ports
  - Parameter & control-loop engineering notes

Prerequisites:
  pip install -U google-genai
  set GEMINI_API_KEY=<your_api_key>

Usage:
  python tools/gemini_subsystem_assistant.py path/to/project.psbproj [--lang ja] [--json]
"""
from __future__ import annotations

import argparse
import json
import os
import sys
import zipfile
from pathlib import Path
from typing import Any


RESPONSE_SCHEMA: dict[str, Any] = {
    "type": "object",
    "properties": {
        "suggested_name": {"type": "string"},
        "description": {"type": "string"},
        "external_port_aliases": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {
                    "internal_port": {"type": "string"},
                    "direction": {"type": "string", "enum": ["input", "output"]},
                    "suggested_alias": {"type": "string"},
                },
                "required": ["internal_port", "direction", "suggested_alias"],
            },
        },
        "parameter_notes": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {
                    "parameter": {"type": "string"},
                    "note": {"type": "string"},
                },
                "required": ["parameter", "note"],
            },
        },
    },
    "required": [
        "suggested_name",
        "description",
        "external_port_aliases",
        "parameter_notes",
    ],
}


def summarize_psbproj(psbproj_path: Path) -> dict[str, Any]:
    """Extract compact structural summary from a .psbproj archive."""
    with zipfile.ZipFile(psbproj_path, "r") as zf:
        project_json = None
        for name in zf.namelist():
            if name.endswith(".json") and "generated" not in name.lower():
                project_json = json.loads(zf.read(name).decode("utf-8"))
                break
        if project_json is None:
            raise ValueError(f"project.json not found in {psbproj_path}")

    comps = []
    connected_in: set[tuple[str, str]] = set()
    connected_out: set[tuple[str, str]] = set()
    conns = []
    for raw in project_json.get("connections", []):
        src = raw.get("from", "")
        dst = raw.get("to", "")
        conns.append({"from": src, "to": dst})
        if "." in src:
            s_inst, s_port = src.rsplit(".", 1)
            connected_out.add((s_inst, s_port))
        if "." in dst:
            t_inst, t_port = dst.rsplit(".", 1)
            connected_in.add((t_inst, t_port))

    b_in: list[str] = []
    b_out: list[str] = []
    for raw in project_json.get("components", []):
        inst = raw.get("instanceName", "")
        desc = raw.get("descriptor", {})
        in_ports = [
            p if isinstance(p, str) else p.get("Name", p.get("name", ""))
            for p in desc.get("InputPorts", [])
        ]
        out_ports = [
            p if isinstance(p, str) else p.get("Name", p.get("name", ""))
            for p in desc.get("OutputPorts", [])
        ]
        for p in in_ports:
            if (inst, p) not in connected_in:
                b_in.append(f"{inst}.{p}")
        for p in out_ports:
            if (inst, p) not in connected_out:
                b_out.append(f"{inst}.{p}")
        comps.append({
            "instance": inst,
            "type": desc.get("Type", ""),
            "parameters": raw.get("parameters", {}),
        })

    return {
        "project_name": project_json.get("metadata", {}).get("name", psbproj_path.stem),
        "t_end": project_json.get("metadata", {}).get("tEnd", 5.0),
        "components": comps,
        "connections": conns,
        "boundary_inputs": b_in,
        "boundary_outputs": b_out,
    }


def analyze_with_gemini(summary: dict[str, Any], lang: str = "ja", model: str = "gemini-4-hydrogen") -> dict[str, Any]:
    """Call Gemini Interactions API with structured JSON output."""
    if not (os.environ.get("GEMINI_API_KEY") or os.environ.get("GOOGLE_API_KEY")):
        raise RuntimeError("GEMINI_API_KEY (or GOOGLE_API_KEY) environment variable is not set.")

    try:
        from google import genai
    except ImportError as exc:
        raise RuntimeError(
            "google-genai SDK is not installed. Run: pip install -U google-genai"
        ) from exc

    language_label = "Japanese" if lang.lower().startswith("ja") else "English"
    prompt = (
        "You are a control-systems and power-simulation engineer assisting with PowerSimBuilder.\n"
        f"Analyze the following subsystem topology and respond in {language_label} "
        "(except `suggested_name` and `suggested_alias`, which must be clean ASCII identifiers).\n"
        "- `suggested_name`: valid PascalCase Python identifier (not a Python keyword).\n"
        "- `description`: 1-2 concise sentences suitable for a component palette tooltip.\n"
        "- `external_port_aliases`: clear external signal names for each boundary input/output.\n"
        "- `parameter_notes`: short tuning/usage notes for key parameters.\n\n"
        f"Subsystem JSON:\n{json.dumps(summary, indent=2, ensure_ascii=False)}"
    )

    client = genai.Client()
    interaction = client.interactions.create(
        model=model,
        input=prompt,
        response_format={
            "type": "text",
            "mime_type": "application/json",
            "schema": RESPONSE_SCHEMA,
        },
        store=False,
    )
    if not interaction.output_text:
        raise RuntimeError("Gemini returned an empty response.")
    return json.loads(interaction.output_text)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("project", help="Path to .psbproj file")
    parser.add_argument("--lang", default="ja", help="Output language (ja or en)")
    parser.add_argument("--model", default="gemini-4-hydrogen", help="Gemini model ID")
    parser.add_argument("--json", action="store_true", help="Print raw JSON output")
    args = parser.parse_args()

    try:
        summary = summarize_psbproj(Path(args.project).resolve())
        result = analyze_with_gemini(summary, lang=args.lang, model=args.model)
    except Exception as exc:
        print(f"[ERROR] {exc}", file=sys.stderr)
        return 1

    if args.json:
        print(json.dumps(result, indent=2, ensure_ascii=False))
        return 0

    print(f"Suggested Name : {result['suggested_name']}")
    print(f"Description    : {result['description']}")
    print("\nExternal Port Alias Suggestions:")
    for p in result.get("external_port_aliases", []):
        print(f"  [{p['direction']:6}] {p['internal_port']} -> {p['suggested_alias']}")
    print("\nParameter Notes:")
    for n in result.get("parameter_notes", []):
        print(f"  - {n['parameter']}: {n['note']}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
