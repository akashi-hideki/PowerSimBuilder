#!/usr/bin/env python3
"""Standalone MCU / TIM Vendor Pack Builder, Validator & Packager for PowerSimBuilder.

Designed with Python standard library only (3.10+) so both internal engineers
creating private MCU/peripheral packs and external silicon vendors can author,
validate, package (.zip + .sha256), and install packs independently without
rebuilding or even cloning PowerSimBuilder.

Examples:
    python tools/mcu_vendor_pack_tool.py                      # Launch GUI Studio
    python tools/mcu_vendor_pack_tool.py init my_pack --pack-id acme_m4 --vendor "ACME Semi"
    python tools/mcu_vendor_pack_tool.py add-profile my_pack/mcu_vendors/acme_m4.json \
        --id acme_m4_160mhz --clock-hz 160000000 --prescaler 160
    python tools/mcu_vendor_pack_tool.py validate my_pack
    python tools/mcu_vendor_pack_tool.py package my_pack --out dist/
    python tools/mcu_vendor_pack_tool.py install dist/acme_m4_v1.0.0.zip --scope user
"""

from __future__ import annotations

import argparse
import ast
import hashlib
import json
import keyword
import os
import re
import shutil
import sys
import types
import zipfile
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Any

SAFE_ID_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_-]*$")
SAFE_PY_IDENT_RE = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")
VALID_COUNT_MODES = {"up", "up_down"}
SKIP_DIR_NAMES = {"__pycache__", ".git", ".pytest_cache", "tmp", "bin", "obj"}
SKIP_FILE_SUFFIXES = {".pyc", ".pyo", ".pdb"}


@dataclass
class ValidationIssue:
    severity: str  # "ERROR" | "WARN"
    field: str
    message: str


@dataclass
class ValidationReport:
    ok: bool
    source: str
    pack_id: str = ""
    profiles_count: int = 0
    custom_components: list[str] = field(default_factory=list)
    errors: list[ValidationIssue] = field(default_factory=list)
    warnings: list[ValidationIssue] = field(default_factory=list)

    def to_dict(self) -> dict[str, Any]:
        return {
            "ok": self.ok,
            "source": self.source,
            "pack_id": self.pack_id,
            "profiles_count": self.profiles_count,
            "custom_components": list(self.custom_components),
            "errors": [asdict(e) for e in self.errors],
            "warnings": [asdict(w) for w in self.warnings],
        }


def default_user_vendors_dir() -> Path:
    """Resolve PowerSimBuilder's shared user vendor directory."""
    env = os.environ.get("PSB_MCU_VENDORS_DIR", "").strip()
    if env:
        return Path(env)
    appdata = os.environ.get("APPDATA", "").strip()
    if appdata:
        return Path(appdata) / "PowerSimBuilder" / "mcu_vendors"
    return Path.home() / ".config" / "PowerSimBuilder" / "mcu_vendors"


def build_default_profile(
    chip_id: str = "custom_mcu_120mhz",
    display_name: str = "",
    family: str = "Custom ARM Cortex-M",
    clock_hz: float = 120_000_000.0,
    default_prescaler: int = 120,
    allowed_prescalers: list[int] | None = None,
    count_modes: list[str] | None = None,
    default_top_ticks: int = 1000,
    default_tgr_ticks: int = 500,
    adc_bits_options: list[int] | None = None,
    default_adc_period_ms: float = 1.0,
    timer_label: str = "TIM (PSC / ARR / CCR)",
    ext_irq_label: str = "EXTI",
    hal_hint: str = "Vendor HAL / StdPeriph",
) -> dict[str, Any]:
    """Create a schema-compliant McuChipProfile dictionary."""
    if not display_name:
        mhz = clock_hz / 1_000_000.0
        mhz_str = f"{mhz:g}"
        display_name = f"{family} ({mhz_str} MHz, PSC={default_prescaler})"
    return {
        "id": chip_id,
        "display_name": display_name,
        "family": family,
        "clock_hz": clock_hz,
        "default_prescaler": int(default_prescaler),
        "allowed_prescalers": list(allowed_prescalers or []),
        "count_modes": list(count_modes or ["up", "up_down"]),
        "default_top_ticks": int(default_top_ticks),
        "default_tgr_ticks": int(default_tgr_ticks),
        "adc_bits_options": list(adc_bits_options or [10, 12]),
        "default_adc_period_ms": float(default_adc_period_ms),
        "timer_label": timer_label,
        "ext_irq_label": ext_irq_label,
        "hal_hint": hal_hint,
    }


def build_default_pack(
    pack_id: str = "private_mcu_pack",
    vendor: str = "Private Silicon / Hardware Team",
    pack_version: str = "1.0.0",
    description: str = "Private standalone MCU clock, timer & interrupt profile pack.",
    homepage: str = "",
    ai_hal_hints: list[str] | None = None,
    profiles: list[dict[str, Any]] | None = None,
) -> dict[str, Any]:
    """Create a schema-compliant McuVendorPack dictionary."""
    return {
        "schema_version": 1,
        "pack_id": pack_id,
        "vendor": vendor,
        "pack_version": pack_version,
        "description": description,
        "homepage": homepage,
        "ai_hal_hints": list(ai_hal_hints or ["Vendor HAL (TIM_*, ADC_*, EXTI_*)"]),
        "profiles": list(profiles or [build_default_profile()]),
    }


PERIPHERAL_MODEL_KINDS: tuple[str, ...] = (
    "periodic_timer",
    "adc",
    "ext_irq",
    "pwm_timer",
    "input_capture",
)


def render_custom_peripheral_py(
    comp_name: str, timer_label: str = "VendorTimer", model_kind: str = "periodic_timer"
) -> str:
    """Render a standalone PowerSimBuilder custom peripheral component for the selected model kind."""
    kind = (model_kind or "periodic_timer").strip().lower()
    if kind == "adc":
        return f'''"""Custom MCU ADC peripheral '{comp_name}' for PowerSimBuilder."""

from __future__ import annotations

from typing import Any

from python_runtime.component_base import Component


class {comp_name}(Component):
    """Custom vendor A/D converter ({timer_label}, clockless interval model)."""

    def __init__(self, comp_id: str, comp_type: str = "{comp_name}") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {{
            "sample_period_ms": 10.0,
            "bits": 12,
            "v_min": 0.0,
            "v_max": 3.3,
        }}
        self.inputs = {{"vin": 0.0, "enable": 1, "trig_in": 0}}
        self.outputs = {{
            "adc_raw": 0,
            "adc_volt": 0.0,
            "eoc_irq": False,
            "sample_count": 0,
            "saturated": False,
        }}
        self._elapsed_s = 0.0
        self._sample_count = 0

    def reset(self) -> None:
        self.inputs = {{"vin": 0.0, "enable": 1, "trig_in": 0}}
        self.outputs = {{
            "adc_raw": 0,
            "adc_volt": 0.0,
            "eoc_irq": False,
            "sample_count": 0,
            "saturated": False,
        }}
        self._elapsed_s = 0.0
        self._sample_count = 0

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        # === [USER CODE HERE] ADC sampling & conversion logic ===
        self.outputs["eoc_irq"] = False
        if float(self.inputs.get("enable", 1)) < 0.5:
            return
        period_s = max(1e-6, float(self.parameters.get("sample_period_ms", 10.0)) * 1e-3)
        self._elapsed_s += max(0.0, float(dt))
        if self._elapsed_s >= period_s:
            self._elapsed_s %= period_s
            bits = max(1, min(24, int(self.parameters.get("bits", 12))))
            v_min = float(self.parameters.get("v_min", 0.0))
            v_max = float(self.parameters.get("v_max", 3.3))
            vin = float(self.inputs.get("vin", 0.0))
            levels = (1 << bits) - 1
            sat = vin < v_min or vin > v_max
            clamped = max(v_min, min(v_max, vin))
            norm = (clamped - v_min) / max(1e-12, v_max - v_min)
            raw = max(0, min(levels, int(round(norm * levels))))
            q_volt = v_min + (raw / levels) * (v_max - v_min)
            self._sample_count += 1
            self.outputs["adc_raw"] = raw
            self.outputs["adc_volt"] = q_volt
            self.outputs["saturated"] = sat
            self.outputs["sample_count"] = self._sample_count
            self.outputs["eoc_irq"] = True
'''

    if kind == "ext_irq":
        return f'''"""Custom MCU External IRQ peripheral '{comp_name}' for PowerSimBuilder."""

from __future__ import annotations

from typing import Any

from python_runtime.component_base import Component


class {comp_name}(Component):
    """Custom vendor external interrupt / EXTI ({timer_label})."""

    def __init__(self, comp_id: str, comp_type: str = "{comp_name}") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {{
            "edge": "rising",
            "threshold": 0.5,
            "debounce_ms": 0.0,
        }}
        self.inputs = {{"pin": 0.0, "irq_enable": 1, "irq_clear": 0}}
        self.outputs = {{"irq_pulse": False, "pending_flag": False, "irq_count": 0}}
        self._prev_high = False
        self._irq_count = 0
        self._last_fire_t = -1e9

    def reset(self) -> None:
        self.inputs = {{"pin": 0.0, "irq_enable": 1, "irq_clear": 0}}
        self.outputs = {{"irq_pulse": False, "pending_flag": False, "irq_count": 0}}
        self._prev_high = False
        self._irq_count = 0
        self._last_fire_t = -1e9

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        # === [USER CODE HERE] External IRQ edge/debounce logic ===
        self.outputs["irq_pulse"] = False
        if float(self.inputs.get("irq_clear", 0)) >= 0.5:
            self.outputs["pending_flag"] = False
        thr = float(self.parameters.get("threshold", 0.5))
        high = float(self.inputs.get("pin", 0.0)) >= thr
        edge = str(self.parameters.get("edge", "rising")).lower()
        triggered = (
            (edge == "rising" and high and not self._prev_high)
            or (edge == "falling" and not high and self._prev_high)
            or (edge == "both" and high != self._prev_high)
        )
        self._prev_high = high
        debounce_s = max(0.0, float(self.parameters.get("debounce_ms", 0.0)) * 1e-3)
        if triggered and float(self.inputs.get("irq_enable", 1)) >= 0.5 and (t - self._last_fire_t) >= debounce_s:
            self._last_fire_t = t
            self._irq_count += 1
            self.outputs["irq_pulse"] = True
            self.outputs["pending_flag"] = True
            self.outputs["irq_count"] = self._irq_count
'''

    if kind == "pwm_timer":
        return f'''"""Custom MCU PWM Timer peripheral '{comp_name}' for PowerSimBuilder."""

from __future__ import annotations

from typing import Any

from python_runtime.component_base import Component


class {comp_name}(Component):
    """Custom vendor complementary PWM timer ({timer_label}, clockless interval model)."""

    def __init__(self, comp_id: str, comp_type: str = "{comp_name}") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {{
            "period_ms": 1.0,
            "duty_cycle": 0.5,
            "dead_time_us": 2.0,
        }}
        self.inputs = {{"enable": 1, "duty_in": -1.0, "bkin": 0}}
        self.outputs = {{"pwm_out": 0.0, "pwm_n_out": 0.0, "uev_irq": False, "bkin_tripped": False}}
        self._phase_s = 0.0

    def reset(self) -> None:
        self.inputs = {{"enable": 1, "duty_in": -1.0, "bkin": 0}}
        self.outputs = {{"pwm_out": 0.0, "pwm_n_out": 0.0, "uev_irq": False, "bkin_tripped": False}}
        self._phase_s = 0.0

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        # === [USER CODE HERE] PWM duty / dead-time / BKIN logic ===
        self.outputs["uev_irq"] = False
        if float(self.inputs.get("bkin", 0)) >= 0.5:
            self.outputs["bkin_tripped"] = True
            self.outputs["pwm_out"] = 0.0
            self.outputs["pwm_n_out"] = 0.0
            return
        if float(self.inputs.get("enable", 1)) < 0.5:
            self.outputs["pwm_out"] = 0.0
            self.outputs["pwm_n_out"] = 0.0
            return
        period_s = max(1e-6, float(self.parameters.get("period_ms", 1.0)) * 1e-3)
        duty_in = float(self.inputs.get("duty_in", -1.0))
        duty = max(0.0, min(1.0, duty_in if duty_in >= 0.0 else float(self.parameters.get("duty_cycle", 0.5))))
        dt_s = max(0.0, float(self.parameters.get("dead_time_us", 2.0)) * 1e-6)
        self._phase_s += max(0.0, float(dt))
        if self._phase_s >= period_s:
            self._phase_s %= period_s
            self.outputs["uev_irq"] = True
        on_s = duty * period_s
        self.outputs["pwm_out"] = 1.0 if (dt_s <= self._phase_s < on_s) else 0.0
        self.outputs["pwm_n_out"] = 1.0 if (self._phase_s >= on_s + dt_s) else 0.0
'''

    if kind == "input_capture":
        return f'''"""Custom MCU Input Capture peripheral '{comp_name}' for PowerSimBuilder."""

from __future__ import annotations

from typing import Any

from python_runtime.component_base import Component


class {comp_name}(Component):
    """Custom vendor input capture timer ({timer_label})."""

    def __init__(self, comp_id: str, comp_type: str = "{comp_name}") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {{
            "edge": "rising",
            "timeout_ms": 200.0,
        }}
        self.inputs = {{"capture_in": 0.0, "enable": 1}}
        self.outputs = {{
            "captured_period_ms": 0.0,
            "captured_freq_hz": 0.0,
            "capture_irq": False,
            "stall_flag": False,
        }}
        self._prev_high = False
        self._last_edge_t: float | None = None

    def reset(self) -> None:
        self.inputs = {{"capture_in": 0.0, "enable": 1}}
        self.outputs = {{
            "captured_period_ms": 0.0,
            "captured_freq_hz": 0.0,
            "capture_irq": False,
            "stall_flag": False,
        }}
        self._prev_high = False
        self._last_edge_t = None

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        # === [USER CODE HERE] Input capture edge/period measurement ===
        self.outputs["capture_irq"] = False
        if float(self.inputs.get("enable", 1)) < 0.5:
            return
        high = float(self.inputs.get("capture_in", 0.0)) >= 0.5
        edge = str(self.parameters.get("edge", "rising")).lower()
        hit = (edge == "rising" and high and not self._prev_high) or (
            edge == "falling" and not high and self._prev_high
        )
        self._prev_high = high
        if hit:
            if self._last_edge_t is not None and t > self._last_edge_t:
                per_s = t - self._last_edge_t
                self.outputs["captured_period_ms"] = per_s * 1e3
                self.outputs["captured_freq_hz"] = 1.0 / per_s
            self._last_edge_t = t
            self.outputs["capture_irq"] = True
            self.outputs["stall_flag"] = False
        elif self._last_edge_t is not None:
            timeout_s = max(1e-6, float(self.parameters.get("timeout_ms", 200.0)) * 1e-3)
            self.outputs["stall_flag"] = (t - self._last_edge_t) > timeout_s
'''

    return f'''"""Custom MCU peripheral '{comp_name}' for PowerSimBuilder."""

from __future__ import annotations

from typing import Any

from python_runtime.component_base import Component


class {comp_name}(Component):
    """Custom vendor timer/peripheral component ({timer_label}, clockless interval model)."""

    def __init__(self, comp_id: str, comp_type: str = "{comp_name}") -> None:
        super().__init__(comp_id, comp_type)
        self.parameters = {{
            "period_ms": 10.0,
            "trigger_mode": "periodic",
        }}
        self.inputs = {{"enable": 1, "trig_in": 0}}
        self.outputs = {{"irq_pulse": False, "tick_count": 0, "active": False}}
        self._elapsed_s = 0.0
        self._tick_count = 0

    def reset(self) -> None:
        self.inputs = {{"enable": 1, "trig_in": 0}}
        self.outputs = {{"irq_pulse": False, "tick_count": 0, "active": False}}
        self._elapsed_s = 0.0
        self._tick_count = 0

    def update(self, t: float, dt: float, sim_data: Any) -> None:
        # === [USER CODE HERE] Periodic timer / IRQ logic ===
        self.outputs["irq_pulse"] = False
        enabled = float(self.inputs.get("enable", 1)) >= 0.5
        self.outputs["active"] = enabled
        if not enabled:
            return
        period_s = max(1e-6, float(self.parameters.get("period_ms", 10.0)) * 1e-3)
        self._elapsed_s += max(0.0, float(dt))
        if self._elapsed_s >= period_s:
            self._elapsed_s %= period_s
            self._tick_count += 1
            self.outputs["irq_pulse"] = True
        self.outputs["tick_count"] = self._tick_count
'''


def render_custom_peripheral_yaml(
    comp_name: str, vendor: str, model_kind: str = "periodic_timer"
) -> str:
    """Render subsystem.yaml metadata matching PowerSimBuilder's scanner for the selected model kind."""
    kind = (model_kind or "periodic_timer").strip().lower()
    io_map: dict[str, tuple[list[str], list[str]]] = {
        "adc": (["vin", "enable", "trig_in"], ["adc_raw", "adc_volt", "eoc_irq", "sample_count", "saturated"]),
        "ext_irq": (["pin", "irq_enable", "irq_clear"], ["irq_pulse", "pending_flag", "irq_count"]),
        "pwm_timer": (["enable", "duty_in", "bkin"], ["pwm_out", "pwm_n_out", "uev_irq", "bkin_tripped"]),
        "input_capture": (["capture_in", "enable"], ["captured_period_ms", "captured_freq_hz", "capture_irq", "stall_flag"]),
        "periodic_timer": (["enable", "trig_in"], ["irq_pulse", "tick_count", "active"]),
    }
    ins, outs = io_map.get(kind, io_map["periodic_timer"])
    in_lines = "".join(f"  - {p}\n" for p in ins)
    out_lines = "".join(f"  - {p}\n" for p in outs)
    return (
        f"name: {comp_name}\n"
        "version: 1.0.0\n"
        f"vendor: {json.dumps(vendor, ensure_ascii=False)}\n"
        f"description: Custom vendor peripheral component ({comp_name}, {kind})\n"
        "category: MCU Peripherals\n"
        f"inputs:\n{in_lines}"
        f"outputs:\n{out_lines}"
    )


def _strip_json_comments_and_trailing_commas(raw: str) -> str:
    """Best-effort tolerance matching C# JsonCommentHandling.Skip & AllowTrailingCommas."""
    lines = []
    for line in raw.splitlines():
        stripped = line.lstrip()
        if stripped.startswith("//"):
            continue
        lines.append(line)
    cleaned = "\n".join(lines)
    cleaned = re.sub(r",(\s*[}\]])", r"\1", cleaned)
    return cleaned


def load_pack_json_text(raw: str) -> dict[str, Any]:
    """Parse pack JSON text (strict first, then comment/trailing-comma fallback)."""
    text = raw.lstrip("\ufeff")
    try:
        data = json.loads(text)
    except json.JSONDecodeError:
        data = json.loads(_strip_json_comments_and_trailing_commas(text))
    if not isinstance(data, dict):
        raise ValueError("Top-level JSON value must be an object.")
    return data


def validate_pack_dict(data: Any, source: str = "<memory>") -> ValidationReport:
    """Validate an McuVendorPack dictionary against McuVendorPackLoader.cs rules."""
    rep = ValidationReport(ok=False, source=source)
    if not isinstance(data, dict):
        rep.errors.append(ValidationIssue("ERROR", "$", "Pack JSON root must be an object."))
        return rep

    sv = data.get("schema_version")
    if sv is None:
        rep.warnings.append(
            ValidationIssue("WARN", "schema_version", "Missing schema_version; expected 1.")
        )
    elif sv != 1:
        rep.warnings.append(
            ValidationIssue("WARN", "schema_version", f"schema_version={sv}; expected 1.")
        )

    pack_id = str(data.get("pack_id", "") or "").strip()
    rep.pack_id = pack_id
    if not pack_id:
        rep.errors.append(ValidationIssue("ERROR", "pack_id", "pack_id is required."))
    elif not SAFE_ID_RE.match(pack_id):
        rep.errors.append(
            ValidationIssue(
                "ERROR",
                "pack_id",
                f"Invalid pack_id '{pack_id}'; must match ^[A-Za-z_][A-Za-z0-9_-]*$.",
            )
        )

    vendor = str(data.get("vendor", "") or "").strip()
    if not vendor:
        rep.errors.append(ValidationIssue("ERROR", "vendor", "vendor display name is required."))

    profiles = data.get("profiles")
    if not isinstance(profiles, list) or len(profiles) == 0:
        rep.errors.append(
            ValidationIssue(
                "ERROR",
                "profiles",
                "profiles must be a non-empty array (C# loader skips empty packs).",
            )
        )
        return rep

    seen_ids: set[str] = set()
    for idx, prof in enumerate(profiles):
        prefix = f"profiles[{idx}]"
        if not isinstance(prof, dict):
            rep.errors.append(ValidationIssue("ERROR", prefix, "Profile entry must be an object."))
            continue

        cid = str(prof.get("id", "") or "").strip()
        if not cid:
            rep.errors.append(ValidationIssue("ERROR", f"{prefix}.id", "Profile id is required."))
        else:
            if not SAFE_ID_RE.match(cid):
                rep.warnings.append(
                    ValidationIssue(
                        "WARN",
                        f"{prefix}.id",
                        f"Profile id '{cid}' should match ^[A-Za-z_][A-Za-z0-9_-]*$.",
                    )
                )
            key = cid.lower()
            if key in seen_ids:
                rep.errors.append(
                    ValidationIssue("ERROR", f"{prefix}.id", f"Duplicate profile id '{cid}'.")
                )
            seen_ids.add(key)

        clk = prof.get("clock_hz")
        if not isinstance(clk, (int, float)) or isinstance(clk, bool) or float(clk) <= 0:
            rep.errors.append(
                ValidationIssue(
                    "ERROR", f"{prefix}.clock_hz", f"clock_hz must be > 0 (got {clk!r})."
                )
            )

        psc = prof.get("default_prescaler")
        if not isinstance(psc, int) or isinstance(psc, bool) or psc < 1:
            rep.errors.append(
                ValidationIssue(
                    "ERROR",
                    f"{prefix}.default_prescaler",
                    f"default_prescaler must be integer >= 1 (got {psc!r}).",
                )
            )

        allowed = prof.get("allowed_prescalers", [])
        if allowed is not None:
            if not isinstance(allowed, list) or any(
                not isinstance(x, int) or isinstance(x, bool) or x < 1 for x in allowed
            ):
                rep.errors.append(
                    ValidationIssue(
                        "ERROR",
                        f"{prefix}.allowed_prescalers",
                        "allowed_prescalers must be a list of positive integers.",
                    )
                )
            elif (
                len(allowed) > 0
                and isinstance(psc, int)
                and not isinstance(psc, bool)
                and psc not in allowed
            ):
                rep.warnings.append(
                    ValidationIssue(
                        "WARN",
                        f"{prefix}.allowed_prescalers",
                        f"default_prescaler={psc} is not listed in allowed_prescalers={allowed}.",
                    )
                )

        cmodes = prof.get("count_modes", ["up", "up_down"])
        if not isinstance(cmodes, list) or len(cmodes) == 0:
            rep.errors.append(
                ValidationIssue(
                    "ERROR", f"{prefix}.count_modes", "count_modes must be a non-empty list."
                )
            )
        else:
            bad = [m for m in cmodes if m not in VALID_COUNT_MODES]
            if bad:
                rep.errors.append(
                    ValidationIssue(
                        "ERROR",
                        f"{prefix}.count_modes",
                        f"Unsupported count_modes {bad}; allowed: {sorted(VALID_COUNT_MODES)}.",
                    )
                )

        top = prof.get("default_top_ticks", 1000)
        if not isinstance(top, int) or isinstance(top, bool) or top < 1:
            rep.errors.append(
                ValidationIssue(
                    "ERROR", f"{prefix}.default_top_ticks", "default_top_ticks must be >= 1."
                )
            )
        tgr = prof.get("default_tgr_ticks", 500)
        if not isinstance(tgr, int) or isinstance(tgr, bool) or tgr < 0:
            rep.errors.append(
                ValidationIssue(
                    "ERROR", f"{prefix}.default_tgr_ticks", "default_tgr_ticks must be >= 0."
                )
            )
        elif isinstance(top, int) and top >= 1 and tgr > top:
            rep.warnings.append(
                ValidationIssue(
                    "WARN",
                    f"{prefix}.default_tgr_ticks",
                    f"default_tgr_ticks={tgr} exceeds default_top_ticks={top}.",
                )
            )

        adc_bits = prof.get("adc_bits_options", [10, 12])
        if not isinstance(adc_bits, list) or any(
            not isinstance(b, int) or isinstance(b, bool) or b < 1 or b > 24 for b in adc_bits
        ):
            rep.errors.append(
                ValidationIssue(
                    "ERROR", f"{prefix}.adc_bits_options", "adc_bits_options must be ints in 1..24."
                )
            )

        adc_ms = prof.get("default_adc_period_ms", 1.0)
        if not isinstance(adc_ms, (int, float)) or isinstance(adc_ms, bool) or float(adc_ms) <= 0:
            rep.warnings.append(
                ValidationIssue(
                    "WARN",
                    f"{prefix}.default_adc_period_ms",
                    f"default_adc_period_ms should be > 0 (got {adc_ms!r}).",
                )
            )

    rep.profiles_count = len(profiles)
    rep.ok = len(rep.errors) == 0
    return rep


def _install_fallback_component_base() -> None:
    """Provide minimal Component base shim when running completely outside PowerSimBuilder."""
    if "python_runtime.component_base" in sys.modules:
        return
    try:
        import python_runtime.component_base  # noqa: F401

        return
    except ImportError:
        pass

    repo_src = Path(__file__).resolve().parent.parent / "src"
    if repo_src.is_dir() and str(repo_src) not in sys.path:
        sys.path.insert(0, str(repo_src))
        try:
            import python_runtime.component_base  # noqa: F401

            return
        except ImportError:
            pass

    pkg = types.ModuleType("python_runtime")
    base_mod = types.ModuleType("python_runtime.component_base")

    class Component:
        def __init__(self, comp_id: str, comp_type: str = "") -> None:
            self.comp_id = comp_id
            self.comp_type = comp_type or self.__class__.__name__
            self.inputs: dict[str, Any] = {}
            self.outputs: dict[str, Any] = {}
            self.parameters: dict[str, Any] = {}

        def reset(self) -> None:
            pass

        def update(self, t: float, dt: float, sim_data: Any) -> None:
            pass

    base_mod.Component = Component  # type: ignore[attr-defined]
    pkg.component_base = base_mod  # type: ignore[attr-defined]
    sys.modules["python_runtime"] = pkg
    sys.modules["python_runtime.component_base"] = base_mod


def validate_custom_component_source(
    comp_name: str, source_text: str, field_prefix: str = "user_components"
) -> list[ValidationIssue]:
    """Validate component identifier, AST syntax, class signature, and update() dry-run."""
    issues: list[ValidationIssue] = []
    loc = f"{field_prefix}/{comp_name}/subsystem.py"

    if not SAFE_PY_IDENT_RE.match(comp_name) or keyword.iskeyword(comp_name):
        issues.append(
            ValidationIssue(
                "ERROR",
                loc,
                f"Invalid component identifier '{comp_name}'; must be a non-keyword Python name.",
            )
        )
        return issues

    try:
        tree = ast.parse(source_text, filename=loc)
    except SyntaxError as exc:
        issues.append(ValidationIssue("ERROR", loc, f"Python SyntaxError: {exc}"))
        return issues

    class_names = [node.name for node in tree.body if isinstance(node, ast.ClassDef)]
    if comp_name not in class_names:
        issues.append(
            ValidationIssue(
                "ERROR",
                loc,
                f"Missing required class '{comp_name}(Component)' definition.",
            )
        )
        return issues

    _install_fallback_component_base()
    mod_name = f"_psb_vp_check_{comp_name}"
    mod = types.ModuleType(mod_name)
    try:
        exec(compile(tree, loc, "exec"), mod.__dict__)
        cls = getattr(mod, comp_name)
        inst = cls(comp_name)
        if not isinstance(getattr(inst, "inputs", None), dict):
            issues.append(ValidationIssue("ERROR", loc, "Component must define dict self.inputs."))
        if not isinstance(getattr(inst, "outputs", None), dict):
            issues.append(ValidationIssue("ERROR", loc, "Component must define dict self.outputs."))
        if not isinstance(getattr(inst, "parameters", None), dict):
            issues.append(
                ValidationIssue("ERROR", loc, "Component must define dict self.parameters.")
            )
        inst.update(0.0, 0.001, {})
        if hasattr(inst, "reset"):
            inst.reset()
    except Exception as exc:
        issues.append(ValidationIssue("ERROR", loc, f"Runtime contract check failed: {exc}"))
    return issues


def _find_workspace_pack_files(root: Path) -> tuple[list[Path], dict[str, Path]]:
    """Find pack JSON files and user_components/*/subsystem.py inside a workspace directory."""
    json_files: list[Path] = []
    mcu_dir = root / "mcu_vendors"
    if mcu_dir.is_dir():
        json_files.extend(sorted(mcu_dir.glob("*.json")))
    json_files.extend(sorted(root.glob("*.json")))

    comp_dirs: dict[str, Path] = {}
    uc_dir = root / "user_components"
    if uc_dir.is_dir():
        for child in sorted(uc_dir.iterdir()):
            if child.is_dir() and not child.name.startswith("."):
                comp_dirs[child.name] = child
    return json_files, comp_dirs


def validate_target(target: Path) -> ValidationReport:
    """Validate a .json file, .zip archive, or standalone pack workspace directory."""
    target = Path(target)
    if not target.exists():
        return ValidationReport(
            ok=False,
            source=str(target),
            errors=[ValidationIssue("ERROR", "path", f"Path not found: {target}")],
        )

    if target.is_file() and target.suffix.lower() == ".json":
        try:
            data = load_pack_json_text(target.read_text(encoding="utf-8"))
        except Exception as exc:
            return ValidationReport(
                ok=False,
                source=str(target),
                errors=[ValidationIssue("ERROR", "json", f"Invalid JSON: {exc}")],
            )
        return validate_pack_dict(data, str(target))

    if target.is_file() and target.suffix.lower() == ".zip":
        return _validate_zip_target(target)

    if target.is_dir():
        return _validate_dir_target(target)

    return ValidationReport(
        ok=False,
        source=str(target),
        errors=[ValidationIssue("ERROR", "path", f"Unsupported target type: {target}")],
    )


def _validate_zip_target(zip_path: Path) -> ValidationReport:
    rep = ValidationReport(ok=False, source=str(zip_path))
    json_entries: list[tuple[str, str]] = []
    comp_subsystems: dict[str, str] = {}

    try:
        with zipfile.ZipFile(zip_path, "r") as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                norm = info.filename.replace("\\", "/").lstrip("/")
                if ".." in norm.split("/") or os.path.isabs(info.filename):
                    rep.errors.append(
                        ValidationIssue(
                            "ERROR", info.filename, "Unsafe archive path traversal entry."
                        )
                    )
                    continue
                low = norm.lower()
                if low.endswith(".json") and ("/" not in norm or low.startswith("mcu_vendors/")):
                    json_entries.append((norm, zf.read(info).decode("utf-8-sig")))
                elif low.startswith("user_components/"):
                    parts = [p for p in norm[len("user_components/") :].split("/") if p]
                    if len(parts) >= 2 and parts[1].lower() == "subsystem.py":
                        comp_subsystems[parts[0]] = zf.read(info).decode("utf-8-sig")
    except zipfile.BadZipFile as exc:
        rep.errors.append(ValidationIssue("ERROR", "zip", f"Corrupt ZIP archive: {exc}"))
        return rep

    if not json_entries and not comp_subsystems:
        rep.errors.append(
            ValidationIssue(
                "ERROR",
                "zip",
                "ZIP has neither root/mcu_vendors/*.json nor user_components/*/subsystem.py.",
            )
        )
        return rep

    for entry_name, raw_json in json_entries:
        try:
            data = load_pack_json_text(raw_json)
            sub_rep = validate_pack_dict(data, f"{zip_path}!/{entry_name}")
            if not rep.pack_id:
                rep.pack_id = sub_rep.pack_id
            rep.profiles_count += sub_rep.profiles_count
            rep.errors.extend(sub_rep.errors)
            rep.warnings.extend(sub_rep.warnings)
        except Exception as exc:
            rep.errors.append(ValidationIssue("ERROR", entry_name, f"Invalid JSON: {exc}"))

    for comp_name, src in comp_subsystems.items():
        rep.custom_components.append(comp_name)
        rep.errors.extend(validate_custom_component_source(comp_name, src))

    rep.ok = len(rep.errors) == 0
    return rep


def _validate_dir_target(dir_path: Path) -> ValidationReport:
    rep = ValidationReport(ok=False, source=str(dir_path))
    json_files, comp_dirs = _find_workspace_pack_files(dir_path)
    if not json_files and not comp_dirs:
        rep.errors.append(
            ValidationIssue(
                "ERROR",
                str(dir_path),
                "Directory contains neither mcu_vendors/*.json/*.json nor user_components/*.",
            )
        )
        return rep

    for jf in json_files:
        sub_rep = validate_target(jf)
        if not rep.pack_id:
            rep.pack_id = sub_rep.pack_id
        rep.profiles_count += sub_rep.profiles_count
        rep.errors.extend(sub_rep.errors)
        rep.warnings.extend(sub_rep.warnings)

    for comp_name, comp_dir in comp_dirs.items():
        rep.custom_components.append(comp_name)
        sub_py = comp_dir / "subsystem.py"
        if not sub_py.is_file():
            rep.errors.append(
                ValidationIssue(
                    "ERROR",
                    f"user_components/{comp_name}",
                    "Missing subsystem.py inside component directory.",
                )
            )
            continue
        rep.errors.extend(
            validate_custom_component_source(comp_name, sub_py.read_text(encoding="utf-8-sig"))
        )

    rep.ok = len(rep.errors) == 0
    return rep


def scaffold_workspace(
    out_dir: Path,
    pack_id: str,
    vendor: str,
    pack_version: str = "1.0.0",
    chip_id: str = "",
    family: str = "Custom MCU",
    clock_hz: float = 120_000_000.0,
    prescaler: int = 120,
    timer_label: str = "TIM (PSC / ARR / CCR)",
    ext_irq_label: str = "EXTI",
    hal_hint: str = "Vendor HAL / StdPeriph",
    custom_component: str = "",
    overwrite: bool = False,
) -> Path:
    """Create a standalone editable vendor pack workspace directory."""
    if not SAFE_ID_RE.match(pack_id):
        raise ValueError(f"Invalid pack_id '{pack_id}'; must match ^[A-Za-z_][A-Za-z0-9_-]*$.")
    if custom_component and (
        not SAFE_PY_IDENT_RE.match(custom_component) or keyword.iskeyword(custom_component)
    ):
        raise ValueError(
            f"Invalid custom component name '{custom_component}'; must be a Python identifier."
        )

    out_dir = Path(out_dir)
    json_path = out_dir / "mcu_vendors" / f"{pack_id}.json"
    if json_path.exists() and not overwrite:
        raise FileExistsError(f"Pack already exists: {json_path} (pass --overwrite to replace)")

    effective_chip_id = chip_id or f"{pack_id}_default"
    prof = build_default_profile(
        chip_id=effective_chip_id,
        family=family,
        clock_hz=clock_hz,
        default_prescaler=prescaler,
        timer_label=timer_label,
        ext_irq_label=ext_irq_label,
        hal_hint=hal_hint,
    )
    pack = build_default_pack(
        pack_id=pack_id,
        vendor=vendor,
        pack_version=pack_version,
        ai_hal_hints=[hal_hint] if hal_hint else None,
        profiles=[prof],
    )

    json_path.parent.mkdir(parents=True, exist_ok=True)
    json_path.write_text(json.dumps(pack, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")

    if custom_component:
        comp_dir = out_dir / "user_components" / custom_component
        comp_dir.mkdir(parents=True, exist_ok=True)
        (comp_dir / "subsystem.py").write_text(
            render_custom_peripheral_py(custom_component, timer_label), encoding="utf-8"
        )
        (comp_dir / "subsystem.yaml").write_text(
            render_custom_peripheral_yaml(custom_component, vendor), encoding="utf-8"
        )

    readme_path = out_dir / "README_VENDOR_PACK.txt"
    if not readme_path.exists() or overwrite:
        readme_path.write_text(
            f"PowerSimBuilder Standalone MCU Vendor Pack: {pack_id} ({vendor})\n"
            "1. Validate:  python mcu_vendor_pack_tool.py validate .\n"
            "2. Package:   python mcu_vendor_pack_tool.py package . --out dist\n"
            "3. Install:   python mcu_vendor_pack_tool.py install dist --scope user\n"
            "   Or open PowerSimBuilder -> MCU Wizard -> Import Vendor Pack (.json/.zip)...\n",
            encoding="utf-8",
        )
    return json_path


def add_profile_to_json(json_path: Path, profile: dict[str, Any], replace: bool = False) -> int:
    """Add or update a profile in a vendor pack JSON file; returns total profiles count."""
    json_path = Path(json_path)
    if json_path.is_dir():
        json_files, _ = _find_workspace_pack_files(json_path)
        if not json_files:
            raise FileNotFoundError(f"No vendor pack JSON found in {json_path}")
        json_path = json_files[0]

    data = load_pack_json_text(json_path.read_text(encoding="utf-8"))
    profiles = list(data.get("profiles") or [])
    new_id = str(profile.get("id", "")).strip()

    idx = next(
        (i for i, p in enumerate(profiles) if str(p.get("id", "")).lower() == new_id.lower()), -1
    )
    if idx >= 0:
        if not replace:
            raise ValueError(f"Profile id '{new_id}' already exists (pass --replace to overwrite).")
        profiles[idx] = profile
    else:
        profiles.append(profile)

    data["profiles"] = profiles
    rep = validate_pack_dict(data, str(json_path))
    if not rep.ok:
        msgs = "; ".join(f"{e.field}: {e.message}" for e in rep.errors)
        raise ValueError(f"Validation failed: {msgs}")

    json_path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return len(profiles)


def package_vendor_pack(
    source: Path, out_dir: Path, zip_name: str = ""
) -> tuple[Path, Path, ValidationReport]:
    """Validate source (.json or workspace dir) and create distributable .zip + .sha256."""
    source = Path(source)
    rep = validate_target(source)
    if not rep.ok:
        msgs = "; ".join(f"{e.field}: {e.message}" for e in rep.errors)
        raise ValueError(f"Cannot package invalid vendor pack: {msgs}")

    json_files: list[Path] = []
    comp_dirs: dict[str, Path] = {}
    if source.is_file() and source.suffix.lower() == ".json":
        json_files = [source]
    elif source.is_dir():
        json_files, comp_dirs = _find_workspace_pack_files(source)
    else:
        raise ValueError(f"Source for packaging must be a .json file or workspace dir: {source}")

    first_pack = load_pack_json_text(json_files[0].read_text(encoding="utf-8"))
    pack_id = str(first_pack.get("pack_id") or json_files[0].stem)
    pack_ver = str(first_pack.get("pack_version") or "1.0.0").strip() or "1.0.0"

    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    stem = zip_name or f"{pack_id}_v{pack_ver}"
    if not stem.lower().endswith(".zip"):
        stem += ".zip"
    zip_path = out_dir / stem

    with zipfile.ZipFile(zip_path, "w", compression=zipfile.ZIP_DEFLATED) as zf:
        seen_arcnames: set[str] = set()
        for jf in json_files:
            arc = f"mcu_vendors/{jf.name}"
            if arc not in seen_arcnames:
                zf.write(jf, arc)
                seen_arcnames.add(arc)
        for comp_name, comp_dir in comp_dirs.items():
            for file_path in sorted(comp_dir.rglob("*")):
                if not file_path.is_file():
                    continue
                if any(part in SKIP_DIR_NAMES for part in file_path.parts):
                    continue
                if file_path.suffix.lower() in SKIP_FILE_SUFFIXES:
                    continue
                rel = file_path.relative_to(comp_dir).as_posix()
                arc = f"user_components/{comp_name}/{rel}"
                if arc not in seen_arcnames:
                    zf.write(file_path, arc)
                    seen_arcnames.add(arc)

    sha_hex = hashlib.sha256(zip_path.read_bytes()).hexdigest()
    sha_path = Path(str(zip_path) + ".sha256")
    sha_path.write_text(f"{sha_hex}  {zip_path.name}\n", encoding="utf-8")

    zip_rep = validate_target(zip_path)
    return zip_path, sha_path, zip_rep


def install_vendor_pack(
    source: Path,
    scope: str = "user",
    project_dir: Path | None = None,
    overwrite: bool = True,
    dry_run: bool = False,
) -> dict[str, Any]:
    """Install a validated .json, .zip, or workspace dir into user shared or project folder."""
    source = Path(source)
    rep = validate_target(source)
    if not rep.ok:
        msgs = "; ".join(f"{e.field}: {e.message}" for e in rep.errors)
        raise ValueError(f"Validation failed: {msgs}")

    target_uc: Path | None = None
    if scope == "project":
        if project_dir is None:
            raise ValueError("--project directory is required when --scope=project.")
        target_vendors = Path(project_dir) / "mcu_vendors"
        target_uc = Path(project_dir) / "user_components"
    elif scope == "user":
        target_vendors = default_user_vendors_dir()
        target_uc = Path(project_dir) / "user_components" if project_dir else None
    else:
        raise ValueError(f"Unsupported scope '{scope}'; expected 'user' or 'project'.")

    installed_packs: list[str] = []
    installed_components: list[str] = []

    if source.is_file() and source.suffix.lower() == ".json":
        data = load_pack_json_text(source.read_text(encoding="utf-8"))
        pid = str(data.get("pack_id") or source.stem)
        dest = target_vendors / f"{pid}.json"
        if not dry_run:
            target_vendors.mkdir(parents=True, exist_ok=True)
            if dest.exists() and not overwrite:
                raise FileExistsError(f"Pack already installed: {dest}")
            shutil.copy2(source, dest)
        installed_packs.append(str(dest))
    elif source.is_file() and source.suffix.lower() == ".zip":
        with zipfile.ZipFile(source, "r") as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                norm = info.filename.replace("\\", "/").lstrip("/")
                if ".." in norm.split("/") or os.path.isabs(info.filename):
                    continue
                low = norm.lower()
                if low.endswith(".json") and ("/" not in norm or low.startswith("mcu_vendors/")):
                    raw = zf.read(info).decode("utf-8-sig")
                    data = load_pack_json_text(raw)
                    pid = str(data.get("pack_id") or Path(norm).stem)
                    dest = target_vendors / f"{pid}.json"
                    if not dry_run:
                        target_vendors.mkdir(parents=True, exist_ok=True)
                        if dest.exists() and not overwrite:
                            continue
                        dest.write_text(raw, encoding="utf-8")
                    installed_packs.append(str(dest))
                elif target_uc is not None and low.startswith("user_components/"):
                    parts = [p for p in norm[len("user_components/") :].split("/") if p]
                    if len(parts) < 2:
                        continue
                    comp_name = parts[0]
                    if not SAFE_PY_IDENT_RE.match(comp_name) or keyword.iskeyword(comp_name):
                        continue
                    dest_file = (target_uc / Path(*parts)).resolve()
                    uc_resolved = target_uc.resolve()
                    if uc_resolved not in dest_file.parents:
                        continue
                    if not dry_run:
                        dest_file.parent.mkdir(parents=True, exist_ok=True)
                        if dest_file.exists() and not overwrite:
                            continue
                        dest_file.write_bytes(zf.read(info))
                    if comp_name not in installed_components:
                        installed_components.append(comp_name)
    elif source.is_dir():
        json_files, comp_dirs = _find_workspace_pack_files(source)
        for jf in json_files:
            res = install_vendor_pack(
                jf, scope=scope, project_dir=project_dir, overwrite=overwrite, dry_run=dry_run
            )
            installed_packs.extend(res["installed_packs"])
        if target_uc is not None:
            for comp_name, comp_dir in comp_dirs.items():
                if not dry_run:
                    shutil.copytree(comp_dir, target_uc / comp_name, dirs_exist_ok=overwrite)
                installed_components.append(comp_name)

    return {
        "ok": True,
        "scope": scope,
        "dry_run": dry_run,
        "installed_packs": installed_packs,
        "installed_components": installed_components,
    }


def launch_gui_studio(initial_json: Path | None = None) -> int:
    """Launch standalone Tkinter MCU Vendor Pack Studio GUI."""
    try:
        import tkinter as tk
        from tkinter import filedialog, messagebox, scrolledtext, ttk
    except ImportError as exc:
        print(f"[ERROR] Tkinter is not available in this Python installation: {exc}")
        return 1

    root = tk.Tk()
    root.title("PowerSimBuilder MCU / TIM Vendor Pack Studio (Standalone)")
    root.geometry("1180x820")
    root.minsize(920, 660)

    state: dict[str, Any] = {
        "pack": build_default_pack(),
        "current_file": str(initial_json) if initial_json else "",
    }
    if initial_json and initial_json.is_file():
        state["pack"] = load_pack_json_text(initial_json.read_text(encoding="utf-8"))

    var_pack_id = tk.StringVar(value=state["pack"].get("pack_id", ""))
    var_vendor = tk.StringVar(value=state["pack"].get("vendor", ""))
    var_version = tk.StringVar(value=state["pack"].get("pack_version", "1.0.0"))
    var_hal_hints = tk.StringVar(value=", ".join(state["pack"].get("ai_hal_hints", [])))
    var_desc = tk.StringVar(value=state["pack"].get("description", ""))

    # --- Compact 1-Row Top Summary Bar ---
    top_bar = ttk.Frame(root, padding=(10, 6, 10, 2))
    top_bar.pack(fill="x")
    ttk.Label(top_bar, text="Pack ID:", font=("Segoe UI", 9, "bold")).pack(side="left", padx=(0, 3))
    ttk.Entry(top_bar, textvariable=var_pack_id, width=22).pack(side="left", padx=(0, 10))
    ttk.Label(top_bar, text="Vendor:", font=("Segoe UI", 9, "bold")).pack(side="left", padx=(0, 3))
    ttk.Entry(top_bar, textvariable=var_vendor, width=24).pack(side="left", padx=(0, 10))
    ttk.Label(top_bar, text="Ver:").pack(side="left", padx=(0, 3))
    ttk.Entry(top_bar, textvariable=var_version, width=8).pack(side="left", padx=(0, 10))

    # --- Main 2-Tab Notebook (Python Editor is Tab 1 / Primary View) ---
    notebook = ttk.Notebook(root)
    notebook.pack(fill="both", expand=True, padx=8, pady=(2, 4))

    tab_editor = ttk.Frame(notebook, padding=4)
    tab_profiles = ttk.Frame(notebook, padding=6)
    notebook.add(tab_editor, text="  1. Peripheral Devices & Python Editor  ")
    notebook.add(tab_profiles, text="  2. MCU Pack & Profiles  ")

    # --- Tab 2: Metadata & Chip Profiles (compactly tucked away) ---
    meta_lf = ttk.LabelFrame(tab_profiles, text="Vendor Pack Metadata (schema_version: 1)", padding=8)
    meta_lf.pack(fill="x", padx=4, pady=4)

    def _add_labeled(parent: Any, r: int, c: int, lbl: str, var: tk.StringVar, w: int = 28) -> None:
        ttk.Label(parent, text=lbl).grid(row=r, column=c * 2, sticky="w", padx=4, pady=2)
        ttk.Entry(parent, textvariable=var, width=w).grid(
            row=r, column=c * 2 + 1, sticky="ew", padx=4, pady=2
        )

    _add_labeled(meta_lf, 0, 0, "Pack ID:", var_pack_id, 26)
    _add_labeled(meta_lf, 0, 1, "Vendor / Team:", var_vendor, 30)
    _add_labeled(meta_lf, 0, 2, "Version:", var_version, 12)
    _add_labeled(meta_lf, 1, 0, "AI HAL Hints:", var_hal_hints, 26)
    _add_labeled(meta_lf, 1, 1, "Description:", var_desc, 44)
    meta_lf.columnconfigure(1, weight=1)
    meta_lf.columnconfigure(3, weight=2)

    mid_pane = ttk.Panedwindow(tab_profiles, orient="horizontal")
    mid_pane.pack(fill="both", expand=True, padx=4, pady=4)

    left_f = ttk.LabelFrame(mid_pane, text="Chip Profiles", padding=6)
    mid_pane.add(left_f, weight=1)

    lb_profiles = tk.Listbox(left_f, exportselection=False, width=30)
    lb_profiles.pack(fill="both", expand=True, pady=(0, 6))

    right_f = ttk.LabelFrame(mid_pane, text="Selected Chip / Timer Profile", padding=8)
    mid_pane.add(right_f, weight=2)

    p_vars: dict[str, tk.StringVar] = {
        "id": tk.StringVar(),
        "display_name": tk.StringVar(),
        "family": tk.StringVar(),
        "clock_hz": tk.StringVar(value="120000000"),
        "default_prescaler": tk.StringVar(value="120"),
        "allowed_prescalers": tk.StringVar(value="1, 2, 4, 8, 16, 32, 64, 120, 240"),
        "count_modes": tk.StringVar(value="up, up_down"),
        "default_top_ticks": tk.StringVar(value="1000"),
        "default_tgr_ticks": tk.StringVar(value="500"),
        "adc_bits_options": tk.StringVar(value="10, 12"),
        "default_adc_period_ms": tk.StringVar(value="1.0"),
        "timer_label": tk.StringVar(value="TIM (PSC / ARR / CCR)"),
        "ext_irq_label": tk.StringVar(value="EXTI"),
        "hal_hint": tk.StringVar(),
    }

    fields_order = [
        ("id", "Chip ID:"),
        ("display_name", "Display Name:"),
        ("family", "Family:"),
        ("clock_hz", "Clock PCLK (Hz):"),
        ("default_prescaler", "Default Prescaler:"),
        ("allowed_prescalers", "Allowed Prescalers (CSV):"),
        ("count_modes", "Count Modes (CSV):"),
        ("default_top_ticks", "Default TOP (ARR):"),
        ("default_tgr_ticks", "Default TGR (CCR):"),
        ("adc_bits_options", "ADC Bits (CSV):"),
        ("default_adc_period_ms", "ADC Period (ms):"),
        ("timer_label", "Timer Register Label:"),
        ("ext_irq_label", "Ext IRQ Label:"),
        ("hal_hint", "HAL Hint:"),
    ]
    for r, (k, label) in enumerate(fields_order):
        ttk.Label(right_f, text=label).grid(row=r, column=0, sticky="w", padx=4, pady=2)
        ttk.Entry(right_f, textvariable=p_vars[k], width=42).grid(
            row=r, column=1, sticky="ew", padx=4, pady=2
        )
    right_f.columnconfigure(1, weight=1)

    # --- Tab 1: Bundled Peripheral Devices & Full-Featured Python Code Editor ---
    comp_lf = ttk.Frame(tab_editor)
    comp_lf.pack(fill="both", expand=True)

    bundled_devices: list[dict[str, str]] = [
        {
            "name": "VendorAdc",
            "kind": "adc",
            "code": render_custom_peripheral_py("VendorAdc", model_kind="adc"),
        },
        {
            "name": "VendorExtIrq",
            "kind": "ext_irq",
            "code": render_custom_peripheral_py("VendorExtIrq", model_kind="ext_irq"),
        },
    ]
    selected_dev_idx: dict[str, int] = {"idx": 0}

    dev_pane = ttk.PanedWindow(comp_lf, orient="horizontal")
    dev_pane.pack(fill="both", expand=True)

    dev_left = ttk.Frame(dev_pane, width=300)
    dev_right = ttk.Frame(dev_pane)
    dev_pane.add(dev_left, weight=1)
    dev_pane.add(dev_right, weight=3)

    lb_devices = tk.Listbox(dev_left, height=7, exportselection=False)
    lb_devices.pack(fill="both", expand=True, pady=(0, 4))

    add_row = ttk.Frame(dev_left)
    add_row.pack(fill="x", pady=2)
    var_comp_name = tk.StringVar(value="VendorPwmTimer")
    var_model_kind = tk.StringVar(value="pwm_timer")
    ttk.Entry(add_row, textvariable=var_comp_name, width=16).pack(side="left", padx=(0, 4))
    ttk.Combobox(
        add_row,
        textvariable=var_model_kind,
        values=list(PERIPHERAL_MODEL_KINDS),
        state="readonly",
        width=13,
    ).pack(side="left")

    dev_btns = ttk.Frame(dev_left)
    dev_btns.pack(fill="x", pady=2)

    # Code Outline (class / def jump list, matching PythonEditorForm)
    ttk.Label(dev_left, text="Code Outline (click to jump):", font=("Segoe UI", 8, "bold")).pack(
        anchor="w", pady=(8, 2)
    )
    lb_outline = tk.Listbox(dev_left, height=10, exportselection=False, font=("Consolas", 9))
    lb_outline.pack(fill="both", expand=True)
    outline_lines: list[int] = []

    def _on_outline_select(_event: Any = None) -> None:
        sel = lb_outline.curselection()
        if not sel:
            return
        idx = int(sel[0])
        if 0 <= idx < len(outline_lines):
            ln = outline_lines[idx]
            code_editor.mark_set("insert", f"{ln}.0")
            code_editor.see(f"{ln}.0")
            code_editor.focus_set()
            _update_line_numbers_and_highlight()

    lb_outline.bind("<<ListboxSelect>>", _on_outline_select)

    code_toolbar = ttk.Frame(dev_right)
    code_toolbar.pack(fill="x", pady=(0, 2))
    lbl_editing_dev = ttk.Label(code_toolbar, text="Editing: VendorAdc (adc)", font=("Segoe UI", 9, "bold"))
    lbl_editing_dev.pack(side="left", padx=4)
    lbl_cursor_pos = ttk.Label(code_toolbar, text="Ln 1, Col 1", foreground="#555555")
    lbl_cursor_pos.pack(side="left", padx=(12, 4))

    # Find & Replace bar (toggled by Ctrl+F / Ctrl+H)
    find_bar = ttk.Frame(dev_right)
    var_find = tk.StringVar(value="")
    var_replace = tk.StringVar(value="")
    ttk.Label(find_bar, text="Find:").pack(side="left", padx=2)
    ent_find = ttk.Entry(find_bar, textvariable=var_find, width=20)
    ent_find.pack(side="left", padx=2)
    ttk.Label(find_bar, text="Replace:").pack(side="left", padx=(6, 2))
    ent_replace = ttk.Entry(find_bar, textvariable=var_replace, width=20)
    ent_replace.pack(side="left", padx=2)

    editor_frame = ttk.Frame(dev_right)
    editor_frame.pack(fill="both", expand=True)

    line_nums = tk.Text(
        editor_frame,
        width=7,
        padx=4,
        takefocus=0,
        border=0,
        background="#F0F0F0",
        foreground="#555555",
        font=("Consolas", 10),
        state="disabled",
        wrap="none",
        cursor="hand2",
    )
    line_nums.pack(side="left", fill="y")
    folded_headers: set[int] = set()

    v_scroll = ttk.Scrollbar(editor_frame, orient="vertical")
    h_scroll = ttk.Scrollbar(dev_right, orient="horizontal")

    code_editor = tk.Text(
        editor_frame,
        height=18,
        font=("Consolas", 10),
        wrap="none",
        undo=True,
        maxundo=-1,
        tabs=("4c",),
        yscrollcommand=v_scroll.set,
        xscrollcommand=h_scroll.set,
    )
    code_editor.pack(side="left", fill="both", expand=True)
    v_scroll.pack(side="right", fill="y")
    h_scroll.pack(fill="x")

    def _on_editor_yscroll(*args: Any) -> None:
        v_scroll.set(*args)
        line_nums.yview_moveto(args[0])

    def _on_vscroll(*args: Any) -> None:
        code_editor.yview(*args)
        line_nums.yview(*args)

    code_editor.configure(yscrollcommand=_on_editor_yscroll)
    v_scroll.configure(command=_on_vscroll)
    h_scroll.configure(command=code_editor.xview)

    # Syntax highlighting tags (matching PowerSimBuilder PythonEditorForm)
    code_editor.tag_configure("py_kw", foreground="#0000CC", font=("Consolas", 10, "bold"))
    code_editor.tag_configure("py_str", foreground="#008000")
    code_editor.tag_configure("py_comment", foreground="#6A737D", font=("Consolas", 10, "italic"))
    code_editor.tag_configure("py_num", foreground="#795E26")
    code_editor.tag_configure("py_self", foreground="#8B4513")
    code_editor.tag_configure("py_def", foreground="#006688", font=("Consolas", 10, "bold"))
    code_editor.tag_configure("cur_line", background="#EEF5FF")
    code_editor.tag_configure("find_hit", background="#FFE58F")
    code_editor.tag_configure("indent_1", background="#F7F9FC")
    code_editor.tag_configure("indent_2", background="#EDF2F8")
    code_editor.tag_configure("indent_3", background="#E3EBF4")
    code_editor.tag_configure("user_zone", background="#FFF8D6", foreground="#7A5200", font=("Consolas", 10, "bold"))
    code_editor.tag_configure("folded", elide=True)

    _py_kw_re = re.compile(
        r"\b(from|import|as|class|def|return|if|elif|else|for|while|in|not|and|or|try|except|finally|with|pass|break|continue|True|False|None)\b"
    )
    _py_def_re = re.compile(r"\b(?:def|class)\s+([A-Za-z_][A-Za-z0-9_]*)")
    _py_self_re = re.compile(r"\bself\b")
    _py_num_re = re.compile(r"\b\d+(?:\.\d+)?(?:e[+-]?\d+)?\b", re.IGNORECASE)
    _py_str_re = re.compile(r'("""[\s\S]*?"""|\'\'\'[\s\S]*?\'\'\'|"[^"\n]*"|\'[^\'\n]*\')')
    _py_cmt_re = re.compile(r"#[^\n]*")

    def _find_block_end(lines: list[str], hdr_ln: int) -> int:
        hdr_indent = len(lines[hdr_ln - 1]) - len(lines[hdr_ln - 1].lstrip(" "))
        end_ln = hdr_ln
        for ln in range(hdr_ln + 1, len(lines) + 1):
            raw = lines[ln - 1]
            if not raw.strip():
                end_ln = ln
                continue
            ind = len(raw) - len(raw.lstrip(" "))
            if ind > hdr_indent:
                end_ln = ln
            else:
                break
        return end_ln

    def _toggle_fold_at_header(hdr_ln: int) -> None:
        lines = code_editor.get("1.0", "end-1c").splitlines()
        if not (1 <= hdr_ln <= len(lines)):
            return
        if not lines[hdr_ln - 1].lstrip().startswith(("def ", "class ")):
            return
        end_ln = _find_block_end(lines, hdr_ln)
        if end_ln <= hdr_ln:
            return
        body_start = f"{hdr_ln + 1}.0"
        body_end = f"{end_ln}.end+1c"
        if hdr_ln in folded_headers:
            code_editor.tag_remove("folded", body_start, body_end)
            folded_headers.discard(hdr_ln)
            log_msg(f"[INFO] Unfolded block at line {hdr_ln}..{end_ln}")
        else:
            code_editor.tag_add("folded", body_start, body_end)
            folded_headers.add(hdr_ln)
            log_msg(f"[INFO] Folded block at line {hdr_ln}..{end_ln}")
        _update_line_numbers_and_highlight()

    def _on_gutter_click(event: Any) -> str:
        idx_str = line_nums.index(f"@0,{event.y}")
        clicked_ln = int(idx_str.split(".")[0])
        _toggle_fold_at_header(clicked_ln)
        return "break"

    line_nums.bind("<Button-1>", _on_gutter_click)

    def _update_line_numbers_and_highlight(_event: Any = None) -> None:
        text = code_editor.get("1.0", "end-1c")
        raw_lines = text.splitlines() if text else [""]
        n_lines = max(1, len(raw_lines))
        gutter_rows: list[str] = []
        for i in range(1, n_lines + 1):
            stripped = raw_lines[i - 1].lstrip() if i - 1 < len(raw_lines) else ""
            if stripped.startswith(("def ", "class ")):
                mark = "+" if i in folded_headers else "-"
            else:
                mark = " "
            gutter_rows.append(f"{i:>3} {mark}")
        line_nums.configure(state="normal")
        line_nums.delete("1.0", "end")
        line_nums.insert("1.0", "\n".join(gutter_rows))
        line_nums.configure(state="disabled")
        line_nums.yview_moveto(code_editor.yview()[0])

        for tag in ("py_kw", "py_str", "py_comment", "py_num", "py_self", "py_def", "cur_line", "indent_1", "indent_2", "indent_3", "user_zone"):
            code_editor.tag_remove(tag, "1.0", "end")

        # Highlight indent levels (4-space visual guides) & [USER CODE HERE] markers
        for idx_ln, raw_ln in enumerate(text.splitlines(), start=1):
            lead = len(raw_ln) - len(raw_ln.lstrip(" "))
            if lead >= 4:
                for lvl in range(min(3, lead // 4)):
                    c0 = lvl * 4
                    c1 = c0 + 4
                    code_editor.tag_add(f"indent_{lvl + 1}", f"{idx_ln}.{c0}", f"{idx_ln}.{c1}")
            if "[USER CODE HERE]" in raw_ln:
                code_editor.tag_add("user_zone", f"{idx_ln}.0", f"{idx_ln}.end+1c")

        # Highlight current line
        cur_idx = code_editor.index("insert")
        cur_ln, cur_col = cur_idx.split(".")
        lbl_cursor_pos.configure(text=f"Ln {cur_ln}, Col {int(cur_col) + 1}")
        code_editor.tag_add("cur_line", f"{cur_ln}.0", f"{cur_ln}.end+1c")

        def _apply_re(pattern: re.Pattern[str], tag: str, group: int = 0) -> None:
            for m in pattern.finditer(text):
                code_editor.tag_add(tag, f"1.0+{m.start(group)}c", f"1.0+{m.end(group)}c")

        _apply_re(_py_kw_re, "py_kw")
        _apply_re(_py_def_re, "py_def", 1)
        _apply_re(_py_self_re, "py_self")
        _apply_re(_py_num_re, "py_num")
        _apply_re(_py_str_re, "py_str")
        _apply_re(_py_cmt_re, "py_comment")

        # Refresh Code Outline (class / def)
        new_outline: list[tuple[int, str]] = []
        for idx_ln, raw_ln in enumerate(text.splitlines(), start=1):
            stripped = raw_ln.strip()
            if stripped.startswith("class ") or stripped.startswith("def "):
                label = stripped.split(":", 1)[0]
                prefix = "  " if stripped.startswith("def ") else ""
                new_outline.append((idx_ln, f"{prefix}{label}  (:{idx_ln})"))
        if [x[0] for x in new_outline] != outline_lines or lb_outline.size() != len(new_outline):
            outline_lines.clear()
            lb_outline.delete(0, "end")
            for ln_no, lbl_txt in new_outline:
                outline_lines.append(ln_no)
                lb_outline.insert("end", lbl_txt)

    def _on_tab(_event: Any) -> str:
        try:
            s_start = code_editor.index("sel.first linestart")
            s_end = code_editor.index("sel.last lineend")
            start_ln = int(s_start.split(".")[0])
            end_ln = int(s_end.split(".")[0])
            for ln in range(start_ln, end_ln + 1):
                code_editor.insert(f"{ln}.0", "    ")
        except tk.TclError:
            code_editor.insert("insert", "    ")
        _update_line_numbers_and_highlight()
        return "break"

    def _on_shift_tab(_event: Any) -> str:
        try:
            s_start = code_editor.index("sel.first linestart")
            s_end = code_editor.index("sel.last lineend")
        except tk.TclError:
            s_start = code_editor.index("insert linestart")
            s_end = code_editor.index("insert lineend")
        start_ln = int(s_start.split(".")[0])
        end_ln = int(s_end.split(".")[0])
        for ln in range(start_ln, end_ln + 1):
            line_txt = code_editor.get(f"{ln}.0", f"{ln}.4")
            if line_txt == "    ":
                code_editor.delete(f"{ln}.0", f"{ln}.4")
            elif line_txt.startswith("\t"):
                code_editor.delete(f"{ln}.0", f"{ln}.1")
        _update_line_numbers_and_highlight()
        return "break"

    def _on_toggle_comment(_event: Any = None) -> str:
        try:
            s_start = code_editor.index("sel.first linestart")
            s_end = code_editor.index("sel.last lineend")
        except tk.TclError:
            s_start = code_editor.index("insert linestart")
            s_end = code_editor.index("insert lineend")
        start_ln = int(s_start.split(".")[0])
        end_ln = int(s_end.split(".")[0])
        lines_txt = [code_editor.get(f"{ln}.0", f"{ln}.end") for ln in range(start_ln, end_ln + 1)]
        all_commented = all(lt.lstrip().startswith("#") for lt in lines_txt if lt.strip())
        for ln in range(start_ln, end_ln + 1):
            lt = code_editor.get(f"{ln}.0", f"{ln}.end")
            if not lt.strip():
                continue
            if all_commented:
                idx_hash = lt.find("#")
                if idx_hash >= 0:
                    del_len = 2 if lt[idx_hash : idx_hash + 2] == "# " else 1
                    code_editor.delete(f"{ln}.{idx_hash}", f"{ln}.{idx_hash + del_len}")
            else:
                code_editor.insert(f"{ln}.0", "# ")
        _update_line_numbers_and_highlight()
        return "break"

    def _on_duplicate_line(_event: Any = None) -> str:
        cur_ln = int(code_editor.index("insert").split(".")[0])
        lt = code_editor.get(f"{cur_ln}.0", f"{cur_ln}.end")
        code_editor.insert(f"{cur_ln}.end", "\n" + lt)
        code_editor.mark_set("insert", f"{cur_ln + 1}.0")
        _update_line_numbers_and_highlight()
        return "break"

    def _on_move_line(delta: int) -> str:
        cur_ln = int(code_editor.index("insert").split(".")[0])
        total_ln = int(code_editor.index("end-1c").split(".")[0])
        target = cur_ln + delta
        if target < 1 or target > total_ln:
            return "break"
        cur_txt = code_editor.get(f"{cur_ln}.0", f"{cur_ln}.end")
        tgt_txt = code_editor.get(f"{target}.0", f"{target}.end")
        code_editor.delete(f"{cur_ln}.0", f"{cur_ln}.end")
        code_editor.insert(f"{cur_ln}.0", tgt_txt)
        code_editor.delete(f"{target}.0", f"{target}.end")
        code_editor.insert(f"{target}.0", cur_txt)
        code_editor.mark_set("insert", f"{target}.0")
        _update_line_numbers_and_highlight()
        return "break"

    def _do_replace_one() -> None:
        needle = var_find.get()
        if not needle:
            return
        pos = code_editor.search(needle, "insert", stopindex="end", nocase=True)
        if pos:
            end_pos = f"{pos}+{len(needle)}c"
            code_editor.delete(pos, end_pos)
            code_editor.insert(pos, var_replace.get())
            _update_line_numbers_and_highlight()

    def _do_replace_all() -> None:
        needle = var_find.get()
        if not needle:
            return
        txt = code_editor.get("1.0", "end-1c")
        cnt = txt.count(needle)
        if cnt > 0:
            code_editor.delete("1.0", "end")
            code_editor.insert("1.0", txt.replace(needle, var_replace.get()))
            _update_line_numbers_and_highlight()
            log_msg(f"[INFO] Replaced {cnt} occurrence(s) of '{needle}'.")

    def _on_return(_event: Any) -> str:
        line_start = code_editor.index("insert linestart")
        line_text = code_editor.get(line_start, "insert")
        indent = re.match(r"^[ \t]*", line_text).group(0) if line_text else ""
        if line_text.rstrip().endswith(":"):
            indent += "    "
        code_editor.insert("insert", "\n" + indent)
        _update_line_numbers_and_highlight()
        return "break"

    def _do_find(_event: Any = None) -> None:
        code_editor.tag_remove("find_hit", "1.0", "end")
        needle = var_find.get()
        if not needle:
            return
        pos = code_editor.search(needle, "insert+1c", stopindex="end", nocase=True)
        if not pos:
            pos = code_editor.search(needle, "1.0", stopindex="end", nocase=True)
        if pos:
            end_pos = f"{pos}+{len(needle)}c"
            code_editor.tag_add("find_hit", pos, end_pos)
            code_editor.mark_set("insert", pos)
            code_editor.see(pos)

    ttk.Button(find_bar, text="Next", command=_do_find).pack(side="left", padx=2)
    ttk.Button(find_bar, text="Replace", command=_do_replace_one).pack(side="left", padx=2)
    ttk.Button(find_bar, text="All", command=_do_replace_all).pack(side="left", padx=2)
    ttk.Button(find_bar, text="×", width=3, command=find_bar.pack_forget).pack(side="left", padx=2)
    ent_find.bind("<Return>", _do_find)

    def _toggle_find(_event: Any = None) -> str:
        if find_bar.winfo_ismapped():
            find_bar.pack_forget()
        else:
            find_bar.pack(fill="x", before=editor_frame, pady=(0, 2))
            ent_find.focus_set()
        return "break"

    code_editor.bind("<KeyRelease>", _update_line_numbers_and_highlight)
    code_editor.bind("<ButtonRelease-1>", _update_line_numbers_and_highlight)
    code_editor.bind("<Tab>", _on_tab)
    code_editor.bind("<Shift-Tab>", _on_shift_tab)
    code_editor.bind("<Return>", _on_return)
    code_editor.bind("<Control-f>", _toggle_find)
    code_editor.bind("<Control-h>", _toggle_find)
    code_editor.bind("<Control-slash>", _on_toggle_comment)
    code_editor.bind("<Control-d>", _on_duplicate_line)
    code_editor.bind("<Alt-Up>", lambda _e: _on_move_line(-1))
    code_editor.bind("<Alt-Down>", lambda _e: _on_move_line(1))
    code_editor.bind("<Control-s>", lambda _e: (on_apply_code(), "break")[1])

    def _save_editor_to_selected() -> None:
        idx = selected_dev_idx["idx"]
        if 0 <= idx < len(bundled_devices):
            bundled_devices[idx]["code"] = code_editor.get("1.0", "end-1c") + "\n"

    def _refresh_device_list(select_idx: int = 0) -> None:
        lb_devices.delete(0, "end")
        for d in bundled_devices:
            lb_devices.insert("end", f"{d['name']}  [{d['kind']}]")
        if bundled_devices:
            idx = max(0, min(len(bundled_devices) - 1, select_idx))
            selected_dev_idx["idx"] = idx
            lb_devices.selection_set(idx)
            d = bundled_devices[idx]
            lbl_editing_dev.configure(text=f"Editing: {d['name']} ({d['kind']})")
            code_editor.delete("1.0", "end")
            code_editor.insert("1.0", d["code"])
            _update_line_numbers_and_highlight()
        else:
            selected_dev_idx["idx"] = -1
            lbl_editing_dev.configure(text="(No devices bundled)")
            code_editor.delete("1.0", "end")
            _update_line_numbers_and_highlight()

    def on_select_device(_event: Any = None) -> None:
        sel = lb_devices.curselection()
        if not sel:
            return
        _save_editor_to_selected()
        idx = int(sel[0])
        selected_dev_idx["idx"] = idx
        d = bundled_devices[idx]
        lbl_editing_dev.configure(text=f"Editing: {d['name']} ({d['kind']})")
        code_editor.delete("1.0", "end")
        code_editor.insert("1.0", d["code"])
        _update_line_numbers_and_highlight()

    lb_devices.bind("<<ListboxSelect>>", on_select_device)

    def on_add_device() -> None:
        _save_editor_to_selected()
        cname = var_comp_name.get().strip()
        kind = var_model_kind.get().strip() or "periodic_timer"
        if not cname or not cname.isidentifier():
            messagebox.showerror("Invalid Name", "Device class name must be a valid Python identifier (e.g. VendorAdc).")
            return
        if any(d["name"] == cname for d in bundled_devices):
            messagebox.showwarning("Duplicate", f"Device '{cname}' is already in the bundle.")
            return
        bundled_devices.append(
            {"name": cname, "kind": kind, "code": render_custom_peripheral_py(cname, model_kind=kind)}
        )
        _refresh_device_list(len(bundled_devices) - 1)
        log_msg(f"[INFO] Added peripheral device '{cname}' ({kind}).")

    def on_del_device() -> None:
        idx = selected_dev_idx["idx"]
        if 0 <= idx < len(bundled_devices):
            removed = bundled_devices.pop(idx)
            _refresh_device_list(max(0, idx - 1))
            log_msg(f"[INFO] Removed peripheral device '{removed['name']}'.")

    def on_add_typical_mcu_set() -> None:
        _save_editor_to_selected()
        typical = [
            ("VendorAdc", "adc"),
            ("VendorExtIrq", "ext_irq"),
            ("VendorPwmTimer", "pwm_timer"),
            ("VendorSysTick", "periodic_timer"),
        ]
        added = 0
        for cname, kind in typical:
            if not any(d["name"] == cname for d in bundled_devices):
                bundled_devices.append(
                    {"name": cname, "kind": kind, "code": render_custom_peripheral_py(cname, model_kind=kind)}
                )
                added += 1
        _refresh_device_list(len(bundled_devices) - 1)
        log_msg(f"[INFO] Added {added} typical MCU peripheral device(s) (total: {len(bundled_devices)}).")

    def on_apply_code() -> None:
        _save_editor_to_selected()
        idx = selected_dev_idx["idx"]
        if 0 <= idx < len(bundled_devices):
            log_msg(f"[OK] Saved Python code for '{bundled_devices[idx]['name']}'.")

    def on_reset_code() -> None:
        idx = selected_dev_idx["idx"]
        if 0 <= idx < len(bundled_devices):
            d = bundled_devices[idx]
            d["code"] = render_custom_peripheral_py(d["name"], model_kind=d["kind"])
            code_editor.delete("1.0", "end")
            code_editor.insert("1.0", d["code"])
            _update_line_numbers_and_highlight()
            log_msg(f"[INFO] Reset '{d['name']}' to default '{d['kind']}' template.")

    def on_syntax_check() -> None:
        _save_editor_to_selected()
        idx = selected_dev_idx["idx"]
        if not (0 <= idx < len(bundled_devices)):
            return
        d = bundled_devices[idx]
        try:
            compile(d["code"], f"{d['name']}.py", "exec")
            log_msg(f"[PASS] Syntax OK: {d['name']}/subsystem.py")
        except SyntaxError as exc:
            log_msg(f"[ERROR] SyntaxError in {d['name']}.py line {exc.lineno}: {exc.msg}")
            messagebox.showerror("Python Syntax Error", f"Line {exc.lineno}: {exc.msg}")

    ttk.Button(dev_btns, text="+ Add", command=on_add_device).pack(side="left", padx=2)
    ttk.Button(dev_btns, text="- Remove", command=on_del_device).pack(side="left", padx=2)
    ttk.Button(dev_btns, text="+ Typical MCU Set (4)", command=on_add_typical_mcu_set).pack(side="left", padx=2)

    def on_test_run() -> None:
        _save_editor_to_selected()
        idx = selected_dev_idx["idx"]
        if not (0 <= idx < len(bundled_devices)):
            return
        d = bundled_devices[idx]
        cname = d["name"]
        try:
            class _StubComponent:
                def __init__(self, comp_id: str, comp_type: str = "") -> None:
                    self.comp_id = comp_id
                    self.comp_type = comp_type
                    self.parameters: dict[str, Any] = {}
                    self.inputs: dict[str, Any] = {}
                    self.outputs: dict[str, Any] = {}

            import types

            stub_mod = types.ModuleType("python_runtime.component_base")
            stub_mod.Component = _StubComponent  # type: ignore[attr-defined]
            orig_pr = sys.modules.get("python_runtime")
            orig_cb = sys.modules.get("python_runtime.component_base")
            if orig_cb is None:
                sys.modules["python_runtime"] = types.ModuleType("python_runtime")
                sys.modules["python_runtime.component_base"] = stub_mod
            try:
                ns: dict[str, Any] = {}
                exec(compile(d["code"], f"{cname}.py", "exec"), ns)
                cls = ns.get(cname)
                if cls is None:
                    raise ValueError(f"Class '{cname}' not found in subsystem.py")
                inst = cls("test_0")
                for step in range(100):
                    t = step * 0.001
                    if "vin" in inst.inputs:
                        inst.inputs["vin"] = 1.65
                    if "pin" in inst.inputs:
                        inst.inputs["pin"] = 1.0 if (step % 20) >= 10 else 0.0
                    if "capture_in" in inst.inputs:
                        inst.inputs["capture_in"] = 1.0 if (step % 20) >= 10 else 0.0
                    inst.update(t, 0.001, None)
                log_msg(f"[TEST RUN OK] {cname} (100ms, dt=1ms) -> outputs={inst.outputs}")
            finally:
                if orig_cb is None:
                    sys.modules.pop("python_runtime.component_base", None)
                    if orig_pr is None:
                        sys.modules.pop("python_runtime", None)
        except Exception as exc:
            log_msg(f"[TEST RUN FAIL] {cname}: {exc}")
            messagebox.showerror("Test Run Failed", str(exc))

    def on_copy_ai_prompt() -> None:
        _save_editor_to_selected()
        idx = selected_dev_idx["idx"]
        if not (0 <= idx < len(bundled_devices)):
            return
        d = bundled_devices[idx]
        prompt = (
            f"You are editing a PowerSimBuilder custom MCU peripheral component (`{d['name']}`, kind=`{d['kind']}`).\n"
            "Contract: subclass `python_runtime.component_base.Component`, define `self.parameters`, `self.inputs`, `self.outputs`, "
            "`reset(self)`, and `update(self, t: float, dt: float, sim_data: Any)`.\n\n"
            f"Current `subsystem.py`:\n```python\n{d['code']}```\n\n"
            "Please help me modify this peripheral behavior as follows:\n- "
        )
        root.clipboard_clear()
        root.clipboard_append(prompt)
        log_msg(f"[OK] Copied AI prompt for '{d['name']}' to clipboard.")

    def on_fold_toggle() -> None:
        cur_ln = int(code_editor.index("insert").split(".")[0])
        lines = code_editor.get("1.0", "end-1c").splitlines()
        if not (1 <= cur_ln <= len(lines)):
            return
        hdr_ln = cur_ln
        while hdr_ln >= 1 and not lines[hdr_ln - 1].lstrip().startswith(("def ", "class ")):
            hdr_ln -= 1
        if hdr_ln >= 1:
            _toggle_fold_at_header(hdr_ln)

    def on_unfold_all() -> None:
        code_editor.tag_remove("folded", "1.0", "end")
        folded_headers.clear()
        _update_line_numbers_and_highlight()
        log_msg("[INFO] Unfolded all code blocks.")

    ttk.Button(code_toolbar, text="Reset", command=on_reset_code).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="AI Prompt", command=on_copy_ai_prompt).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Test Run", command=on_test_run).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Unfold All", command=on_unfold_all).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Fold", command=on_fold_toggle).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Find/Replace", command=_toggle_find).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Syntax", command=on_syntax_check).pack(side="right", padx=2)
    ttk.Button(code_toolbar, text="Apply (Ctrl+S)", command=on_apply_code).pack(side="right", padx=2)

    _refresh_device_list(0)

    # --- Log / Validation Output ---
    log_box = scrolledtext.ScrolledText(root, height=7, state="disabled")
    log_box.pack(fill="x", padx=10, pady=(2, 6))

    def log_msg(text: str) -> None:
        log_box.configure(state="normal")
        log_box.insert("end", text.rstrip() + "\n")
        log_box.see("end")
        log_box.configure(state="disabled")

    def sync_meta_to_pack() -> dict[str, Any]:
        p = state["pack"]
        p["schema_version"] = 1
        p["pack_id"] = var_pack_id.get().strip()
        p["vendor"] = var_vendor.get().strip()
        p["pack_version"] = var_version.get().strip() or "1.0.0"
        p["description"] = var_desc.get().strip()
        p["ai_hal_hints"] = [x.strip() for x in var_hal_hints.get().split(",") if x.strip()]
        return p

    def _parse_int_csv(raw: str) -> list[int]:
        return [int(x.strip()) for x in raw.split(",") if x.strip()]

    def _form_to_profile() -> dict[str, Any]:
        return {
            "id": p_vars["id"].get().strip(),
            "display_name": p_vars["display_name"].get().strip(),
            "family": p_vars["family"].get().strip(),
            "clock_hz": float(p_vars["clock_hz"].get() or 72_000_000),
            "default_prescaler": int(float(p_vars["default_prescaler"].get() or 1)),
            "allowed_prescalers": _parse_int_csv(p_vars["allowed_prescalers"].get()),
            "count_modes": [x.strip() for x in p_vars["count_modes"].get().split(",") if x.strip()],
            "default_top_ticks": int(float(p_vars["default_top_ticks"].get() or 1000)),
            "default_tgr_ticks": int(float(p_vars["default_tgr_ticks"].get() or 500)),
            "adc_bits_options": _parse_int_csv(p_vars["adc_bits_options"].get()),
            "default_adc_period_ms": float(p_vars["default_adc_period_ms"].get() or 1.0),
            "timer_label": p_vars["timer_label"].get().strip(),
            "ext_irq_label": p_vars["ext_irq_label"].get().strip(),
            "hal_hint": p_vars["hal_hint"].get().strip(),
        }

    def refresh_profile_list(select_idx: int = 0) -> None:
        lb_profiles.delete(0, "end")
        for pr in state["pack"].get("profiles", []):
            lb_profiles.insert("end", f"{pr.get('id', '?')} — {pr.get('display_name', '')}")
        profs = state["pack"].get("profiles", [])
        if profs:
            idx = max(0, min(len(profs) - 1, select_idx))
            lb_profiles.selection_set(idx)
            load_profile_into_form(profs[idx])

    def load_profile_into_form(pr: dict[str, Any]) -> None:
        p_vars["id"].set(str(pr.get("id", "")))
        p_vars["display_name"].set(str(pr.get("display_name", "")))
        p_vars["family"].set(str(pr.get("family", "")))
        p_vars["clock_hz"].set(str(pr.get("clock_hz", 72000000)))
        p_vars["default_prescaler"].set(str(pr.get("default_prescaler", 72)))
        p_vars["allowed_prescalers"].set(
            ", ".join(str(x) for x in pr.get("allowed_prescalers", []))
        )
        p_vars["count_modes"].set(", ".join(str(x) for x in pr.get("count_modes", ["up"])))
        p_vars["default_top_ticks"].set(str(pr.get("default_top_ticks", 1000)))
        p_vars["default_tgr_ticks"].set(str(pr.get("default_tgr_ticks", 500)))
        p_vars["adc_bits_options"].set(", ".join(str(x) for x in pr.get("adc_bits_options", [12])))
        p_vars["default_adc_period_ms"].set(str(pr.get("default_adc_period_ms", 1.0)))
        p_vars["timer_label"].set(str(pr.get("timer_label", "TIM (PSC / ARR / CCR)")))
        p_vars["ext_irq_label"].set(str(pr.get("ext_irq_label", "EXTI")))
        p_vars["hal_hint"].set(str(pr.get("hal_hint", "")))

    def on_lb_select(_event: Any = None) -> None:
        sel = lb_profiles.curselection()
        if not sel:
            return
        idx = int(sel[0])
        profs = state["pack"].get("profiles", [])
        if 0 <= idx < len(profs):
            load_profile_into_form(profs[idx])

    lb_profiles.bind("<<ListboxSelect>>", on_lb_select)

    def on_apply_profile() -> None:
        try:
            new_pr = _form_to_profile()
        except ValueError as exc:
            messagebox.showerror("Profile Input Error", str(exc))
            return
        sel = lb_profiles.curselection()
        profs = state["pack"].setdefault("profiles", [])
        if sel:
            idx = int(sel[0])
            profs[idx] = new_pr
            refresh_profile_list(idx)
        else:
            profs.append(new_pr)
            refresh_profile_list(len(profs) - 1)
        log_msg(f"[OK] Updated profile '{new_pr['id']}'")

    def on_add_profile() -> None:
        profs = state["pack"].setdefault("profiles", [])
        new_id = f"chip_{len(profs) + 1}"
        profs.append(build_default_profile(chip_id=new_id))
        refresh_profile_list(len(profs) - 1)

    def on_del_profile() -> None:
        sel = lb_profiles.curselection()
        profs = state["pack"].get("profiles", [])
        if not sel or len(profs) <= 1:
            messagebox.showinfo("Info", "At least one chip profile is required.")
            return
        idx = int(sel[0])
        profs.pop(idx)
        refresh_profile_list(max(0, idx - 1))

    prof_btn_row = ttk.Frame(left_f)
    prof_btn_row.pack(fill="x")
    ttk.Button(prof_btn_row, text="+ Add", command=on_add_profile).pack(side="left", padx=2)
    ttk.Button(prof_btn_row, text="Apply Edit", command=on_apply_profile).pack(side="left", padx=2)
    ttk.Button(prof_btn_row, text="- Remove", command=on_del_profile).pack(side="left", padx=2)

    def validate_current() -> bool:
        _save_editor_to_selected()
        pack = sync_meta_to_pack()
        rep = validate_pack_dict(pack, state["current_file"] or "<studio>")
        for d in bundled_devices:
            cname = d["name"].strip()
            comp_issues = validate_custom_component_source(cname, d["code"])
            rep.errors.extend(comp_issues)
            try:
                compile(d["code"], f"{cname}.py", "exec")
            except SyntaxError as exc:
                rep.errors.append(
                    ValidationIssue("error", f"user_components/{cname}/subsystem.py", f"SyntaxError line {exc.lineno}: {exc.msg}")
                )
        rep.ok = len(rep.errors) == 0
        for e in rep.errors:
            log_msg(f"[ERROR] {e.field}: {e.message}")
        for w in rep.warnings:
            log_msg(f"[WARN]  {w.field}: {w.message}")
        if rep.ok:
            log_msg(
                f"[PASS] Pack '{rep.pack_id}' valid ({rep.profiles_count} profile(s), "
                f"{len(rep.warnings)} warning(s))."
            )
        return rep.ok

    def on_load_json() -> None:
        path = filedialog.askopenfilename(filetypes=[("JSON Vendor Pack", "*.json")])
        if not path:
            return
        try:
            data = load_pack_json_text(Path(path).read_text(encoding="utf-8"))
        except Exception as exc:
            messagebox.showerror("Load Failed", str(exc))
            return
        state["pack"] = data
        state["current_file"] = path
        var_pack_id.set(data.get("pack_id", ""))
        var_vendor.set(data.get("vendor", ""))
        var_version.set(data.get("pack_version", "1.0.0"))
        var_desc.set(data.get("description", ""))
        var_hal_hints.set(", ".join(data.get("ai_hal_hints", [])))
        refresh_profile_list(0)
        log_msg(f"[INFO] Loaded {path}")

    def on_save_json() -> None:
        if not validate_current():
            messagebox.showerror("Validation Error", "Fix validation errors before saving.")
            return
        pack = sync_meta_to_pack()
        path = filedialog.asksaveasfilename(
            defaultextension=".json",
            initialfile=f"{pack['pack_id']}.json",
            filetypes=[("JSON Vendor Pack", "*.json")],
        )
        if not path:
            return
        Path(path).write_text(
            json.dumps(pack, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
        )
        state["current_file"] = path
        log_msg(f"[OK] Saved JSON -> {path}")

    def _build_temp_workspace(tmp_root: Path) -> Path:
        _save_editor_to_selected()
        pack = sync_meta_to_pack()
        pid = pack["pack_id"]
        jf = tmp_root / "mcu_vendors" / f"{pid}.json"
        jf.parent.mkdir(parents=True, exist_ok=True)
        jf.write_text(json.dumps(pack, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
        for d in bundled_devices:
            cname = d["name"].strip()
            cdir = tmp_root / "user_components" / cname
            cdir.mkdir(parents=True, exist_ok=True)
            (cdir / "subsystem.py").write_text(d["code"], encoding="utf-8")
            (cdir / "subsystem.yaml").write_text(
                render_custom_peripheral_yaml(cname, pack["vendor"], model_kind=d["kind"]),
                encoding="utf-8",
            )
        return tmp_root

    def on_export_zip() -> None:
        import tempfile

        if not validate_current():
            messagebox.showerror("Validation Error", "Fix validation errors before packaging.")
            return
        out_dir = filedialog.askdirectory(title="Select Output Folder for .zip Bundle")
        if not out_dir:
            return
        with tempfile.TemporaryDirectory() as td:
            ws = _build_temp_workspace(Path(td))
            zip_path, sha_path, _ = package_vendor_pack(ws, Path(out_dir))
            log_msg(f"[OK] Packaged ZIP -> {zip_path} (+ {sha_path.name})")
            messagebox.showinfo("Packaged", f"Created:\n{zip_path}\n{sha_path}")

    def on_install(scope: str) -> None:
        import tempfile

        if not validate_current():
            messagebox.showerror("Validation Error", "Fix validation errors before installing.")
            return
        proj_dir: Path | None = None
        if scope == "project":
            chosen = filedialog.askdirectory(title="Select Target PowerSimBuilder Project Folder")
            if not chosen:
                return
            proj_dir = Path(chosen)
        with tempfile.TemporaryDirectory() as td:
            ws = _build_temp_workspace(Path(td))
            res = install_vendor_pack(ws, scope=scope, project_dir=proj_dir, overwrite=True)
            log_msg(f"[OK] Installed ({scope}): {res['installed_packs']}")
            messagebox.showinfo("Installed", f"Installed into:\n{res['installed_packs']}")

    # --- Bottom Action Bar ---
    act_f = ttk.Frame(root, padding=(10, 4, 10, 10))
    act_f.pack(fill="x")
    ttk.Button(act_f, text="Load JSON...", command=on_load_json).pack(side="left", padx=3)
    ttk.Button(act_f, text="Validate", command=validate_current).pack(side="left", padx=3)
    ttk.Button(act_f, text="Save JSON...", command=on_save_json).pack(side="left", padx=3)
    ttk.Button(act_f, text="Package .zip...", command=on_export_zip).pack(side="left", padx=3)
    ttk.Button(act_f, text="Install Shared (User)", command=lambda: on_install("user")).pack(
        side="right", padx=3
    )
    ttk.Button(act_f, text="Install to Project...", command=lambda: on_install("project")).pack(
        side="right", padx=3
    )

    refresh_profile_list(0)
    log_msg("Ready. Create a private MCU Vendor Pack or load an existing JSON.")
    root.mainloop()
    return 0


def _build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(
        description="Standalone MCU / TIM Vendor Pack Builder, Validator & Packager."
    )
    sub = p.add_subparsers(dest="cmd")

    p_gui = sub.add_parser("gui", help="Launch standalone Tkinter Vendor Pack Studio GUI.")
    p_gui.add_argument("--open", type=Path, default=None, help="Initial JSON pack to load.")

    p_init = sub.add_parser("init", help="Scaffold a standalone vendor pack workspace.")
    p_init.add_argument("out_dir", type=Path, help="Output workspace directory.")
    p_init.add_argument("--pack-id", required=True, help="Pack identifier (e.g. private_m4).")
    p_init.add_argument("--vendor", default="Private Hardware Team", help="Vendor display name.")
    p_init.add_argument("--pack-version", default="1.0.0")
    p_init.add_argument("--chip-id", default="", help="Initial chip profile id.")
    p_init.add_argument("--family", default="Custom ARM Cortex-M")
    p_init.add_argument("--clock-hz", type=float, default=120_000_000.0)
    p_init.add_argument("--prescaler", type=int, default=120)
    p_init.add_argument("--timer-label", default="TIM (PSC / ARR / CCR)")
    p_init.add_argument("--ext-irq-label", default="EXTI")
    p_init.add_argument("--hal-hint", default="Vendor HAL / StdPeriph")
    p_init.add_argument(
        "--custom-component", default="", help="Optional custom Python peripheral class name."
    )
    p_init.add_argument("--overwrite", action="store_true")

    p_add = sub.add_parser("add-profile", help="Add or update a chip profile in a JSON pack.")
    p_add.add_argument("target", type=Path, help="Pack JSON path or workspace directory.")
    p_add.add_argument("--id", required=True, help="Unique chip profile id.")
    p_add.add_argument("--display-name", default="")
    p_add.add_argument("--family", default="Custom MCU")
    p_add.add_argument("--clock-hz", type=float, default=120_000_000.0)
    p_add.add_argument("--prescaler", type=int, default=120)
    p_add.add_argument("--allowed-prescalers", default="", help="Comma-separated ints.")
    p_add.add_argument("--count-modes", default="up,up_down")
    p_add.add_argument("--top-ticks", type=int, default=1000)
    p_add.add_argument("--tgr-ticks", type=int, default=500)
    p_add.add_argument("--adc-bits", default="10,12")
    p_add.add_argument("--adc-period-ms", type=float, default=1.0)
    p_add.add_argument("--timer-label", default="TIM (PSC / ARR / CCR)")
    p_add.add_argument("--ext-irq-label", default="EXTI")
    p_add.add_argument("--hal-hint", default="")
    p_add.add_argument("--replace", action="store_true")

    p_val = sub.add_parser("validate", help="Validate a .json, .zip, or workspace directory.")
    p_val.add_argument("target", type=Path)
    p_val.add_argument("--json", action="store_true", help="Emit JSON diagnostics.")
    p_val.add_argument("--strict", action="store_true", help="Fail if any warning is present.")

    p_pkg = sub.add_parser("package", help="Validate & create distributable .zip + .sha256.")
    p_pkg.add_argument("source", type=Path, help="Workspace dir or .json pack.")
    p_pkg.add_argument("--out", type=Path, default=Path("dist"))
    p_pkg.add_argument("--name", default="", help="Optional ZIP filename stem.")

    p_inst = sub.add_parser("install", help="Install a pack (.json/.zip/dir) locally.")
    p_inst.add_argument("source", type=Path)
    p_inst.add_argument("--scope", choices=["user", "project"], default="user")
    p_inst.add_argument("--project", type=Path, default=None)
    p_inst.add_argument("--no-overwrite", action="store_true")
    p_inst.add_argument("--dry-run", action="store_true")
    return p


def _print_report(rep: ValidationReport, as_json: bool) -> None:
    if as_json:
        print(json.dumps(rep.to_dict(), indent=2, ensure_ascii=False))
        return
    status = "PASS" if rep.ok else "FAIL"
    print(
        f"[{status}] {rep.source} (pack_id={rep.pack_id!r}, "
        f"profiles={rep.profiles_count}, custom={rep.custom_components})"
    )
    for w in rep.warnings:
        print(f"  WARN  {w.field}: {w.message}")
    for e in rep.errors:
        print(f"  ERROR {e.field}: {e.message}")


def main(argv: list[str] | None = None) -> int:
    parser = _build_parser()
    raw_args = sys.argv[1:] if argv is None else argv
    if not raw_args:
        return launch_gui_studio()

    args = parser.parse_args(raw_args)
    if args.cmd == "gui":
        return launch_gui_studio(args.open)

    if args.cmd == "init":
        jf = scaffold_workspace(
            out_dir=args.out_dir,
            pack_id=args.pack_id,
            vendor=args.vendor,
            pack_version=args.pack_version,
            chip_id=args.chip_id,
            family=args.family,
            clock_hz=args.clock_hz,
            prescaler=args.prescaler,
            timer_label=args.timer_label,
            ext_irq_label=args.ext_irq_label,
            hal_hint=args.hal_hint,
            custom_component=args.custom_component,
            overwrite=args.overwrite,
        )
        print(f"[OK] Scaffolded vendor pack workspace -> {jf.parent.parent}")
        return 0

    if args.cmd == "add-profile":
        allowed = [int(x.strip()) for x in args.allowed_prescalers.split(",") if x.strip()]
        cmodes = [x.strip() for x in args.count_modes.split(",") if x.strip()]
        bits = [int(x.strip()) for x in args.adc_bits.split(",") if x.strip()]
        prof = build_default_profile(
            chip_id=args.id,
            display_name=args.display_name,
            family=args.family,
            clock_hz=args.clock_hz,
            default_prescaler=args.prescaler,
            allowed_prescalers=allowed,
            count_modes=cmodes,
            default_top_ticks=args.top_ticks,
            default_tgr_ticks=args.tgr_ticks,
            adc_bits_options=bits,
            default_adc_period_ms=args.adc_period_ms,
            timer_label=args.timer_label,
            ext_irq_label=args.ext_irq_label,
            hal_hint=args.hal_hint,
        )
        count = add_profile_to_json(args.target, prof, replace=args.replace)
        print(f"[OK] Profile '{args.id}' saved (total profiles={count}).")
        return 0

    if args.cmd == "validate":
        rep = validate_target(args.target)
        _print_report(rep, args.json)
        if not rep.ok:
            return 1
        if args.strict and rep.warnings:
            return 1
        return 0

    if args.cmd == "package":
        zip_path, sha_path, rep = package_vendor_pack(args.source, args.out, args.name)
        print(f"[OK] {zip_path}")
        print(f"     {sha_path} (profiles={rep.profiles_count}, custom={rep.custom_components})")
        return 0

    if args.cmd == "install":
        res = install_vendor_pack(
            args.source,
            scope=args.scope,
            project_dir=args.project,
            overwrite=not args.no_overwrite,
            dry_run=args.dry_run,
        )
        print(json.dumps(res, indent=2, ensure_ascii=False))
        return 0

    parser.print_help()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
