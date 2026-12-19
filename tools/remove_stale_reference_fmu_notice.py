from pathlib import Path

target = Path("THIRD-PARTY-NOTICES.md")
raw = target.read_bytes()

has_bom = raw.startswith(b"\xef\xbb\xbf")
text = raw.decode("utf-8-sig" if has_bom else "utf-8")

newline = "\r\n" if b"\r\n" in raw else "\n"
marker = "## Test Data: Reference-FMUs"

if text.count(marker) != 1:
    raise SystemExit(
        "ERROR: Reference-FMUs section is not unique; no changes made"
    )

start = text.index(marker)

# この節がファイル末尾にあることを確認
if text[start:].strip() == "":
    raise SystemExit("ERROR: empty section; no changes made")

updated = text[:start].rstrip("\r\n") + newline

bom = b"\xef\xbb\xbf" if has_bom else b""
target.write_bytes(bom + updated.encode("utf-8"))

print("Removed stale Reference-FMUs notice:", target)