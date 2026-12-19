from pathlib import Path


def read_utf8(path):
    raw = path.read_bytes()
    has_bom = raw.startswith(b"\xef\xbb\xbf")
    text = raw.decode("utf-8-sig" if has_bom else "utf-8")
    newline = "\r\n" if b"\r\n" in raw else "\n"
    return text, has_bom, newline


def write_utf8(path, text, has_bom):
    bom = b"\xef\xbb\xbf" if has_bom else b""
    path.write_bytes(bom + text.encode("utf-8"))


# 1. Remove unused NuGet reference.
csproj = Path("PowerSimBuilder.csproj")
text, has_bom, newline = read_utf8(csproj)

old = newline.join([
    '  <ItemGroup>',
    '    <PackageReference Include="ncalc" Version="1.3.8" />',
    '  </ItemGroup>',
]) + newline

if text.count(old) != 1:
    raise SystemExit(
        "ERROR: NCalc PackageReference block not unique; no changes made"
    )

updated_csproj = text.replace(old, "", 1)


# 2. Remove the NCalc notice, since it is not redistributed.
notices = Path("THIRD-PARTY-NOTICES.md")
notice_text, notice_bom, _ = read_utf8(notices)

ncalc_marker = "License notice for ncalc (v1.3.8)"
scintilla_marker = "## Scintilla5.NET 7.1.1 (.NET wrapper)"

if not notice_text.startswith(ncalc_marker):
    raise SystemExit(
        "ERROR: NCalc notice is not at the expected location"
    )

if notice_text.count(scintilla_marker) != 1:
    raise SystemExit(
        "ERROR: Scintilla section not unique; no changes made"
    )

scintilla_pos = notice_text.index(scintilla_marker)
ncalc_section = notice_text[:scintilla_pos]

if "http://ncalc.codeplex.com/license" not in ncalc_section:
    raise SystemExit(
        "ERROR: unexpected NCalc notice content"
    )

updated_notices = notice_text[scintilla_pos:]


# Write only after both targets have passed validation.
write_utf8(csproj, updated_csproj, has_bom)
write_utf8(notices, updated_notices, notice_bom)

print("Removed unused NCalc PackageReference")
print("Removed non-redistributed NCalc notice")