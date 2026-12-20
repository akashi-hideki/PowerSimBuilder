# Quick Tutorial: Editing Python with Free-Plan AI (`AI Prompt...`)

> **Duration**: ~5 minutes | **API Key Required?**: **No** (generates compact prompts offline for **any AI chat tool**, including locally/domestically available AI services such as Qwen or DeepSeek as well as web-based free plans; optionally uses `GEMINI_API_KEY` Free Tier where available)

---

## Why Use `AI Prompt...` Instead of Plain Copy-Paste?

PowerSimBuilder scripts require specific structure (`self.inputs`, `self.outputs`, `self.parameters`, `update(self, t, dt, sim_data)`, or StaTable `# STABLE_USER_CODE_START..END` role markers with `self.globals`). Simply pasting code fragments into an AI chat often breaks contracts or hits free-tier length limits.

**`AI Prompt...`** solves this in a safe 3-step loop:

```text
Step 1: Build & Copy Prompt  --->  Step 2: Paste Reply & Extract (2a | 2b)  --->  Step 3: Insert at Line N
```

---

## Step-by-Step Walkthrough

### 1. Open the AI Prompt Assistant
1. Open any component script (`Edit Python Code`), StaTable controller (`*_powersim.py`), or simulation file (`demo_main.py`).
2. Place your cursor where you want to write or fix code (for StaTable files, click inside any `# STABLE_USER_CODE_START:<Layer>.<Func>` block).
3. Click **`AI Prompt...`** on the top-right toolbar (or right-click -> **`AI Free Plan Prompt...`**).

### 2. Configure Mode, Language & Goal (Step 1)
- **Prompt Lang**: Automatically matches PowerSimBuilder's UI language (`en` in English mode, `zh` in Chinese mode).
- **Mode (`auto`)**:
  - Chooses `debug_error` automatically if your last **Run** failed and captured a traceback (`stderr`).
  - Chooses `role_function` when `# STABLE_USER_CODE_START` markers exist (including XML description, `Called by` transitions, and C body context).
  - Chooses `component_logic` for standard Python blocks.
- **Slim long context for Free Plan** (checked by default): Trims long files (e.g., 600+ line StaTable controllers) down to headers, globals/ports, and your cursor window, displaying the estimated character/token count (`Compact` / `Medium`).
- **Goal**:
  - Type a quick 1-line goal or pick a **Quick Preset Goal**, OR
  - **Double-click the Goal box** (or click **`Edit...`**) to open the spacious multi-line Goal editor (`Enter` for newline, `Ctrl+Enter` or **OK** to save; the box displays a 1-line summary such as `Safety interlock (+2 lines)`).
- Click **`Copy Prompt`** and paste into any AI chat tool (such as Qwen, DeepSeek, or any web-based free plan; quick-open buttons **`Copy & Open Gemini Web`** / **`Copy & Open ChatGPT`** are also available where those services are accessible).
  - *(Optional)* If `GEMINI_API_KEY` is configured, **`Run Gemini API (if key set)`** runs directly and falls back cleanly to copy mode if rate-limited.

### 3. Paste Reply -> Check Clean Extraction (`2a` | `2b`) (Step 2)
1. Copy the entire AI reply (including prose and ```` ```python ```` fences).
2. Return to PowerSimBuilder and click **`Paste Clipboard & Extract`**.
   - **Left pane (`2a. Raw AI Reply`)**: Shows the pasted chat message verbatim.
   - **Right pane (`2b. Extracted Valid Python`)**: Extracts **only the clean executable Python lines**, runs `ast.parse` syntax checking, and lets you edit lines directly before inserting.
   - Green badge example: `[OK] AST valid - 6 clean Python line(s) extracted`.

### 4. Apply Safely to Your Editor (Step 3)
Check the target indicator in Step 3:
- **`3. Insert 2b -> Line <N>:`**: Click **`Insert at Cursor (Line N)`** to insert the clean lines from `2b` right where your cursor is.
- **`3. Apply 2b -> <Layer>.<Func>:`** *(StaTable role blocks)*: Click **`Apply Role Block(s)`**, or click **`Temp Review Window...`** to compare against original code and test before applying.
- **`Replace Whole File`**: Appears only when a full class/module replacement is detected (with confirmation guard).
