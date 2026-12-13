# 快速教程：使用免费版 AI 辅助编辑 Python (`AI Prompt...`)

> **耗时**：约 5 分钟 ｜ **需要付费 API 密钥吗？**：**不需要**（100% 支持网页版 Gemini / ChatGPT / Claude / Copilot 免费版；如配置了 `GEMINI_API_KEY` 也可直接调用）

---

## 为什么推荐用 `AI Prompt...`？

PowerSimBuilder 脚本需要遵守特定接口契约（`self.inputs`、`self.outputs`、`self.parameters`、`update(self, t, dt, sim_data)` 或 StaTable 的 `# STABLE_USER_CODE_START..END` 与 `self.globals`）。直接零散粘贴给免费版 AI，很容易超出长度限制或破坏结构。

**`AI Prompt...`** 用安全的三步闭环解决此问题：

```text
第1步：生成并复制提示词  --->  第2步：粘贴回复并提取 (2a | 2b)  --->  第3步：插入到指定行/角色块
```

---

## 操作步骤

### 1. 打开 AI 提示词助手
1. 在画布或仿真编辑器中打开任意组件的 `Edit Python Code`、StaTable 控制器（`*_powersim.py`）或 `demo_main.py`。
2. 将光标放在需要编写或排错的位置（StaTable 文件可点击任意 `# STABLE_USER_CODE_START:<Layer>.<Func>` 内）。
3. 点击右上角工具栏 **`AI Prompt...`**（或右键菜单 **`AI Free Plan Prompt...`**）。

### 2. 配置模式、语言与目标（第 1 步）
- **提示语言 (`Prompt Lang`)**：自动跟随软件当前界面语言（中文模式默认选 `zh`，英文模式默认选 `en`）。
- **模式 (`auto`)**：
  - 若上次 **Run** 报错，自动切换为 `debug_error` 并附加末尾 `stderr` 堆栈。
  - 若在 StaTable 角色文件内，自动切换为 `role_function` 并附加可用 `self.globals`、XML 描述与上下文。
  - 普通组件自动选用 `component_logic`。
- **精简长上下文（默认勾选）**：对 600+ 行的 StaTable 文件只保留文件头、变量定义与光标附近代码，并显示字数与 Token 估算（`Compact` / `Medium`）。
- **目标 (`Goal`)**：
  - 可直接输入单行简述或选择预设目标；
  - **双击目标输入框**（或点击右侧 **`编辑...`**），即可打开大号**多行详细目标编辑窗口**（`Enter` 换行、`Ctrl+Enter` 或点击确定保存；主框会自动显示为 `首行摘要 (+N lines)`）。
- 点击 **`复制提示词`**（或 **`复制并打开 Gemini`** / **`复制并打开 ChatGPT`**），直接粘贴到浏览器免费版 AI 对话框即可。

### 3. 粘贴 AI 回复并检查提取结果（第 2 步 `2a | 2b`）
1. 将 AI 返回的整段回复（含说明文字与 ```` ```python ```` 代码块）全部复制。
2. 回到窗口点击 **`粘贴剪贴板并提取`**：
   - **左侧 `2a` 栏**：保留粘贴过来的原始 AI 回复；
   - **右侧 `2b` 栏**：自动剔除废话和 Markdown 标记，**仅提取出即将插入的纯净 Python 代码** 并执行 `ast.parse` 语法校验，还可直接微调。

### 4. 安全应用到编辑器（第 3 步）
查看底部目标提示：
- **`3. 将 2b 插入到第 N 行:`** -> 点击 **`插入到光标处（第 N 行）`**，即可将右侧 `2b` 的代码精确插入光标处。
- **`3. 将 2b 应用到 Layer.Func:`**（检测到 StaTable 角色块时）-> 点击 **`应用角色函数块`**，或点击 **`临时审查窗口...`** 进行对比与单函数测试后应用。
- **`替换整个文件`**：仅在 AI 返回了完整类/模块时才显示（附确认弹窗保护）。
