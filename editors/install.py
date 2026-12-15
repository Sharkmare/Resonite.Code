"""Copies a Resonite Code editor package into an editor's own folder.

    python editors/install.py vscode|visualstudio|sublime [--target FOLDER] [--dry-run] [--no-server]

Without --target the editor's default user folder for this platform is used:
    vscode        ~/.vscode/extensions/sharkmare.resonite-code-<version>
    visualstudio  %USERPROFILE%/.vs/Extensions/ResoniteCode           (Windows only)
    sublime       the Packages folder of Sublime Text 4 (%APPDATA%, ~/Library/Application Support or ~/.config)
A package already at the target is replaced. Restart VS Code; reopen files in Visual Studio; Sublime reloads itself.
For VS Code and Sublime Text the language server (resonite-code lsp) is published into the package's server/
folder with `dotnet publish`, unless --no-server is given; it needs the .NET 11 runtime to run.
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import shutil
import subprocess
import sys
from pathlib import Path

EDITORS = Path(__file__).resolve().parent
PACKAGE_FOLDERS = {
    "vscode": EDITORS / "vscode",
    "visualstudio": EDITORS / "visualstudio" / "ResoniteCode",
    "sublime": EDITORS / "sublime" / "ResoniteCode",
}
SUBLIME_PACKAGE_NAME = "ResoniteCode"
CLI_PROJECT = EDITORS.parent / "dotnet" / "src" / "Resonite.Code.Cli"
SERVER_FOLDER = "server"
EDITORS_WITH_SERVER = ("vscode", "sublime")
VISUAL_STUDIO_PACKAGE_NAME = "ResoniteCode"


def sublime_packages_folder() -> Path:
    system = platform.system()
    if system == "Windows":
        return Path(os.environ["APPDATA"]) / "Sublime Text" / "Packages"
    if system == "Darwin":
        return Path.home() / "Library" / "Application Support" / "Sublime Text" / "Packages"
    return Path.home() / ".config" / "sublime-text" / "Packages"


def default_target(editor: str) -> Path:
    if editor == "vscode":
        manifest = json.loads((PACKAGE_FOLDERS["vscode"] / "package.json").read_text(encoding="utf-8"))
        folder_name = f"{manifest['publisher'].lower()}.{manifest['name']}-{manifest['version']}"
        return Path.home() / ".vscode" / "extensions" / folder_name
    if editor == "visualstudio":
        if platform.system() != "Windows":
            raise SystemExit("Visual Studio runs on Windows only; pass --target to copy the package elsewhere")
        return Path(os.environ["USERPROFILE"]) / ".vs" / "Extensions" / VISUAL_STUDIO_PACKAGE_NAME
    return sublime_packages_folder() / SUBLIME_PACKAGE_NAME


def publish_server_command(target: Path) -> list[str]:
    return ["dotnet", "publish", str(CLI_PROJECT), "--configuration", "Release", "--output", str(target / SERVER_FOLDER), "--nologo"]


def install(editor: str, target: Path, dry_run: bool, with_server: bool) -> None:
    source = PACKAGE_FOLDERS[editor]
    print(f"{'would copy' if dry_run else 'copying'} {source} to {target}")
    publish = publish_server_command(target) if with_server and editor in EDITORS_WITH_SERVER else None
    if publish:
        print(f"{'would run' if dry_run else 'running'} {' '.join(publish)}")
    if dry_run:
        return
    if target.exists():
        shutil.rmtree(target)
    shutil.copytree(source, target)
    if publish:
        subprocess.run(publish, check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("editor", choices=sorted(PACKAGE_FOLDERS))
    parser.add_argument("--target", type=Path, help="the folder to copy the package into")
    parser.add_argument("--dry-run", action="store_true", help="print where the package would go")
    parser.add_argument("--no-server", action="store_true", help="copy the package without publishing the language server")
    arguments = parser.parse_args()
    install(arguments.editor, arguments.target or default_target(arguments.editor), arguments.dry_run, not arguments.no_server)
    return 0


if __name__ == "__main__":
    sys.exit(main())
