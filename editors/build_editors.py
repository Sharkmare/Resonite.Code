"""Writes every editor package's grammar and settings from the one source in editors/grammar/.

    python editors/build_editors.py           write the generated files
    python editors/build_editors.py --check   exit 1 when a generated file is missing or out of date

VS Code and Visual Studio read the TextMate grammar as JSON; Sublime Text reads it as a property list
(.tmLanguage). The comment settings of Sublime come from the same language configuration VS Code reads.
Visual Studio's loose extension folder reads only the grammar (Syntaxes/); its language configuration needs a VSIX.
"""
from __future__ import annotations

import argparse
import json
import plistlib
import sys
from pathlib import Path

EDITORS = Path(__file__).resolve().parent
GRAMMAR_SOURCE = EDITORS / "grammar" / "rcode.tmLanguage.json"
CONFIGURATION_SOURCE = EDITORS / "grammar" / "language-configuration.json"
SUBLIME_PACKAGE = EDITORS / "sublime" / "ResoniteCode"
VISUAL_STUDIO_PACKAGE = EDITORS / "visualstudio" / "ResoniteCode"
JSON_ONLY_KEYS = ("$schema",)


def json_text(value: dict) -> bytes:
    return (json.dumps(value, indent=2, ensure_ascii=False) + "\n").encode("utf-8")


def plist_bytes(value: dict) -> bytes:
    return plistlib.dumps(value, sort_keys=False)


def sublime_grammar(grammar: dict) -> dict:
    return {key: value for key, value in grammar.items() if key not in JSON_ONLY_KEYS}


def sublime_comment_settings(configuration: dict, scope: str) -> dict:
    line_comment = configuration["comments"]["lineComment"]
    return {
        "name": "Comments",
        "scope": scope,
        "settings": {"shellVariables": [{"name": "TM_COMMENT_START", "value": line_comment + " "}]},
    }


def generated_files() -> dict[Path, bytes]:
    grammar = json.loads(GRAMMAR_SOURCE.read_text(encoding="utf-8"))
    configuration = json.loads(CONFIGURATION_SOURCE.read_text(encoding="utf-8"))
    grammar_json = json_text(grammar)
    configuration_json = json_text(configuration)
    return {
        EDITORS / "vscode" / "syntaxes" / "rcode.tmLanguage.json": grammar_json,
        EDITORS / "vscode" / "language-configuration.json": configuration_json,
        VISUAL_STUDIO_PACKAGE / "Syntaxes" / "rcode.tmLanguage.json": grammar_json,
        SUBLIME_PACKAGE / "ResoniteCode.tmLanguage": plist_bytes(sublime_grammar(grammar)),
        SUBLIME_PACKAGE / "Comments.tmPreferences": plist_bytes(sublime_comment_settings(configuration, grammar["scopeName"])),
    }


def stale_files(files: dict[Path, bytes]) -> list[Path]:
    return [path for path, content in files.items() if not path.exists() or path.read_bytes() != content]


def write_files(files: dict[Path, bytes]) -> None:
    for path, content in files.items():
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(content)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="only report generated files that are out of date")
    arguments = parser.parse_args()
    files = generated_files()
    if arguments.check:
        stale = stale_files(files)
        for path in stale:
            print(f"out of date: {path.relative_to(EDITORS.parent).as_posix()} (run python editors/build_editors.py)")
        print(f"{len(files) - len(stale)} of {len(files)} generated editor files are current")
        return 1 if stale else 0
    write_files(files)
    print(f"wrote {len(files)} editor files")
    return 0


if __name__ == "__main__":
    sys.exit(main())
