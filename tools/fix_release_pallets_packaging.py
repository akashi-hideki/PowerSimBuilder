from pathlib import Path
import re


def read_text(path):
    raw = path.read_bytes()
    has_bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig" if has_bom else "utf-8")
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return text, has_bom, newline


def write_text(path, text, has_bom):
    bom = b"\xef\xbb\xbf" if has_bom else b""
    path.write_bytes(bom + text.encode("utf-8"))


def update_readme(text, label, newline):
    lines = text.splitlines(keepends=True)

    # English and Chinese contents entries must both be updated.
    palette_lines = [
        i for i, line in enumerate(lines)
        if line.lstrip().startswith("- ")
        and "`Pallets" in line
        and "`Resources" in line
    ]

    if len(palette_lines) != 2:
        raise SystemExit(
            f"ERROR: {label}: expected 2 Pallets/Resources entries, "
            f"found {len(palette_lines)}"
        )

    for index in palette_lines:
        updated = re.sub(
            r"`Pallets\\?`(?:[,、，])?\s*",
            "",
            lines[index],
            count=1,
        )

        if updated == lines[index] or "Pallets" in updated:
            raise SystemExit(
                f"ERROR: {label}: failed to remove Pallets entry"
            )

        if "`Resources" not in updated:
            raise SystemExit(
                f"ERROR: {label}: Resources entry was not preserved"
            )

        lines[index] = updated

    english_note = (
        "- The component palette is generated from built-in "
        "component definitions on first launch."
    )
    chinese_note = (
        "- 首次启动时，组件面板会根据内置组件定义自动生成。"
    )

    if english_note in text or chinese_note in text:
        raise SystemExit(f"ERROR: {label}: palette note already exists")

    english_examples = [
        i for i, line in enumerate(lines)
        if line.lstrip().startswith("- ")
        and "sample projects" in line.lower()
    ]

    chinese_examples = [
        i for i, line in enumerate(lines)
        if line.lstrip().startswith("- ")
        and "`examples\\" in line
        and "sample projects" not in line.lower()
    ]

    if len(english_examples) != 1 or len(chinese_examples) != 1:
        raise SystemExit(
            f"ERROR: {label}: README examples entries are not unique"
        )

    # Insert from bottom to top to preserve original line indices.
    insertions = [
        (english_examples[0] + 1, english_note + newline),
        (chinese_examples[0] + 1, chinese_note + newline),
    ]

    for index, note in sorted(insertions, reverse=True):
        lines.insert(index, note)

    return "".join(lines)


# ------------------------------------------------------------
# 1. package_release.py
# ------------------------------------------------------------

package_file = Path("tools/package_release.py")
package_text, package_bom, package_nl = read_text(package_file)

old_copy_block = package_nl.join([
    "        # dotnet publish only copies Content items; examples/ and Pallets/ are",
    "        # runtime data folders that are NOT in the csproj as Content. Search the",
    "        # source tree first, then fall back to Tmp/binary-test (previous build).",
    '        for folder in ("examples", "Pallets"):',
])

new_copy_block = package_nl.join([
    "        # dotnet publish does not copy examples/ as Content; copy it separately.",
    "        # Pallets/ is intentionally omitted. ComponentPaletteStorage creates it",
    "        # from ComponentDescriptorDictionary defaults on first launch.",
    '        for folder in ("examples",):',
])

if package_text.count(old_copy_block) != 1:
    raise SystemExit(
        "ERROR: package copy block is not unique; no changes made"
    )

updated_package = package_text.replace(old_copy_block, new_copy_block, 1)

updated_package = update_readme(
    updated_package,
    "package_release.py",
    package_nl,
)


# ------------------------------------------------------------
# 2. Release README template
# ------------------------------------------------------------

readme_file = Path("tools/release_assets/README_FIRST.md")
readme_text, readme_bom, readme_nl = read_text(readme_file)

updated_readme = update_readme(
    readme_text,
    "README_FIRST.md",
    readme_nl,
)


# ------------------------------------------------------------
# Write only after all validations succeeded.
# ------------------------------------------------------------

write_text(package_file, updated_package, package_bom)
write_text(readme_file, updated_readme, readme_bom)

print("Updated:", package_file)
print("Updated:", readme_file)
print("Pallets will no longer be included in release packages.")