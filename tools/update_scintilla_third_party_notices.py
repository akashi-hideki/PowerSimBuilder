from pathlib import Path

target = Path("THIRD-PARTY-NOTICES.md")
raw = target.read_bytes()
has_bom = raw.startswith(b"\xef\xbb\xbf")

text = raw.decode("utf-8-sig" if has_bom else "utf-8")
newline = "\r\n" if b"\r\n" in raw else "\n"

start_marker = "Scintilla5.NET (MIT License)"
end_marker = "## Test Data: Reference-FMUs"

if text.count(start_marker) != 1:
    raise SystemExit("ERROR: Scintilla.NET section not unique")

if text.count(end_marker) != 1:
    raise SystemExit("ERROR: Reference-FMUs section not unique")

start = text.index(start_marker)
end = text.index(end_marker, start)

replacement = """## Scintilla5.NET 7.1.1 (.NET wrapper)

Project: https://github.com/desjarlais/Scintilla.NET
Release: v7.1.1
Source revision: dabd25c00683049cef0a98a25e8410da3617778a

The MIT License (MIT)

Copyright (c) 2017, Jacob Slusser, https://github.com/jacobslusser,
Copyright (c) 2020-2022 VPKSoft
Copyright (c) 2023 desjarlais

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.


## Scintilla 5.6.7 and Lexilla 5.5.4 (native DLLs)

Scintilla.dll and Lexilla.dll are distributed under the following license.

License for Lexilla, Scintilla, and SciTE

Copyright 1998-2021 by Neil Hodgson <neilh@scintilla.org>

All Rights Reserved

Permission to use, copy, modify, and distribute this software and its
documentation for any purpose and without fee is hereby granted,
provided that the above copyright notice appear in all copies and that
both that copyright notice and this permission notice appear in
supporting documentation.

NEIL HODGSON DISCLAIMS ALL WARRANTIES WITH REGARD TO THIS
SOFTWARE, INCLUDING ALL IMPLIED WARRANTIES OF MERCHANTABILITY
AND FITNESS, IN NO EVENT SHALL NEIL HODGSON BE LIABLE FOR ANY
SPECIAL, INDIRECT OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS,
WHETHER IN AN ACTION OF CONTRACT, NEGLIGENCE OR OTHER
TORTIOUS ACTION, ARISING OUT OF OR IN CONNECTION WITH THE USE
OR PERFORMANCE OF THIS SOFTWARE.


"""

replacement = replacement.replace("\n", newline)
updated = text[:start] + replacement + text[end:]

bom = b"\xef\xbb\xbf" if has_bom else b""
target.write_bytes(bom + updated.encode("utf-8"))
print("Updated:", target)