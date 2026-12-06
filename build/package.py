# vMac-M by SvenGDK
# Copyright (C) 2026 SvenGDK
# SPDX-License-Identifier: GPL-2.0-or-later

"""Packs the programs into dist/programs.zip, with the licenses of all software in them. build.sh runs this.
Usage: package.py BUILD_FOLDER REPOSITORY_FOLDER"""
import hashlib
import html
import json
import re
import subprocess
import sys
import zipfile
from pathlib import Path

WORK, HERE = Path(sys.argv[1]), Path(sys.argv[2])
PACKAGE = WORK / "package"
LICENSE_FILE = re.compile(r"(un)?licen[cs]e|copying|copyright|notice", re.I)

names = {}  # for each license text, the software it belongs to


def run(*command):
    return subprocess.run(command, check=True, stdout=subprocess.PIPE, text=True, encoding="utf-8").stdout


def add(software, files):
    """Adds the texts of these files. Returns whether there was one."""
    texts = {f.read_text(encoding="utf-8", errors="replace").replace("\r\n", "\n").strip("\n") for f in files}
    for text in sorted(texts - {""}):
        names.setdefault(text, []).append(software)
    return bool(texts - {""})


def license_files(folder):
    return [f for f in sorted(folder.iterdir()) if LICENSE_FILE.search(f.name) and f.is_file()]


def crates(project, platform="x86_64-pc-windows-gnullvm", roots=None):
    """The Rust libraries that end up in the programs of this project, or of the members named in roots."""
    data = json.loads(run("cargo", "metadata", "--format-version", "1", "--locked", "--filter-platform",
                          platform, "--manifest-path", str(project / "Cargo.toml")))
    package = {p["id"]: p for p in data["packages"]}
    node = {n["id"]: n for n in data["resolve"]["nodes"]}
    todo = [m for m in data["workspace_members"] if roots is None or package[m]["name"] in roots]
    found = set()
    while todo:
        crate = todo.pop()
        if crate in found or package[crate]["name"] == "xtask":
            continue
        found.add(crate)
        # A *-src library holds C code, which a build script adds to the program.
        todo += [d["pkg"] for d in node[crate]["deps"]
                 if package[d["pkg"]]["name"].endswith("-src") or any(k["kind"] is None for k in d["dep_kinds"])]
    return [package[c] for c in found if package[c]["source"]]


add("QEMU", [WORK / "qemu" / f for f in ("LICENSE", "COPYING", "COPYING.LIB")])
add("Reims", [WORK / "reims/LICENSE", *(WORK / "reims/LICENSES").iterdir()])
# The firmware that starts macOS, which build.sh builds from its source code with vMac-M's changes.
add("Ambrosia", [WORK / "ambrosia/LICENSE", *sorted((WORK / "ambrosia/LICENSES").iterdir())])

without = []
used = [c for p in ("", "crates/reims-ctl", "crates/reims-restore") for c in crates(WORK / "reims" / p)]
used += crates(WORK / "ambrosia", "aarch64-unknown-none", {"ambrosia-firmware"})
for crate in sorted({(c["name"], c["version"]): c for c in used}.items()):
    (name, version), data = crate
    folder = Path(data["manifest_path"]).parent
    files = license_files(folder) + [f for f in folder.glob("*/LICENSE*") if f.is_file()]
    while not files and "checkouts" in folder.parts[:-2]:  # a library in a folder of a repository with others
        folder = folder.parent
        files = license_files(folder)
    if not add(f"{name} {version}", files):
        without.append(f"{name} {version}: {data['license']}, {data['repository']}")
rust = Path(run("rustc", "--print", "sysroot").strip()) / "share/doc/rust"
add("Rust's standard library", [rust / "licenses" / f for f in ("MIT.txt", "Apache-2.0.txt", "Unicode-3.0.txt")])
for text in re.findall("<pre>(.*?)</pre>", (rust / "COPYRIGHT-library.html").read_text(encoding="utf-8"), re.S):
    names.setdefault(html.unescape(text).strip("\n"), []).append("Rust's standard library")

root = run("cygpath", "-m", "/").strip().rstrip("/")
libraries = (WORK / "libraries").read_text().split()
packages = sorted(set(run("pacman", "-Qqo", *libraries).split()) |
                  {f"mingw-w64-clang-x86_64-{p}" for p in ("crt", "compiler-rt", "winpthreads")})
versions = dict(line.split() for line in run("pacman", "-Q", *packages).splitlines())
for package in packages:
    files = [Path(root + line.split(" ", 1)[1]) for line in run("pacman", "-Ql", package).splitlines()
             if "/share/licenses/" in line and not line.endswith("/")]
    name = f"{package.removeprefix('mingw-w64-clang-x86_64-')} {versions[package]}"
    if not add(name, files):
        license = re.search(r"^Licenses +: (.*)", run("pacman", "-Qi", package), re.M)[1].replace("spdx:", "")
        without.append(f"{name}: {license}, https://packages.msys2.org/packages/{package}")

line = "=" * 100
parts = ["The programs of vMac-M consist of the software below. Each license comes after the names of what it applies to."]
if without:
    parts.append("These come without a license text of their own:\n" + "\n".join(without))
parts += [", ".join(dict.fromkeys(software)) + "\n\n" + text for text, software in names.items()]
(PACKAGE / "licenses.txt").write_text(f"\n\n{line}\n".join(parts) + "\n", encoding="utf-8", newline="\n")

out = HERE / "dist"
out.mkdir(exist_ok=True)
with zipfile.ZipFile(out / "programs.zip", "w", zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for file in sorted(PACKAGE.iterdir()):
        entry = zipfile.ZipInfo(file.name)  # always the same date, so that the same programs make the same file
        entry.compress_type = zipfile.ZIP_DEFLATED
        entry.external_attr = 0o644 << 16
        z.writestr(entry, file.read_bytes())
data = (out / "programs.zip").read_bytes()
(out / "programs.zip.sha256").write_text(f"{hashlib.sha256(data).hexdigest()} *programs.zip\n", newline="\n")
print(f"dist/programs.zip: {len(data) / 1e6:.0f} MB, {len(list(PACKAGE.iterdir()))} files")
