1>2# : vim: set ft=python: ^
'''
@echo off & cd %~dp0.. & bin\\uv.exe run python "%~dpf0" %* & exit /b ::'''
"""Build a self-distributed release: Velopack Setup.exe + update packages,
optionally uploaded to GitHub Releases (which installed copies poll for
updates; see Orion/Services/AppUpdater.cs).

Usage (from anywhere; runs at the repo root):
    scripts\\release_velopack.py.cmd                 build + pack only
    scripts\\release_velopack.py.cmd --upload        ... and upload as a DRAFT release
    scripts\\release_velopack.py.cmd --upload --publish   ... and publish it
    scripts\\release_velopack.py.cmd --skip-build    pack an existing publish\\ dir

Steps:
  1. publish.bat -> publish\\orion-win-<VERSION>\\ (self-contained payload)
  2. vpk download github -> previous release into publish\\velopack\\, so
     vpk pack can produce a delta package against it
  3. vpk pack -> publish\\velopack\\: <id>-win-Setup.exe, full + delta
     .nupkg, releases.win.json, a portable zip
  4. (--upload) vpk upload github -> release tagged v<VERSION>; versions with
     a SemVer prerelease suffix (e.g. 0.4.1-ms.4.rc.2) are marked prerelease

The GitHub token comes from GITHUB_TOKEN, else `gh auth token`.

PACK_ID must never change once a release has shipped: it is the install
folder name (%LocalAppData%\\<PACK_ID>) and the update identity. It must also
differ from the browser's data folder (%LocalAppData%\\com.kagi.orion), which
an uninstall must never touch.
"""
import argparse
import os
import shutil
import subprocess
import sys
from pathlib import Path

PACK_ID = "one.doubl.orionbrowser"
PACK_TITLE = "Orion Browser"
PACK_AUTHORS = "DoublOne Studios"
REPO_URL = "https://github.com/DoublOne-Studios/orion-windows"
CHANNEL = "win"

ROOT = Path.cwd()
OUT_DIR = ROOT / "publish" / "velopack"


def run(cmd: list[str], **kw) -> None:
    print(">", " ".join(cmd), flush=True)
    subprocess.run(cmd, check=True, **kw)


def vpk(*args: str) -> None:
    run(["dotnet", "tool", "run", "vpk", *args])


def github_token() -> str:
    token = os.environ.get("GITHUB_TOKEN", "")
    if token:
        return token
    gh = shutil.which("gh") or r"C:\Program Files\GitHub CLI\gh.exe"
    try:
        return subprocess.run([gh, "auth", "token"], check=True,
                              capture_output=True, text=True).stdout.strip()
    except (OSError, subprocess.CalledProcessError):
        sys.exit("No GitHub token: set GITHUB_TOKEN or run `gh auth login`.")


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__,
                                 formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--skip-build", action="store_true",
                    help="reuse an existing publish\\orion-win-<VERSION> dir")
    ap.add_argument("--upload", action="store_true",
                    help="upload to GitHub Releases (as a draft unless --publish)")
    ap.add_argument("--publish", action="store_true",
                    help="with --upload: publish the release instead of leaving a draft")
    args = ap.parse_args()
    if args.publish and not args.upload:
        ap.error("--publish requires --upload")

    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    payload = ROOT / "publish" / f"orion-win-{version}"

    if not args.skip_build:
        run(["cmd", "/c", str(ROOT / "publish.bat")])
    if not (payload / "Orion.exe").exists():
        sys.exit(f"Missing payload: {payload}\\Orion.exe (run without --skip-build)")

    run(["dotnet", "tool", "restore"])
    # Start clean: everything here is either produced by this run or
    # re-downloaded from GitHub below. Leftovers from an earlier local pack of
    # the same (unreleased) version would make vpk refuse to pack it again.
    if OUT_DIR.exists():
        shutil.rmtree(OUT_DIR)
    OUT_DIR.mkdir(parents=True)
    token = github_token() if args.upload else os.environ.get("GITHUB_TOKEN", "")

    # Previous release, for the delta package. A first release (or no network)
    # simply produces a full package only.
    try:
        dl = ["download", "github", "--repoUrl", REPO_URL, "--channel", CHANNEL,
              "--outputDir", str(OUT_DIR), "--pre"]
        if token:
            dl += ["--token", token]
        vpk(*dl)
    except subprocess.CalledProcessError:
        print("No previous release downloaded; packing a full release only.")

    vpk("pack",
        "--packId", PACK_ID,
        "--packVersion", version,
        "--packTitle", PACK_TITLE,
        "--packAuthors", PACK_AUTHORS,
        "--packDir", str(payload),
        "--mainExe", "Orion.exe",
        "--icon", str(ROOT / "Orion" / "Assets" / "orion.ico"),
        "--channel", CHANNEL,
        "--outputDir", str(OUT_DIR))

    if args.upload:
        up = ["upload", "github", "--repoUrl", REPO_URL, "--token", token,
              "--channel", CHANNEL, "--outputDir", str(OUT_DIR),
              "--tag", f"v{version}", "--releaseName", f"{PACK_TITLE} {version}",
              "--merge"]
        if "-" in version:
            up.append("--pre")
        if args.publish:
            up.append("--publish")
        vpk(*up)

    print(f"\nDone. Installer: {OUT_DIR / (PACK_ID + '-' + CHANNEL + '-Setup.exe')}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
