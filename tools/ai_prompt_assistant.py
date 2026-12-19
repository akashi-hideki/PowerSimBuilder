#!/usr/bin/env python3
"""
AI Prompt Assistant for PowerSimBuilder PythonEditorForm.

Supports two zero-cost / Free-Plan workflows:
  1. Web AI Free Plan (Gemini / ChatGPT / Claude / Copilot without API keys):
     - Builds slimmed, constraint-aware prompts from current Python editor code,
       caret position, GLOBAL_VARIABLES / StaTable metadata, FMU physics blocks,
       and last PythonExecutor stderr tracebacks.
     - Parses AI chat replies (fenced Python, # === PSB_APPLY_START..END ===, or
       # STABLE_USER_CODE_START..END batches) and runs ast.parse + safety checks
       before applying back to the editor.
  2. Optional Gemini API Free Tier (--call-gemini when GEMINI_API_KEY is set),
     gracefully falling back to Free Plan copy-paste mode on missing key or quota error.

Usage:
  python tools/ai_prompt_assistant.py --build-prompt --code-stdin --mode auto --lang ja
  python tools/ai_prompt_assistant.py --parse-reply --reply-stdin --target-layer MwOven --target-func F_StartOvenPid
  python tools/ai_prompt_assistant.py --call-gemini --prompt-stdin
"""
from __future__ import annotations

import argparse
import ast
import json
import os
import re
import sys
import textwrap
from pathlib import Path
from typing import Any


MARKER_START_RE = re.compile(r"^\s*#\s*STABLE_USER_CODE_START:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$")
MARKER_END_RE = re.compile(r"^\s*#\s*STABLE_USER_CODE_END:([A-Za-z0-9_]+)\.([A-Za-z0-9_]+)\s*$")
PHYSICS_START_RE = re.compile(r"^\s*#\s*===\s*physics:\s*([^\s=]+)")
APPLY_START_TAG = "# === PSB_APPLY_START ==="
APPLY_END_TAG = "# === PSB_APPLY_END ==="
FENCE_RE = re.compile(r"```(?:python|py)?[ \t]*\r?\n(.*?)(?:\r?\n```|$)", re.DOTALL | re.IGNORECASE)

VALID_MODES = (
    "auto",
    "component_logic",
    "role_function",
    "mcu_interrupt",
    "debug_error",
    "tune_sim",
    "custom",
)


def _try_scan_statable(code: str, file_path: str) -> dict[str, Any] | None:
    """Best-effort enrichment using tools/role_function_assistant.py when StaTable markers exist."""
    if "STABLE_USER_CODE_START:" not in code:
        return None
    try:
        tools_dir = str(Path(__file__).resolve().parent)
        if tools_dir not in sys.path:
            sys.path.insert(0, tools_dir)
        import role_function_assistant as rfa  # type: ignore

        p = Path(file_path) if file_path else None
        return rfa.scan_c_role_functions(code, code_file=p, xml_path="", c_paths=None, save_paths=False)
    except Exception:
        return None


def _extract_regex_list(pattern: str, code: str) -> list[str]:
    out: list[str] = []
    for m in re.finditer(pattern, code):
        val = m.group(1)
        if val not in out:
            out.append(val)
    return out


def extract_code_context(
    code: str,
    caret_line: int = 1,
    max_lines: int = 120,
    slim: bool = True,
    file_path: str = "",
) -> dict[str, Any]:
    """Inspect code structure and optionally build a Free-Plan-friendly slimmed snippet."""
    norm = (code or "").replace("\r\n", "\n")
    lines = norm.split("\n") if norm else []
    total_lines = len(lines)
    caret = max(1, min(caret_line, max(1, total_lines)))

    classes: list[str] = []
    functions: list[str] = []
    ast_valid = True
    try:
        tree = ast.parse(norm or "\n")
        for node in ast.walk(tree):
            if isinstance(node, ast.ClassDef) and node.name not in classes:
                classes.append(node.name)
            elif isinstance(node, ast.FunctionDef) and node.name not in functions:
                functions.append(node.name)
    except SyntaxError:
        ast_valid = False
        classes = _extract_regex_list(r"(?m)^\s*class\s+([A-Za-z_][A-Za-z0-9_]*)", norm)
        functions = _extract_regex_list(r"(?m)^\s*def\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(", norm)

    globals_list: list[str] = []
    gm = re.search(r"GLOBAL_VARIABLES\s*=\s*\{(.*?)\}", norm, re.DOTALL)
    if gm:
        globals_list = _extract_regex_list(r'"([A-Za-z_][A-Za-z0-9_]*)"\s*:', gm.group(1))

    inputs = _extract_regex_list(r'self\.inputs\[\s*["\']([A-Za-z0-9_.-]+)["\']\s*\]', norm)
    outputs = _extract_regex_list(r'self\.outputs\[\s*["\']([A-Za-z0-9_.-]+)["\']\s*\]', norm)
    parameters = _extract_regex_list(r'self\.parameters\[\s*["\']([A-Za-z0-9_.-]+)["\']\s*\]', norm)

    physics_models: list[str] = []
    for ln in lines:
        pm = PHYSICS_START_RE.match(ln)
        if pm and pm.group(1) not in physics_models:
            physics_models.append(pm.group(1))

    role_blocks: list[dict[str, Any]] = []
    active_role: dict[str, Any] | None = None
    i = 0
    while i < total_lines:
        ms = MARKER_START_RE.match(lines[i])
        if not ms:
            i += 1
            continue
        layer, func = ms.group(1), ms.group(2)
        start_ln = i + 1
        j = i + 1
        body_lines: list[str] = []
        while j < total_lines:
            me = MARKER_END_RE.match(lines[j])
            if me and me.group(1) == layer and me.group(2) == func:
                break
            body_lines.append(lines[j])
            j += 1
        end_ln = min(total_lines, j + 1)
        body = textwrap.dedent("\n".join(body_lines)).strip()
        is_stub = (not body) or body in ("pass", "return 0", "return")
        rb = {
            "layer": layer,
            "func": func,
            "start_line": start_ln,
            "end_line": end_ln,
            "is_stub": is_stub,
            "body": body,
        }
        role_blocks.append(rb)
        if start_ln - 2 <= caret <= end_ln:
            active_role = rb
        i = j + 1

    slimming_applied = False
    if slim and total_lines > max_lines:
        slimming_applied = True
        head_end = min(30, total_lines)
        win_start = max(head_end, caret - 40)
        win_end = min(total_lines, caret + 45)
        if active_role is not None:
            win_start = max(0, min(win_start, active_role["start_line"] - 5))
            win_end = min(total_lines, max(win_end, active_role["end_line"] + 3))

        parts: list[str] = lines[:head_end]
        if win_start > head_end:
            parts.append(f"# ... [{win_start - head_end} lines omitted for Free Plan prompt compactness] ...")
        parts.extend(lines[win_start:win_end])
        if win_end < total_lines:
            parts.append(f"# ... [{total_lines - win_end} trailing lines omitted] ...")
        slimmed_code = "\n".join(parts)
    else:
        slimmed_code = norm

    scan_info = _try_scan_statable(norm, file_path) if active_role is not None or role_blocks else None

    return {
        "total_lines": total_lines,
        "caret_line": caret,
        "ast_valid": ast_valid,
        "classes": classes,
        "functions": functions,
        "globals": globals_list,
        "inputs": inputs,
        "outputs": outputs,
        "parameters": parameters,
        "physics_models": physics_models,
        "role_blocks": role_blocks,
        "active_role": active_role,
        "slimming_applied": slimming_applied,
        "slimmed_code": slimmed_code,
        "scan_info": scan_info,
    }


def _classify_prompt_size(char_count: int) -> str:
    if char_count <= 4500:
        return "compact"
    if char_count <= 12000:
        return "medium"
    return "large"


def _localize_mode_header(mode: str, lang: str) -> tuple[str, str]:
    is_ja = lang == "ja"
    is_zh = lang == "zh"
    titles = {
        "component_logic": (
            "PowerSimBuilder Python コンポーネント／制御ロジック実装支援",
            "PowerSimBuilder Python 组件与控制逻辑编写",
            "PowerSimBuilder Python Component / Control Logic Authoring",
        ),
        "role_function": (
            "PowerSimBuilder StaTable ロール関数実装支援",
            "PowerSimBuilder StaTable 角色函数编写",
            "PowerSimBuilder StaTable Role Function Implementation",
        ),
        "mcu_interrupt": (
            "PowerSimBuilder ARM マイコン (STM32 / GD32 / AT32 TIM / ADC / EXTI) 割り込み構築",
            "PowerSimBuilder ARM 单片机 (STM32 / GD32 / AT32 TIM / ADC / EXTI) 外设与中断编写",
            "PowerSimBuilder ARM Cortex-M MCU (STM32 / GD32 / AT32 TIM / ADC / EXTI) Authoring",
        ),
        "debug_error": (
            "PowerSimBuilder シミュレーション実行エラー診断・修正",
            "PowerSimBuilder 仿真执行错误诊断与修复",
            "PowerSimBuilder Simulation Error Diagnosis & Fix",
        ),
        "tune_sim": (
            "PowerSimBuilder 制御パラメータ／シミュレーション応答チューニング",
            "PowerSimBuilder 控制参数与仿真响应整定",
            "PowerSimBuilder Control Parameter & Response Tuning",
        ),
        "custom": (
            "PowerSimBuilder Python コード編集支援",
            "PowerSimBuilder Python 代码编辑辅助",
            "PowerSimBuilder Python Code Editing Assistance",
        ),
    }
    row = titles.get(mode, titles["custom"])
    title = row[0] if is_ja else (row[1] if is_zh else row[2])
    if is_ja:
        intro = "あなたは組込み制御および Python 数値シミュレーション（PowerSimBuilder）の専門家です。"
    elif is_zh:
        intro = "你是嵌入式控制与 Python 数值仿真（PowerSimBuilder）专家。"
    else:
        intro = "You are an expert in embedded control and Python numerical simulation (PowerSimBuilder)."
    return title, intro


def build_prompt(
    code: str,
    mode: str = "auto",
    goal: str = "",
    caret_line: int = 1,
    sim_time: float = 5.0,
    last_stderr: str = "",
    file_path: str = "",
    lang: str = "en",
    slim: bool = True,
    max_lines: int = 120,
) -> dict[str, Any]:
    """Assemble a concise, self-contained AI prompt ready for Web AI Free Plan or Gemini API."""
    ctx = extract_code_context(code, caret_line=caret_line, max_lines=max_lines, slim=slim, file_path=file_path)

    chosen_mode = mode if mode in VALID_MODES else "auto"
    if chosen_mode == "auto":
        if (last_stderr or "").strip():
            chosen_mode = "debug_error"
        elif ctx["active_role"] is not None or ctx["role_blocks"]:
            chosen_mode = "role_function"
        else:
            chosen_mode = "component_logic"

    lang_norm = lang if lang in ("en", "zh", "ja") else "en"
    title, intro = _localize_mode_header(chosen_mode, lang_norm)

    sections: list[str] = [f"# {title}", intro]

    if goal.strip():
        hdr = "今回の依頼" if lang_norm == "ja" else ("本次需求" if lang_norm == "zh" else "User Goal")
        sections.append(f"## {hdr}\n{goal.strip()}")

    # Runtime contract
    if lang_norm == "ja":
        contract = [
            "## PowerSimBuilder 実行制約",
            "- 使用可能ライブラリ: Python 標準ライブラリ + `numpy`（外部未導入パッケージ不可）",
            "- コンポーネント契約: `self.inputs`, `self.outputs`, `self.parameters`, `update(self, t, dt, sim_data)` を維持すること",
            f"- 現在の設定シミュレーション終了時間: t_end = {sim_time:g} s",
        ]
    elif lang_norm == "zh":
        contract = [
            "## PowerSimBuilder 运行时约束",
            "- 仅限 Python 标准库 + `numpy`（避免未安装第三方依赖）",
            "- 组件接口规范: 保留 `self.inputs`、`self.outputs`、`self.parameters`、`update(self, t, dt, sim_data)`",
            f"- 当前仿真结束时间: t_end = {sim_time:g} s",
        ]
    else:
        contract = [
            "## PowerSimBuilder Runtime Contract",
            "- Allowed libraries: Python standard library + `numpy` only.",
            "- Component interface: preserve `self.inputs`, `self.outputs`, `self.parameters`, and `update(self, t, dt, sim_data)`.",
            f"- Current simulation duration: t_end = {sim_time:g} s.",
        ]
    if ctx["inputs"]:
        contract.append(f"- Inputs: {', '.join(ctx['inputs'][:20])}")
    if ctx["outputs"]:
        contract.append(f"- Outputs: {', '.join(ctx['outputs'][:20])}")
    if ctx["parameters"]:
        contract.append(f"- Parameters: {', '.join(ctx['parameters'][:20])}")
    if ctx["physics_models"]:
        contract.append(f"- Connected FMU physics blocks: {', '.join(ctx['physics_models'])}")
    sections.append("\n".join(contract))

    # MCU Interrupt context
    if chosen_mode == "mcu_interrupt":
        if lang_norm == "ja":
            mcu_lines = [
                "## ARM Cortex-M（STM32 / GD32 / AT32 / APM32 TIM・ADC・EXTI）構築指針",
                "- 既存標準ブロック: `McuAdc` (一定周期ADC), `MtuTimeBase` (TIM CNT/PSC/ARR), `MtuCompareMatch` (TIM CCR比較/相補PWM), `MtuInputCapture` (TIM入力キャプチャ), `McuExtIrq` (EXTI/NVIC)",
                "- STM32 HAL (`HAL_TIM_*`), GD32 StdPeriph (`timer_*`), AT32 (`tmr_*`) のレジスタ設計 (`PSC+1`, `ARR`, `CCR`, CMSセンターアライン) を基準にモデル化すること",
                "- 割り込み出力パルス（`eoc_irq`, `match_irq`, `ic_irq`, `irq_pulse`）は発火ステップのみ `True` (または `1`), 次ステップ先頭で `False` に戻すこと",
                "- `dt` ステップ幅でカウンタ `tcnt` が比較値を飛び越えないよう、`(prev_tcnt, cur_tcnt]` の区間通過判定＋ロールオーバ考慮を実装すること",
                "- `ControllerBox` の `parameters[\"irq_bindings\"]`（例: `\"irq_adc->DriverInput:EV_ADC_EOC, irq_tim->DriverOutput:EV_TIM_UPDATE\"`）へ接続可能",
            ]
        elif lang_norm == "zh":
            mcu_lines = [
                "## ARM Cortex-M (STM32 / GD32 / AT32 / APM32 TIM / ADC / EXTI) 开发规范",
                "- 内置模块: `McuAdc` (固定周期ADC), `MtuTimeBase` (TIM CNT/PSC/ARR 时基), `MtuCompareMatch` (TIM CCR 比较/互补PWM), `MtuInputCapture` (输入捕获), `McuExtIrq` (EXTI外部中断)",
                "- 支持按 STM32 HAL (`HAL_TIM_*`)、GD32 标准库 (`timer_*`) 或 AT32 (`tmr_*`) 的 `PSC+1` / `ARR` / `CCR` / 中心对齐逻辑建模",
                "- 中断脉冲输出（`eoc_irq`, `match_irq`, `ic_irq`, `irq_pulse`）仅在触发步为 `True`/`1`，下一步复位为 `False`",
                "- 请使用 `(prev_tcnt, cur_tcnt]` 区间穿越判断处理比较匹配，避免离散步长 `dt` 漏检",
                "- 可连接至 `ControllerBox` 的 `irq_bindings` 触发 StaTable 状态机事件",
            ]
        else:
            mcu_lines = [
                "## ARM Cortex-M (STM32 / GD32 / AT32 / APM32 TIM / ADC / EXTI) Guidelines",
                "- Built-in blocks: `McuAdc` (periodic ADC), `MtuTimeBase` (TIM CNT/PSC/ARR), `MtuCompareMatch` (TIM CCR / complementary PWM), `MtuInputCapture` (TIM IC), `McuExtIrq` (EXTI)",
                "- Map STM32 HAL (`HAL_TIM_*`), GD32 StdPeriph (`timer_*`), or AT32 (`tmr_*`) `PSC`/`ARR`/`CCR` logic into clean Python state.",
                "- Emit 1-step IRQ pulses (`True`/`1` only on trigger step, reset to `False` on next step).",
                "- Use interval crossing `(prev_tcnt, cur_tcnt]` (handling wrap-around) so compare matches are never skipped across `dt` steps.",
                "- Can wire IRQ pulses to `ControllerBox` `parameters[\"irq_bindings\"]` (e.g. `\"irq_adc->DriverInput:EV_ADC_EOC\"`).",
            ]
        sections.append("\n".join(mcu_lines))

    # Role-specific context (StaTable)
    active_role = ctx["active_role"]
    if chosen_mode == "role_function":
        role_lines = ["## StaTable Role Function Context"]
        if ctx["globals"]:
            role_lines.append(f"- Allowed `self.globals` keys: {', '.join(ctx['globals'])}")
        if active_role is not None:
            role_lines.append(f"- Target marker: `{active_role['layer']}.{active_role['func']}`")
            # Enrich from scan_info if found
            scan_info = ctx.get("scan_info") or {}
            for rf in scan_info.get("functions", []):
                if rf.get("layer") == active_role["layer"] and rf.get("func") == active_role["func"]:
                    if rf.get("description"):
                        role_lines.append(f"- XML Description: {rf['description']}")
                    if rf.get("called_by"):
                        role_lines.append(f"- Called by transitions: {'; '.join(rf['called_by'][:5])}")
                    if rf.get("c_body"):
                        role_lines.append(f"- Reference C source ({rf.get('c_status', '')}):\n```c\n{rf['c_body'][:1200]}\n```")
                    break
        elif ctx["role_blocks"]:
            stubs = [f"{r['layer']}.{r['func']}" for r in ctx["role_blocks"] if r["is_stub"]]
            role_lines.append(f"- Stub role functions ({len(stubs)}): {', '.join(stubs[:15])}")
        sections.append("\n".join(role_lines))

    # Error stderr context
    if (last_stderr or "").strip():
        err_lines = last_stderr.strip().splitlines()[-25:]
        sections.append("## Execution Traceback / Stderr (Last Run)\n```text\n" + "\n".join(err_lines) + "\n```")

    # Code context
    code_hdr = (
        f"## Python Code Context (line {ctx['caret_line']} / {ctx['total_lines']})"
        if not file_path
        else f"## Python Code Context: {Path(file_path).name} (line {ctx['caret_line']} / {ctx['total_lines']})"
    )
    sections.append(f"{code_hdr}\n```python\n{ctx['slimmed_code']}\n```")

    # Output format contract so Paste Reply works reliably!
    if chosen_mode == "role_function":
        target_tag = (
            f"{active_role['layer']}.{active_role['func']}"
            if active_role is not None
            else "<Layer>.<Func>"
        )
        if lang_norm == "ja":
            out_rules = [
                "## 回答フォーマット指定（そのままエディタへ貼り付け可能にするため厳守）",
                "- 長い前置きは省き、コードブロック 1 つを次の形式で出力してください。",
                "- 必ず `# STABLE_USER_CODE_START:" + target_tag + "` と `# STABLE_USER_CODE_END:" + target_tag + "` で囲み、`self.globals[\"key\"]` を更新して正常時 `return 0` を返してください。",
                "- 宣言されていないグローバル変数キーは作らないでください。",
            ]
        elif lang_norm == "zh":
            out_rules = [
                "## 输出格式要求（便于直接粘贴应用）",
                "- 请尽量精简说明，输出一个代码块，并用 `# STABLE_USER_CODE_START:" + target_tag + "` 与 `# STABLE_USER_CODE_END:" + target_tag + "` 包裹。",
                "- 通过 `self.globals[\"key\"]` 读取/写入全局变量，正常结束返回 `0`。",
            ]
        else:
            out_rules = [
                "## Output Contract (Strictly Follow for One-Click Apply)",
                "- Return concise Python inside one fenced ```python block.",
                f"- Wrap the function body with `# STABLE_USER_CODE_START:{target_tag}` and `# STABLE_USER_CODE_END:{target_tag}`.",
                "- Access signals only via `self.globals[\"key\"]` and return `0` on success.",
            ]
    else:
        if lang_norm == "ja":
            out_rules = [
                "## 回答フォーマット指定（そのままエディタへ貼り付け可能にするため厳守）",
                "- 修正・追加対象の Python コードを 1 つの ```python ブロックで出力してください。",
                "- 部分変更の場合は `# === PSB_APPLY_START ===` と `# === PSB_APPLY_END ===` で囲んでください。",
            ]
        elif lang_norm == "zh":
            out_rules = [
                "## 输出格式要求（便于直接粘贴应用）",
                "- 请只输出一个 ```python 代码块，局部片段可用 `# === PSB_APPLY_START ===` 和 `# === PSB_APPLY_END ===` 标记。",
            ]
        else:
            out_rules = [
                "## Output Contract (Strictly Follow for One-Click Apply)",
                "- Return a single clean ```python code block.",
                "- For partial snippets, wrap code with `# === PSB_APPLY_START ===` and `# === PSB_APPLY_END ===`.",
            ]
    sections.append("\n".join(out_rules))

    prompt_text = "\n\n".join(sections).strip() + "\n"
    chars = len(prompt_text)
    return {
        "mode_used": chosen_mode,
        "lang": lang_norm,
        "prompt_text": prompt_text,
        "char_count": chars,
        "line_count": len(prompt_text.splitlines()),
        "approx_tokens": max(1, (chars + 3) // 4),
        "free_plan_tier": _classify_prompt_size(chars),
        "slimming_applied": ctx["slimming_applied"],
        "detected_context": {
            "total_lines": ctx["total_lines"],
            "caret_line": ctx["caret_line"],
            "ast_valid": ctx["ast_valid"],
            "classes": ctx["classes"],
            "inputs": ctx["inputs"],
            "outputs": ctx["outputs"],
            "parameters": ctx["parameters"],
            "physics_models": ctx["physics_models"],
            "role_block_count": len(ctx["role_blocks"]),
            "active_role": (
                f"{active_role['layer']}.{active_role['func']}"
                if active_role is not None
                else ""
            ),
        },
    }


def extract_code_blocks(reply_text: str) -> list[str]:
    """Extract Python code blocks from markdown fences or PSB_APPLY markers."""
    raw = (reply_text or "").replace("\r\n", "\n")
    if not raw.strip():
        return []

    if APPLY_START_TAG in raw and APPLY_END_TAG in raw:
        m = re.search(
            re.escape(APPLY_START_TAG) + r"\s*\n(.*?)\n\s*" + re.escape(APPLY_END_TAG),
            raw,
            re.DOTALL,
        )
        if m:
            return [m.group(1).strip("\n")]

    fenced = [m.group(1).strip("\n") for m in FENCE_RE.finditer(raw) if m.group(1).strip()]
    if fenced:
        return fenced

    return [raw.strip("\n")]


def _validate_python_snippet(code: str, assume_method_body: bool = False) -> tuple[bool, str]:
    src = (code or "").replace("\r\n", "\n").strip("\n")
    if not src.strip():
        return False, "empty code"
    if assume_method_body:
        indented = "\n".join("    " + ln if ln.strip() else "" for ln in src.splitlines())
        probe = f"def _psb_check(self):\n{indented}\n"
    else:
        probe = src + "\n"
    try:
        ast.parse(probe)
        return True, ""
    except SyntaxError as exc:
        if not assume_method_body:
            # Indented snippet copied from inside a class/method? Retry wrapped inside a helper method.
            indented = "\n".join("    " + ln if ln.strip() else "" for ln in textwrap.dedent(src).splitlines())
            try:
                ast.parse(f"def _psb_check(self):\n{indented}\n")
                return True, ""
            except SyntaxError:
                pass
        return False, f"SyntaxError line {exc.lineno}: {exc.msg}"


def _collect_safety_warnings(code: str) -> list[str]:
    warnings: list[str] = []
    if re.search(r"\b(?:eval|exec)\s*\(|os\.system\s*\(", code):
        warnings.append("Contains dynamic execution call (eval/exec/os.system); review before running.")
    stripped = textwrap.dedent(code).strip()
    if stripped in ("pass", "return 0", "return"):
        warnings.append("Reply body appears to be an unimplemented stub (pass / return 0).")
    return warnings


def parse_ai_reply(
    reply_text: str,
    current_code: str = "",
    target_layer: str = "",
    target_func: str = "",
) -> dict[str, Any]:
    """Parse AI output into Role Blocks, Full File replacement, or Caret Snippet, plus AST check."""
    blocks = extract_code_blocks(reply_text)
    if not blocks:
        return {
            "ok": False,
            "apply_kind": "empty",
            "extracted_code": "",
            "syntax_ok": False,
            "syntax_error": "No Python code block found in reply.",
            "warnings": ["No code found."],
            "role_items": [],
        }

    combined = "\n\n".join(blocks)
    if "STABLE_USER_CODE_START:" in combined:
        lines = combined.replace("\r\n", "\n").splitlines()
        role_items: list[dict[str, Any]] = []
        i = 0
        while i < len(lines):
            ms = MARKER_START_RE.match(lines[i])
            if not ms:
                i += 1
                continue
            layer, func = ms.group(1), ms.group(2)
            j = i + 1
            body_lines: list[str] = []
            while j < len(lines):
                me = MARKER_END_RE.match(lines[j])
                if me and me.group(1) == layer and me.group(2) == func:
                    break
                body_lines.append(lines[j])
                j += 1
            body = textwrap.dedent("\n".join(body_lines)).strip("\n")
            syn_ok, syn_err = _validate_python_snippet(body, assume_method_body=True)
            is_stub = (not body.strip()) or body.strip() in ("pass", "return 0", "return")
            role_items.append({
                "layer": layer,
                "func": func,
                "body": body,
                "syntax_ok": syn_ok,
                "syntax_error": syn_err,
                "is_stub": is_stub,
            })
            i = j + 1

        if role_items:
            all_ok = all(item["syntax_ok"] for item in role_items)
            warnings: list[str] = []
            if any(item["is_stub"] for item in role_items):
                warnings.append("One or more role blocks contain only stub code (pass / return 0).")
            first_err = next((item["syntax_error"] for item in role_items if not item["syntax_ok"]), "")
            return {
                "ok": all_ok,
                "apply_kind": "role_blocks",
                "extracted_code": role_items[0]["body"],
                "syntax_ok": all_ok,
                "syntax_error": first_err,
                "warnings": warnings,
                "role_items": role_items,
            }

    # Pick largest code block (models often put a small example first and final code second, or single block)
    primary = max(blocks, key=len)
    dedented = textwrap.dedent(primary).strip("\n")
    syn_ok, syn_err = _validate_python_snippet(primary, assume_method_body=False)

    # Heuristic: full module vs snippet
    has_class_and_update = ("class " in dedented and "def update(" in dedented)
    has_imports_and_defs = (dedented.lstrip().startswith(("import ", "from ", "#!/usr/bin/env")) and len(dedented.splitlines()) >= 12)
    is_full = has_class_and_update or has_imports_and_defs
    apply_kind = "full_file" if is_full else "snippet"

    # If target role was active and reply contains a `def <target_func>(self):` wrapper, unwrap body cleanly
    role_items_single: list[dict[str, Any]] = []
    if target_layer and target_func and not is_full:
        fn_match = re.match(rf"^\s*def\s+{re.escape(target_func)}\s*\([^)]*\)\s*:\s*\n(.*)$", dedented, re.DOTALL)
        unwrapped = textwrap.dedent(fn_match.group(1)).strip("\n") if fn_match else dedented
        u_ok, u_err = _validate_python_snippet(unwrapped, assume_method_body=True)
        if u_ok:
            role_items_single.append({
                "layer": target_layer,
                "func": target_func,
                "body": unwrapped,
                "syntax_ok": True,
                "syntax_error": "",
                "is_stub": unwrapped.strip() in ("pass", "return 0", "return"),
            })
            if fn_match:
                apply_kind = "role_blocks"
                dedented = unwrapped
                syn_ok, syn_err = u_ok, u_err

    warnings = _collect_safety_warnings(dedented)
    if current_code and apply_kind == "full_file" and "STABLE_USER_CODE_START:" in current_code and "STABLE_USER_CODE_START:" not in dedented:
        warnings.append("Current file has StaTable markers, but full-file reply omits them; inspect before replacing entire file.")

    return {
        "ok": syn_ok,
        "apply_kind": apply_kind,
        "extracted_code": dedented if apply_kind != "snippet" else primary.strip("\n"),
        "syntax_ok": syn_ok,
        "syntax_error": syn_err,
        "warnings": warnings,
        "role_items": role_items_single,
    }


def call_gemini_api(prompt_text: str, model: str = "gemini-4-hydrogen") -> dict[str, Any]:
    """Optional Gemini API (Free Tier) execution; falls back cleanly to Free Plan copy-paste mode."""
    api_key = os.environ.get("GEMINI_API_KEY", "").strip()
    if not api_key:
        return {
            "ok": False,
            "fallback_to_free_plan_prompt": True,
            "error": "GEMINI_API_KEY is not set. Copy the prompt above into your Web AI Free Plan chat (Gemini / ChatGPT / Claude).",
            "reply_text": "",
        }
    try:
        from google import genai  # type: ignore
    except Exception as exc:
        return {
            "ok": False,
            "fallback_to_free_plan_prompt": True,
            "error": f"google-genai SDK unavailable ({exc}). Use Free Plan copy-paste instead.",
            "reply_text": "",
        }

    try:
        client = genai.Client(api_key=api_key)
        resp = client.interactions.create(
            model=model,
            input=prompt_text,
            store=False,
        )
        out_text = ""
        for item in getattr(resp, "outputs", []) or []:
            txt = getattr(item, "text", None)
            if txt:
                out_text += txt
        if not out_text.strip() and hasattr(resp, "text"):
            out_text = str(resp.text or "")
        return {
            "ok": bool(out_text.strip()),
            "fallback_to_free_plan_prompt": not bool(out_text.strip()),
            "error": "" if out_text.strip() else "Empty response from Gemini API.",
            "reply_text": out_text.strip(),
        }
    except Exception as exc:
        return {
            "ok": False,
            "fallback_to_free_plan_prompt": True,
            "error": f"Gemini API Free Tier error ({exc}). Copy prompt to browser Free Plan instead.",
            "reply_text": "",
        }


def _read_optional_file(path_str: str) -> str:
    if not path_str:
        return ""
    p = Path(path_str)
    return p.read_text(encoding="utf-8", errors="replace") if p.is_file() else ""


def main() -> int:
    if hasattr(sys.stdin, "reconfigure"):
        sys.stdin.reconfigure(encoding="utf-8", errors="replace")
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(encoding="utf-8", errors="replace")
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--build-prompt", action="store_true")
    ap.add_argument("--parse-reply", action="store_true")
    ap.add_argument("--call-gemini", action="store_true")

    ap.add_argument("--code-file", default="")
    ap.add_argument("--code-stdin", action="store_true")
    ap.add_argument("--reply-file", default="")
    ap.add_argument("--reply-stdin", action="store_true")
    ap.add_argument("--prompt-stdin", action="store_true")
    ap.add_argument("--stderr-file", default="")

    ap.add_argument("--mode", default="auto", choices=VALID_MODES)
    ap.add_argument("--goal", default="")
    ap.add_argument("--goal-file", default="")
    ap.add_argument("--caret-line", type=int, default=1)
    ap.add_argument("--sim-time", type=float, default=5.0)
    ap.add_argument("--file-path", default="")
    ap.add_argument("--lang", default="en", choices=("en", "zh", "ja"))
    ap.add_argument("--no-slim", action="store_true")
    ap.add_argument("--target-layer", default="")
    ap.add_argument("--target-func", default="")
    ap.add_argument("--model", default="gemini-4-hydrogen")
    args = ap.parse_args()

    stdin_text = ""
    if args.code_stdin or args.reply_stdin or args.prompt_stdin:
        stdin_text = sys.stdin.read()

    if args.build_prompt:
        code = stdin_text if args.code_stdin else _read_optional_file(args.code_file)
        stderr_txt = _read_optional_file(args.stderr_file)
        goal_txt = _read_optional_file(args.goal_file) if args.goal_file else args.goal
        res = build_prompt(
            code=code,
            mode=args.mode,
            goal=goal_txt,
            caret_line=args.caret_line,
            sim_time=args.sim_time,
            last_stderr=stderr_txt,
            file_path=args.file_path or args.code_file,
            lang=args.lang,
            slim=not args.no_slim,
        )
        print(json.dumps(res, ensure_ascii=True))
        return 0

    if args.parse_reply:
        reply = stdin_text if args.reply_stdin else _read_optional_file(args.reply_file)
        cur = _read_optional_file(args.code_file)
        res = parse_ai_reply(
            reply_text=reply,
            current_code=cur,
            target_layer=args.target_layer,
            target_func=args.target_func,
        )
        print(json.dumps(res, ensure_ascii=True))
        return 0

    if args.call_gemini:
        res = call_gemini_api(stdin_text, model=args.model)
        print(json.dumps(res, ensure_ascii=True))
        return 0

    ap.print_help()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
