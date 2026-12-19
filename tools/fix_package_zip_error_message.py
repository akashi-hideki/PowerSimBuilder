from pathlib import Path

target = Path("tools/package_release.py")
data = target.read_bytes()

if data.startswith(b"\xef\xbb\xbf"):
    raise SystemExit("ERROR: UTF-8 BOM detected")

text = data.decode("utf-8")

old = (
    '                "excluded file(s) found in ZIP:\\\\n  - "\n'
    '                + "\\\\n  - ".join(excluded_members)\n'
)
new = (
    '                "excluded file(s) found in ZIP:\\n  - "\n'
    '                + "\\n  - ".join(excluded_members)\n'
)

if text.count(old) != 1:
    raise SystemExit("ERROR: target not unique; no changes made")

target.write_bytes(text.replace(old, new, 1).encode("utf-8"))
print("Fixed ZIP validation error message")