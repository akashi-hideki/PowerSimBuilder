from pathlib import Path

target = Path("tools/package_release.py")
data = target.read_bytes()

if data.startswith(b"\xef\xbb\xbf"):
    raise SystemExit("ERROR: UTF-8 BOM detected; no changes made")

text = data.decode("utf-8")

old_arg = '    ap.add_argument("--out", default="dist")\n'
new_arg = (
    '    ap.add_argument("--out", default="dist")\n'
    '    ap.add_argument(\n'
    '        "--stage-root",\n'
    '        default=str(ROOT / "tmp" / "release_stage"),\n'
    '        help="base directory for release staging (default: tmp/release_stage)",\n'
    '    )\n'
)

old_stage = '    stage = ROOT / "tmp" / "release_stage" / name\n'
new_stage = '    stage = Path(a.stage_root).resolve() / name\n'

if text.count(old_arg) != 1:
    raise SystemExit("ERROR: argument insertion target is not unique; no changes made")

if text.count(old_stage) != 1:
    raise SystemExit("ERROR: stage path target is not unique; no changes made")

text = text.replace(old_arg, new_arg, 1)
text = text.replace(old_stage, new_stage, 1)

target.write_bytes(text.encode("utf-8"))
print("Updated:", target)