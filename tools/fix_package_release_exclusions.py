
from pathlib import Path
import re

TARGET = Path("tools/package_release.py")

OLD_IGNORE = '''def ignore(_d, names):
    return [n for n in names if n in SKIP_DIRS or Path(n).suffix in SKIP_SUFFIX]
'''

NEW_IGNORE = '''def is_excluded_package_file(name):
    """Return True for backup files and Python test modules."""
    if re.search(r"\\.bak(?:_|$)", name, re.IGNORECASE):
        return True

    lower_name = name.lower()
    return lower_name.startswith("test_") and lower_name.endswith(".py")


def ignore(_d, names):
    return [
        n for n in names
        if n in SKIP_DIRS
        or Path(n).suffix.lower() in SKIP_SUFFIX
        or is_excluded_package_file(n)
    ]
'''

OLD_STAGE_CHECK = '''    # Required package files
    need = ["PowerSimBuilder.exe", "README_FIRST.md", f"catalog/{CATALOG_NAME}", "Resources/catalog_sources.json",
'''

NEW_STAGE_CHECK = '''    # Reject backup files and Python test modules in the staged package.
    excluded_files = [
        p.relative_to(stage).as_posix()
        for p in stage.rglob("*")
        if p.is_file() and is_excluded_package_file(p.name)
    ]
    if excluded_files:
        errs.extend(
            f"excluded file found in package stage: {name}"
            for name in excluded_files
        )

    # Required package files
    need = ["PowerSimBuilder.exe", "README_FIRST.md", f"catalog/{CATALOG_NAME}", "Resources/catalog_sources.json",
'''

OLD_ZIP_CHECK = '''        if z.testzip() is not None:
            die("zip integrity check failed")

        for filename, expected_hash in EXPECTED_NATIVE_DLL_SHA256.items():
'''

NEW_ZIP_CHECK = '''        if z.testzip() is not None:
            die("zip integrity check failed")

        excluded_members = [
            member for member in z.namelist()
            if is_excluded_package_file(Path(member).name)
        ]
        if excluded_members:
            die(
                "excluded file(s) found in ZIP:\\\\n  - "
                + "\\\\n  - ".join(excluded_members)
            )

        for filename, expected_hash in EXPECTED_NATIVE_DLL_SHA256.items():
'''

def replace_once(source, old, new, label):
    count = source.count(old)
    if count != 1:
        raise RuntimeError(
            f"{label}: expected exactly one match, found {count}. "
            "No changes were written."
        )
    return source.replace(old, new, 1)


def main():
    if not TARGET.is_file():
        raise FileNotFoundError(TARGET)

    source = TARGET.read_text(encoding="utf-8")

    if "def is_excluded_package_file(" in source:
        raise RuntimeError("The exclusion helper already exists; refusing to patch.")

    updated = source
    updated = replace_once(updated, OLD_IGNORE, NEW_IGNORE, "ignore function")
    updated = replace_once(
        updated, OLD_STAGE_CHECK, NEW_STAGE_CHECK, "stage validation"
    )
    updated = replace_once(
        updated, OLD_ZIP_CHECK, NEW_ZIP_CHECK, "ZIP validation"
    )

    # Verify the patched source parses before writing.
    compile(updated, str(TARGET), "exec")

    TARGET.write_text(updated, encoding="utf-8", newline="\n")
    print(f"Patched: {TARGET}")
    print("Added backup/test-file exclusions and stage/ZIP validation.")


if __name__ == "__main__":
    main()
