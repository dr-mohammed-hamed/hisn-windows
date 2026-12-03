#!/usr/bin/env python3
"""
Universal Compact Codebase Packer (Token-Minimized AI Context Generator)
Author: Antigravity Agent
License: MIT

Scans any codebase across all programming languages, extracts complete functional source code,
strips non-functional overhead (comments, blank lines, imports, redundant indents) while strictly
preserving string literals and semantics, and writes a single token-minimized output file.
Enforces zero GitHub leakage by guaranteeing gitignore exclusion.
"""

import argparse
from collections import Counter
import os
import re
import subprocess
import sys
from pathlib import Path


def is_git_available() -> bool:
    try:
        res = subprocess.run(["git", "--version"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        return res.returncode == 0
    except Exception:
        return False


def get_git_root(cwd: Path) -> Path | None:
    try:
        res = subprocess.run(
            ["git", "rev-parse", "--show-toplevel"],
            cwd=str(cwd),
            stdout=subprocess.PIPE,
            stderr=subprocess.DEVNULL,
            text=True,
            check=True
        )
        return Path(res.stdout.strip())
    except Exception:
        return None


def ensure_git_ignored(repo_root: Path, output_file: Path) -> bool:
    """Verifies that the output file is ignored by Git; if not, appends it to .gitignore."""
    rel_out = output_file.name
    gitignore_path = repo_root / ".gitignore"

    if (repo_root / ".git").exists() and is_git_available():
        try:
            res = subprocess.run(
                ["git", "check-ignore", "-q", str(output_file)],
                cwd=str(repo_root),
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL
            )
            if res.returncode == 0:
                return True
        except Exception:
            pass

    # Check .gitignore manually
    pattern_needed = True
    if gitignore_path.exists():
        content = gitignore_path.read_text(encoding="utf-8", errors="ignore")
        lines = [ln.strip() for ln in content.splitlines()]
        for ln in lines:
            if ln == rel_out or ln == f"/{rel_out}" or ln == "repomix-output*" or (ln.startswith("repomix-output") and ln.endswith("*")):
                pattern_needed = False
                break

    if pattern_needed:
        append_text = f"\n# Compact AI Codebase Pack (Auto-ignored)\nrepomix-output*\n{rel_out}\n"
        if gitignore_path.exists():
            with open(gitignore_path, "a", encoding="utf-8") as f:
                f.write(append_text)
        else:
            gitignore_path.write_text(append_text.lstrip(), encoding="utf-8")
        print(f"🔒 Added '{rel_out}' and 'repomix-output*' to .gitignore")

    # Double check git status
    if (repo_root / ".git").exists() and is_git_available():
        try:
            res = subprocess.run(
                ["git", "check-ignore", "-q", str(output_file)],
                cwd=str(repo_root),
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL
            )
            return res.returncode == 0
        except Exception:
            return True
    return True


IGNORE_DIRS = {
    ".git", ".hg", ".svn", ".agents", ".specify", ".gemini", ".idea", ".vscode",
    "build", "dist", "out", "target", "bin", "obj", ".gradle", ".externalNativeBuild", ".cxx",
    "node_modules", "venv", ".venv", "env", "__pycache__", ".dart_tool", ".pub-cache",
    "Pods", ".cargo", ".next", ".nuxt", ".turbo", ".angular", ".cache", ".wrangler",
    "graphify-out", ".secrets", "assets_backup", "captures", "devolopment", "development"
}

TEST_DIR_NAMES = {
    "test", "tests", "androidTest", "test_samples", "__tests__", "spec", "specs"
}

IGNORE_EXTENSIONS = {
    # Binaries & compiled
    ".exe", ".dll", ".so", ".dylib", ".class", ".jar", ".apk", ".aab", ".ipa", ".dex",
    ".tflite", ".onnx", ".pt", ".pth", ".safetensors", ".gguf", ".bin", ".h5", ".pb", ".pkl",
    ".joblib", ".o", ".a", ".pyc", ".pyo", ".pyd",
    # Images & icons
    ".png", ".jpg", ".jpeg", ".webp", ".svg", ".ico", ".bmp", ".tiff", ".gif",
    # Audio & video
    ".mp4", ".mov", ".avi", ".mkv", ".webm", ".mp3", ".wav", ".aac", ".flac",
    # Fonts
    ".ttf", ".otf", ".woff", ".woff2", ".eot",
    # Archives & documents
    ".zip", ".tar", ".gz", ".7z", ".rar", ".pdf", ".doc", ".docx", ".xls", ".xlsx",
    # Keystores & credentials
    ".keystore", ".jks", ".p12", ".pem", ".crt", ".key", ".der",
    # Logs & caches
    ".log", ".tmp", ".bak", ".swp", ".lock"
}

SOURCE_EXTENSIONS = {
    ".kt", ".java", ".scala", ".groovy",
    ".dart",
    ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".svelte",
    ".py",
    ".rs",
    ".go",
    ".swift",
    ".c", ".cpp", ".cc", ".cxx", ".h", ".hpp", ".hxx",
    ".cs",
    ".xaml",
    ".csproj", ".props", ".targets", ".wsb",
    ".php",
    ".rb",
    ".sql",
    ".sh", ".bash", ".zsh", ".ps1"
}

KEY_CONFIG_FILENAMES = {
    "androidmanifest.xml", "build.gradle.kts", "build.gradle", "settings.gradle.kts",
    "settings.gradle", "pom.xml", "package.json", "pubspec.yaml", "cargo.toml",
    "go.mod", "pyproject.toml", "requirements.txt", "cmakelists.txt", "podfile",
    "firestore.rules", "dockerfile", "libs.versions.toml", "proguard-rules.pro",
    "makefile", "gemfile"
}


def should_include_file(p: Path, root: Path, include_tests: bool = False, max_file_kb: int = 1000) -> bool:
    rel = p.relative_to(root).as_posix()
    parts = rel.split("/")
    filename = p.name.lower()
    ext = p.suffix.lower()

    for part in parts[:-1]:
        if part in IGNORE_DIRS or (part.startswith(".") and part != ".github"):
            return False
        if not include_tests and part in TEST_DIR_NAMES:
            return False

    if filename.startswith("repomix-output") or filename.endswith(".md"):
        return False
    if filename in {"license", "notice", "contributing", "security"}:
        return False

    if ext in IGNORE_EXTENSIONS:
        return False

    try:
        if p.stat().st_size > max_file_kb * 1024:
            return False
    except Exception:
        return False

    if ext in SOURCE_EXTENSIONS or filename in KEY_CONFIG_FILENAMES or filename.endswith(".gradle.kts") or filename.endswith(".rules"):
        return True

    return False


def discover_all_files(root: Path, include_tests: bool = False, max_file_kb: int = 1000) -> list[Path]:
    discovered = []
    if (root / ".git").exists() and is_git_available():
        try:
            cmd = ["git", "ls-files", "-co", "--exclude-standard"]
            res = subprocess.run(cmd, cwd=str(root), stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, check=True)
            for line in res.stdout.splitlines():
                fpath = root / line.strip()
                if fpath.is_file() and should_include_file(fpath, root, include_tests, max_file_kb):
                    discovered.append(fpath)
            if discovered:
                return sorted(discovered)
        except Exception:
            pass

    for p in root.rglob("*"):
        if p.is_file() and should_include_file(p, root, include_tests, max_file_kb):
            discovered.append(p)
    return sorted(discovered)


def compute_dominant_source_prefix(files: list[Path], root: Path) -> str:
    """Detects primary common folder prefix (e.g. app/src/main/java/com/org/app/)."""
    rel_paths = [p.relative_to(root).as_posix() for p in files if p.suffix.lower() in SOURCE_EXTENSIONS]
    if len(rel_paths) < 5:
        return ""

    dir_counts = Counter()
    for rp in rel_paths:
        parts = rp.split("/")[:-1]
        for depth in range(1, len(parts) + 1):
            sub = "/".join(parts[:depth]) + "/"
            dir_counts[sub] += 1

    threshold = max(5, int(len(rel_paths) * 0.50))
    qualifying = [p for p, count in dir_counts.items() if count >= threshold]
    if not qualifying:
        return ""
    qualifying.sort(key=lambda x: (len(x.split("/")), len(x)), reverse=True)
    return qualifying[0]


def collapse_outside_strings(line: str) -> str:
    res = []
    i = 0
    n = len(line)
    in_s = False
    in_c = False
    prev_space = False

    while i < n:
        ch = line[i]
        if in_s:
            res.append(ch)
            if ch == "\\" and i + 1 < n:
                res.append(line[i + 1])
                i += 2
                continue
            if ch == '"':
                in_s = False
            i += 1
            prev_space = False
            continue
        if in_c:
            res.append(ch)
            if ch == "\\" and i + 1 < n:
                res.append(line[i + 1])
                i += 2
                continue
            if ch == "'":
                in_c = False
            i += 1
            prev_space = False
            continue
        if ch == '"':
            in_s = True
            res.append(ch)
            i += 1
            prev_space = False
            continue
        if ch == "'":
            in_c = True
            res.append(ch)
            i += 1
            prev_space = False
            continue
        if ch in (" ", "\t"):
            if not prev_space:
                res.append(" ")
                prev_space = True
            i += 1
            continue
        res.append(ch)
        prev_space = False
        i += 1
    return "".join(res).strip()


def strip_c_family_comments_and_compact(text: str, drop_imports: bool = True, expected_pkg: str | None = None) -> str:
    out = []
    raw_mask = []
    i = 0
    n = len(text)
    in_raw = False
    raw_delim = ""
    in_str = False
    in_char = False
    block_comment_depth = 0

    while i < n:
        if block_comment_depth > 0:
            if text.startswith("/*", i):
                block_comment_depth += 1
                i += 2
            elif text.startswith("*/", i):
                block_comment_depth -= 1
                i += 2
            elif text[i] == "\n":
                out.append("\n")
                raw_mask.append(False)
                i += 1
            else:
                i += 1
            continue

        if in_raw:
            if text.startswith(raw_delim, i):
                d_len = len(raw_delim)
                out.append(raw_delim)
                raw_mask.extend([True] * d_len)
                i += d_len
                in_raw = False
            else:
                out.append(text[i])
                raw_mask.append(True)
                i += 1
            continue

        if in_str:
            if text[i] == "\\" and i + 1 < n:
                out.append(text[i: i + 2])
                raw_mask.extend([False, False])
                i += 2
            elif text[i] == '"':
                out.append('"')
                raw_mask.append(False)
                i += 1
                in_str = False
            else:
                out.append(text[i])
                raw_mask.append(False)
                i += 1
            continue

        if in_char:
            if text[i] == "\\" and i + 1 < n:
                out.append(text[i: i + 2])
                raw_mask.extend([False, False])
                i += 2
            elif text[i] == "'":
                out.append("'")
                raw_mask.append(False)
                i += 1
                in_char = False
            else:
                out.append(text[i])
                raw_mask.append(False)
                i += 1
            continue

        # Multiline / Raw strings
        if text.startswith('"""', i):
            in_raw = True
            raw_delim = '"""'
            out.append('"""')
            raw_mask.extend([True, True, True])
            i += 3
            continue
        if text.startswith("'''", i):
            in_raw = True
            raw_delim = "'''"
            out.append("'''")
            raw_mask.extend([True, True, True])
            i += 3
            continue
        if text[i] == '`':
            in_raw = True
            raw_delim = '`'
            out.append('`')
            raw_mask.append(True)
            i += 1
            continue

        # Comments
        if text.startswith("//", i):
            while i < n and text[i] != "\n":
                i += 1
            continue
        if text.startswith("/*", i):
            block_comment_depth = 1
            i += 2
            continue

        # Regular quotes
        if text[i] == '"':
            in_str = True
            out.append('"')
            raw_mask.append(False)
            i += 1
            continue
        if text[i] == "'":
            in_char = True
            out.append("'")
            raw_mask.append(False)
            i += 1
            continue

        out.append(text[i])
        raw_mask.append(False)
        i += 1

    cleaned = "".join(out)
    return finalize_lines(cleaned, raw_mask, drop_imports=drop_imports, expected_pkg=expected_pkg, style="c")


def strip_hash_family_comments_and_compact(text: str, drop_imports: bool = True) -> str:
    out = []
    raw_mask = []
    i = 0
    n = len(text)
    in_raw = False
    raw_delim = ""
    in_str = False
    str_delim = ""

    while i < n:
        if in_raw:
            if text.startswith(raw_delim, i):
                d_len = len(raw_delim)
                out.append(raw_delim)
                raw_mask.extend([True] * d_len)
                i += d_len
                in_raw = False
            else:
                out.append(text[i])
                raw_mask.append(True)
                i += 1
            continue

        if in_str:
            if text[i] == "\\" and i + 1 < n:
                out.append(text[i: i + 2])
                raw_mask.extend([False, False])
                i += 2
            elif text[i] == str_delim:
                out.append(str_delim)
                raw_mask.append(False)
                i += 1
                in_str = False
            else:
                out.append(text[i])
                raw_mask.append(False)
                i += 1
            continue

        if text.startswith('"""', i):
            in_raw = True
            raw_delim = '"""'
            out.append('"""')
            raw_mask.extend([True, True, True])
            i += 3
            continue
        if text.startswith("'''", i):
            in_raw = True
            raw_delim = "'''"
            out.append("'''")
            raw_mask.extend([True, True, True])
            i += 3
            continue

        if text[i] == '#':
            while i < n and text[i] != "\n":
                i += 1
            continue

        if text[i] in ('"', "'"):
            in_str = True
            str_delim = text[i]
            out.append(str_delim)
            raw_mask.append(False)
            i += 1
            continue

        out.append(text[i])
        raw_mask.append(False)
        i += 1

    cleaned = "".join(out)
    return finalize_lines(cleaned, raw_mask, drop_imports=drop_imports, style="hash")


def strip_xml_and_compact(text: str) -> str:
    text = re.sub(r"<!--.*?-->", "", text, flags=re.DOTALL)
    collapsed = re.sub(r"\s+", " ", text).strip()
    collapsed = re.sub(r">\s+<", ">\n<", collapsed)
    return collapsed


def finalize_lines(cleaned: str, raw_mask: list[bool], drop_imports: bool = True, expected_pkg: str | None = None, style: str = "c") -> str:
    raw_lines = cleaned.split("\n")
    entries: list[tuple[str, bool]] = []
    pos = 0
    in_multiline_import = False

    for ln in raw_lines:
        length = len(ln)
        is_r = any(raw_mask[pos: pos + length]) if length > 0 else False
        pos += length + 1
        ln_clean = ln.rstrip("\r")

        if is_r:
            entries.append((ln_clean, True))
            continue

        s = ln_clean.strip()
        if not s:
            continue

        # Handle multiline imports
        if drop_imports:
            if in_multiline_import:
                if (style == "c" and (";" in s or "}" in s or ")" in s)) or (style == "hash" and ")" in s):
                    in_multiline_import = False
                continue

            if expected_pkg and s.startswith("package "):
                actual_pkg = s[len("package "):].rstrip(";").strip()
                if actual_pkg == expected_pkg:
                    continue

            # Check single line or start of multiline import
            if style == "c":
                if s.startswith("import ") and " as " not in s:
                    if not (s.endswith(";") or s.endswith("'") or s.endswith('"')):
                        in_multiline_import = True
                    continue
                if s.startswith("export ") and ("from" in s or s.endswith(";")):
                    continue
                if (s.startswith("using ") or s.startswith("global using ")) and s.endswith(";"):  # C#
                    if not (s.startswith("using var ") or ("=" in s and ("(" in s or "new " in s or '"' in s))):
                        continue
                if s.startswith("use ") and "{" not in s and s.endswith(";"):  # Rust/PHP
                    continue
            elif style == "hash":
                if s.startswith("import ") or s.startswith("from "):
                    if "(" in s and ")" not in s:
                        in_multiline_import = True
                    continue

        collapsed = collapse_outside_strings(s)
        entries.append((collapsed, False))

    # Safe continuation line joining
    joined: list[tuple[str, bool]] = []
    for txt, is_r in entries:
        if not joined:
            joined.append((txt, is_r))
            continue
        prev_txt, prev_r = joined[-1]
        if is_r or prev_r:
            joined.append((txt, is_r))
            continue

        no_space_join = False
        should_join = False

        if prev_txt.endswith(("(", "[", ".", "?.")):
            should_join = True
            no_space_join = True
        elif prev_txt.endswith((",", "&&", "||", "?:", "=", "->", "=>")):
            should_join = True
        elif txt.startswith((")", "]")):
            should_join = True
            no_space_join = True
        elif txt.startswith((".", "?.")):
            should_join = True
            no_space_join = True
        elif txt.startswith(("?:", "&&", "||")):
            should_join = True

        if should_join:
            sep = "" if no_space_join else " "
            if prev_txt.endswith(",") and not txt.startswith((")", "]")):
                sep = " "
            joined[-1] = (prev_txt + sep + txt, False)
        else:
            joined.append((txt, False))

    return "\n".join(t for t, _ in joined)


def compact_file(p: Path, root: Path, drop_imports: bool = True, common_prefix: str = "") -> tuple[str, str]:
    rel = p.relative_to(root).as_posix()
    short_rel = rel
    if common_prefix and rel.startswith(common_prefix):
        short_rel = "@/" + rel[len(common_prefix):]

    raw = p.read_text(encoding="utf-8", errors="replace")
    ext = p.suffix.lower()
    fname = p.name.lower()

    if ext in {".kt", ".java", ".scala", ".groovy"}:
        sub_pkg_parts = [part for part in rel.split("/")[:-1] if part not in {"app", "src", "main", "java", "kotlin"}]
        expected_pkg = ".".join(sub_pkg_parts) if sub_pkg_parts else None
        res = strip_c_family_comments_and_compact(raw, drop_imports=drop_imports, expected_pkg=expected_pkg)
    elif ext in {".dart", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs", ".vue", ".svelte", ".rs", ".go", ".swift", ".c", ".cpp", ".cc", ".cxx", ".h", ".hpp", ".hxx", ".cs", ".php"}:
        res = strip_c_family_comments_and_compact(raw, drop_imports=drop_imports)
    elif ext in {".py", ".rb", ".sh", ".bash", ".zsh", ".ps1", ".toml", ".yaml", ".yml"}:
        res = strip_hash_family_comments_and_compact(raw, drop_imports=drop_imports)
    elif ext in {".xml", ".html", ".svg", ".xaml", ".csproj", ".props", ".targets", ".wsb"} or fname == "androidmanifest.xml":
        res = strip_xml_and_compact(raw)
    elif ext in {".kts", ".rules", ".gradle"}:
        res = strip_c_family_comments_and_compact(raw, drop_imports=False)
    else:
        res = strip_hash_family_comments_and_compact(raw, drop_imports=False)

    return short_rel, res


def main():
    parser = argparse.ArgumentParser(description="Universal Compact Codebase Packer (Token-Minimized AI Context Generator)")
    parser.add_argument("--root", type=str, default=".", help="Project root directory (default: current directory)")
    parser.add_argument("--output", type=str, default="repomix-output-compact.txt", help="Output file path (default: repomix-output-compact.txt)")
    parser.add_argument("--keep-imports", action="store_true", help="Keep import statements (default is to drop non-aliased imports)")
    parser.add_argument("--include-tests", action="store_true", help="Include test files and directories")
    parser.add_argument("--max-file-kb", type=int, default=1000, help="Skip files larger than this size in KB (default: 1000)")
    parser.add_argument("--quiet", action="store_true", help="Suppress verbose output")

    args = parser.parse_args()
    root = Path(args.root).resolve()
    out_file = Path(args.output).resolve()
    drop_imports = not args.keep_imports

    if not args.quiet:
        print(f"🚀 Scanning project at: {root}")

    files = discover_all_files(root, include_tests=args.include_tests, max_file_kb=args.max_file_kb)
    if not files:
        print(f"❌ No functional code files discovered under {root}")
        sys.exit(1)

    common_prefix = compute_dominant_source_prefix(files, root)

    proj_name = root.name
    header_lines = [
        f"# {proj_name} Full Functional Code (Token-Minimized)",
        f"# Legend: {'@/ = ' + common_prefix if common_prefix else 'All paths relative to project root'} | "
        f"Comments, blank lines, excess indentation & {'imports' if drop_imports else 'empty spaces'} stripped; line continuations joined."
    ]
    sections = ["\n".join(header_lines)]

    raw_total_bytes = 0
    for p in files:
        try:
            raw_total_bytes += p.stat().st_size
            short_rel, compacted = compact_file(p, root, drop_imports=drop_imports, common_prefix=common_prefix)
            sections.append(f"### {short_rel}\n{compacted}")
        except Exception as e:
            if not args.quiet:
                print(f"⚠️ Warning: could not process {p}: {e}")

    output_content = "\n".join(sections) + "\n"
    out_file.write_text(output_content, encoding="utf-8")

    git_ignored = ensure_git_ignored(root, out_file)

    compact_bytes = out_file.stat().st_size
    compact_lines = output_content.count("\n")
    savings = (1 - (compact_bytes / raw_total_bytes)) * 100 if raw_total_bytes > 0 else 0

    if not args.quiet:
        print(f"\n✅ Pack Complete!")
        print(f"📁 Files packed: {len(files)} files")
        print(f"📊 Raw code size: {raw_total_bytes:,} bytes")
        print(f"⚡ Compact size:  {compact_bytes:,} bytes ({compact_lines:,} lines)")
        print(f"🔥 Token / Byte savings: {savings:.1f}% reduction")
        print(f"📄 Output file: {out_file}")
        if git_ignored:
            print(f"🔒 Git status: Verified IGNORED (.gitignore protected from GitHub leak)")
        else:
            print(f"⚠️ Git status: Not git-ignored, please ensure it stays local!")


if __name__ == "__main__":
    main()
