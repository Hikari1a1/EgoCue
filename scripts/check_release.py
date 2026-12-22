"""Check the source release directory, Git index, or a committed checkout."""
import argparse
import ast
import json
import os
import re
import subprocess
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
REQUIRED = {
    ".github/ISSUE_TEMPLATE/bug_report.md",
    ".github/ISSUE_TEMPLATE/feature_request.md",
    ".github/pull_request_template.md",
    ".github/workflows/release-check.yml",
    ".gitignore",
    "CONTRIBUTING.md",
    "LICENSE",
    "NOTICE",
    "README.md",
    "THIRD_PARTY.md",
    "Assets/Animations/Character.controller",
    "Assets/Animations/Generated/Idle.anim",
    "Assets/Scripts/Agents/AvatarRig.cs",
    "Assets/Scripts/Agents/LiveMotion.cs",
    "Assets/Scripts/Editor/VisualLabBuilder.cs",
    "Assets/Scripts/OptionalSpeech.cs",
    "Assets/Scripts/VisualLab.cs",
    "Packages/manifest.json",
    "Packages/packages-lock.json",
    "ProjectSettings/ProjectVersion.txt",
    "scripts/check_release.py",
    "tools/ardy/ardy_server.py",
    "tools/ardy/plans.py",
    "tools/ardy/prompts.json",
    "tools/visual_lab/encode_quantized.py",
    "tools/visual_lab/planner.py",
}
ROOT_FILES = {"LICENSE", "NOTICE", "README.md", "THIRD_PARTY.md", ".gitignore"}
SOURCE_TYPES = {
    "Assets/Animations/": {".anim", ".controller", ".meta"},
    "Assets/Scripts/": {".cs", ".md", ".meta"},
    "Assets/Settings/": {".asset", ".meta"},
    "Packages/": {".json"},
    "ProjectSettings/": {".asset", ".json", ".txt"},
    "tools/ardy/": {".py", ".json", ".md"},
    "tools/visual_lab/": {".py", ".json", ".md"},
}
PRIVATE_NAMES = re.compile(r"(?i)(?:^|[/_.-])(?:subtitles?|visualLabVoice|ema_voice|speech_cache)(?:$|[/_.-])")
PATTERNS = {
    "private key": re.compile(r"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----"),
    "credential token": re.compile(
        r"\b(?:sk-(?:proj-)?[A-Za-z0-9_-]{20,}|hf_[A-Za-z0-9]{24,}|"
        r"gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|"
        r"(?:AKIA|ASIA)[A-Z0-9]{16}|AIza[A-Za-z0-9_-]{35})\b"
    ),
    "hard-coded credential": re.compile(
        r'''(?im)^\s*["']?(?:api[_-]?key|access[_-]?token|client[_-]?secret|password)["']?\s*[:=]\s*["'][^"'\n]{8,}["']'''
    ),
    "local user path": re.compile(r"(?i)\b[a-z]:[/\\]+(?:users|documents and settings)[/\\]+|/(?:home|Users)/[\w.-]+"),
    "private Unity setting": re.compile(
        r"(?mi)^\s*(?:cloudProjectId|organizationId|AndroidKeystoreName|metroCertificatePassword|"
        r"appleDeveloperTeamID):[^\S\n]*\S+[^\n]*$"
    ),
}


def git(*args):
    return subprocess.check_output(["git", *args], cwd=ROOT)


def index_entries(staged):
    repository = Path(os.fsdecode(git("rev-parse", "--show-toplevel").strip())).resolve()
    if repository != ROOT:
        raise ValueError("Git root must match the release directory")
    if staged:
        entries = git("ls-files", "--stage", "-z").split(b"\0")
        for entry in filter(None, entries):
            info, path = entry.split(b"\t", 1)
            mode, blob, stage = info.decode("ascii").split()
            if stage != "0":
                raise ValueError(f"Unresolved Git index entry: {os.fsdecode(path)}")
            yield os.fsdecode(path), mode, blob
    else:
        for entry in filter(None, git("ls-tree", "-r", "-z", "HEAD").split(b"\0")):
            info, path = entry.split(b"\t", 1)
            mode, _, blob = info.decode("ascii").split()
            yield os.fsdecode(path), mode, blob


def directory_entries():
    for current, folders, files in os.walk(ROOT):
        folders[:] = [name for name in folders if name != ".git"]
        for folder in folders[:]:
            path = Path(current, folder)
            if path.is_symlink():
                folders.remove(folder)
                yield path.relative_to(ROOT).as_posix(), "120000", None
        for name in files:
            path = Path(current, name)
            yield path.relative_to(ROOT).as_posix(), "120000" if path.is_symlink() else "100644", None


def allowed(path):
    if PRIVATE_NAMES.search(path):
        return False
    if path in ROOT_FILES or path in REQUIRED:
        return True
    if path in {"Assets/Animations.meta", "Assets/Scripts.meta", "Assets/Settings.meta"}:
        return True
    return any(path.startswith(prefix) and Path(path).suffix in types for prefix, types in SOURCE_TYPES.items())


def check(entries):
    errors = []
    found = set()
    documents = {}
    for path, mode, blob in entries:
        found.add(path)
        if mode not in {"100644", "100755"} or not allowed(path):
            errors.append(f"{path}: outside the source release or not a regular file")
            continue
        data = git("cat-file", "blob", blob) if blob else (ROOT / path).read_bytes()
        if len(data) > 4_000_000 or b"\0" in data:
            errors.append(f"{path}: expected a small text file")
            continue
        try:
            content = data.decode("utf-8-sig").replace("\r\n", "\n")
            if path.endswith(".py"):
                ast.parse(content, filename=path)
            if path.endswith(".json"):
                json.loads(content)
        except (UnicodeError, SyntaxError, ValueError):
            errors.append(f"{path}: invalid text or syntax")
            continue
        for name, pattern in PATTERNS.items():
            # This file defines signatures as source text. The checker scans every
            # other deliverable, and the checker's code remains in scope for syntax.
            if path != "scripts/check_release.py" and pattern.search(content):
                errors.append(f"{path}: {name}")
        if path in ROOT_FILES:
            documents[path] = content

    for path in sorted(REQUIRED - found):
        errors.append(f"{path}: required file missing")
    license_text = documents.get("LICENSE", "")
    if not all(term in license_text for term in (
        "Version 2.0, January 2004", "Grant of Patent License", "END OF TERMS AND CONDITIONS"
    )):
        errors.append("LICENSE: expected the full Apache-2.0 text")
    readme = documents.get("README.md", "")
    third_party = documents.get("THIRD_PARTY.md", "")
    models = re.findall(r"(?m)^hf download (\S+)", readme)
    if not models:
        errors.append("README.md: no model downloads documented")
    for model in models:
        if f"https://huggingface.co/{model}" not in third_party:
            errors.append(f"THIRD_PARTY.md: model terms are missing for {model}")
    for term in ("Built with Meta Llama 3", "Application.persistentDataPath", "THIRD_PARTY.md"):
        if term not in readme:
            errors.append(f"README.md: missing disclosure for {term}")
    return found, errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--staged", action="store_true", help="inspect Git's full staged snapshot")
    mode.add_argument("--tracked", action="store_true", help="inspect all files committed at HEAD")
    args = parser.parse_args()
    try:
        entries = index_entries(args.staged) if args.staged or args.tracked else directory_entries()
        found, errors = check(entries)
    except (OSError, ValueError, subprocess.CalledProcessError) as error:
        parser.exit(1, f"Could not read release snapshot ({type(error).__name__}).\n")
    if errors:
        parser.exit(1, "Release check failed:\n" + "\n".join(sorted(set(errors))) + "\n")
    print(f"Release check passed ({len(found)} files).")


if __name__ == "__main__":
    main()
