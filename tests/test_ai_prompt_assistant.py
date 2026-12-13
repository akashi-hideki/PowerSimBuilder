#!/usr/bin/env python3
"""Tests for tools/ai_prompt_assistant.py (Free Plan prompt builder, slimming, reply parser, Gemini fallback)."""
from __future__ import annotations

import json
import os
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
TOOLS = ROOT / "tools"
if str(TOOLS) not in sys.path:
    sys.path.insert(0, str(TOOLS))

import ai_prompt_assistant as apa  # noqa: E402


SAMPLE_COMPONENT = """class CustomPID:
    def __init__(self):
        self.inputs = {"measured": 0.0}
        self.outputs = {"control": 0.0}
        self.parameters = {"kp": 1.0, "ki": 0.1}

    def update(self, t, dt, sim_data):
        err = 100.0 - self.inputs["measured"]
        self.outputs["control"] = self.parameters["kp"] * err
"""

SAMPLE_STATABLE = """GLOBAL_VARIABLES = {
    "oven_current_temp": 25.0,
    "heater_top_duty": 0.0,
}

class MwOvenController:
    def F_StartOvenPid(self):
        # STABLE_USER_CODE_START:MwOven.F_StartOvenPid
        return 0
        # STABLE_USER_CODE_END:MwOven.F_StartOvenPid

    def F_SetTopHeaterDuty(self):
        # STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty
        self.globals["heater_top_duty"] = 50.0
        return 0
        # STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty
"""


def test_build_prompt_auto_detects_component_mode_and_ports():
    res = apa.build_prompt(SAMPLE_COMPONENT, mode="auto", goal="Add anti-windup clamp", sim_time=120.0, lang="en")
    assert res["mode_used"] == "component_logic"
    assert res["free_plan_tier"] == "compact"
    assert "measured" in res["prompt_text"]
    assert "control" in res["prompt_text"]
    assert "kp" in res["prompt_text"]
    assert "t_end = 120 s" in res["prompt_text"]
    assert "Add anti-windup clamp" in res["prompt_text"]


def test_build_prompt_auto_detects_debug_error_when_stderr_present():
    err = "Traceback (most recent call last):\nZeroDivisionError: float division by zero"
    res = apa.build_prompt(SAMPLE_COMPONENT, mode="auto", last_stderr=err, lang="ja")
    assert res["mode_used"] == "debug_error"
    assert "ZeroDivisionError" in res["prompt_text"]


def test_build_prompt_role_function_at_caret_extracts_active_marker():
    caret = next(i + 1 for i, ln in enumerate(SAMPLE_STATABLE.splitlines()) if "F_StartOvenPid" in ln and "START" in ln)
    res = apa.build_prompt(SAMPLE_STATABLE, mode="auto", caret_line=caret, lang="ja")
    assert res["mode_used"] == "role_function"
    assert res["detected_context"]["active_role"] == "MwOven.F_StartOvenPid"
    assert "# STABLE_USER_CODE_START:MwOven.F_StartOvenPid" in res["prompt_text"]
    assert "oven_current_temp" in res["prompt_text"]


def test_free_plan_context_slimming_compresses_long_scripts():
    filler = "\n".join(f"    # line {i}: x = {i}" for i in range(420))
    long_code = "import numpy as np\n\nclass HugeCtrl:\n" + filler + "\n    def target_fn(self):\n        return 42\n"
    res = apa.build_prompt(long_code, mode="component_logic", caret_line=423, slim=True, max_lines=100)
    assert res["slimming_applied"] is True
    assert "omitted for Free Plan" in res["prompt_text"]
    assert "def target_fn" in res["prompt_text"]
    assert res["free_plan_tier"] == "compact"


def test_parse_ai_reply_extracts_multiple_statable_role_blocks_and_checks_ast():
    reply = """Sure! Here are both implementations:

```python
# STABLE_USER_CODE_START:MwOven.F_StartOvenPid
self.globals["heater_top_duty"] = 100.0
return 0
# STABLE_USER_CODE_END:MwOven.F_StartOvenPid

# STABLE_USER_CODE_START:MwOven.F_SetTopHeaterDuty
duty = max(0.0, min(100.0, 200.0 - self.globals["oven_current_temp"]))
self.globals["heater_top_duty"] = duty
return 0
# STABLE_USER_CODE_END:MwOven.F_SetTopHeaterDuty
```
"""
    parsed = apa.parse_ai_reply(reply)
    assert parsed["ok"] is True
    assert parsed["apply_kind"] == "role_blocks"
    assert parsed["syntax_ok"] is True
    assert len(parsed["role_items"]) == 2
    assert parsed["role_items"][0]["func"] == "F_StartOvenPid"
    assert parsed["role_items"][1]["is_stub"] is False


def test_parse_ai_reply_detects_syntax_error_and_stub_warning():
    bad_reply = "```python\nif x > 0\n    return 1\n```"
    bad = apa.parse_ai_reply(bad_reply)
    assert bad["syntax_ok"] is False
    assert "SyntaxError" in bad["syntax_error"]

    stub_reply = "```python\npass\n```"
    stub = apa.parse_ai_reply(stub_reply)
    assert stub["syntax_ok"] is True
    assert any("stub" in w.lower() for w in stub["warnings"])


def test_parse_ai_reply_handles_psb_apply_markers_and_full_file_detection():
    snippet_reply = "Try this:\n# === PSB_APPLY_START ===\nx = max(0.0, y)\n# === PSB_APPLY_END ===\n"
    res1 = apa.parse_ai_reply(snippet_reply)
    assert res1["apply_kind"] == "snippet"
    assert res1["extracted_code"] == "x = max(0.0, y)"

    full_reply = f"Here is the fixed class:\n```python\n{SAMPLE_COMPONENT}\n```"
    res2 = apa.parse_ai_reply(full_reply)
    assert res2["apply_kind"] == "full_file"
    assert res2["syntax_ok"] is True


def test_call_gemini_api_gracefully_falls_back_when_key_missing(monkeypatch):
    monkeypatch.delenv("GEMINI_API_KEY", raising=False)
    res = apa.call_gemini_api("test prompt")
    assert res["ok"] is False
    assert res["fallback_to_free_plan_prompt"] is True
    assert "GEMINI_API_KEY" in res["error"]


def test_build_prompt_defaults_to_english_and_supports_zh():
    res_en = apa.build_prompt(SAMPLE_COMPONENT)
    assert res_en["lang"] == "en"
    assert "You are an expert" in res_en["prompt_text"]

    res_zh = apa.build_prompt(SAMPLE_COMPONENT, lang="zh")
    assert res_zh["lang"] == "zh"
    assert "PowerSimBuilder" in res_zh["prompt_text"]


def test_cli_build_prompt_and_parse_reply_roundtrip():
    script = TOOLS / "ai_prompt_assistant.py"
    p1 = subprocess.run(
        [sys.executable, str(script), "--build-prompt", "--code-stdin", "--mode", "tune_sim", "--lang", "zh"],
        input=SAMPLE_COMPONENT,
        text=True,
        capture_output=True,
        check=True,
        encoding="utf-8",
    )
    out1 = json.loads(p1.stdout)
    assert out1["mode_used"] == "tune_sim"
    assert out1["lang"] == "zh"

    reply = "```python\nself.outputs['control'] = 12.5\n```"
    p2 = subprocess.run(
        [sys.executable, str(script), "--parse-reply", "--reply-stdin"],
        input=reply,
        text=True,
        capture_output=True,
        check=True,
        encoding="utf-8",
    )
    out2 = json.loads(p2.stdout)
    assert out2["ok"] is True
    assert out2["syntax_ok"] is True
