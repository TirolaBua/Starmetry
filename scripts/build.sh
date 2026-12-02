#!/usr/bin/env bash
# Builds the setup exe or the files for a GitHub release. Linux, dotnet 10 on the PATH.
#
#   scripts/build.sh setup [output folder]
#     → <output folder>/Starmetry-Setup-<v>.exe and <output folder>/pub (normal publish folder, used for update\)
#     The single-file exe contains the program files (wwwroot, appsettings.json …) as the embedded
#     Starmetry.Payload.zip; the setup unpacks them to %LOCALAPPDATA%\Programs\Starmetry.
#     1. publish normally  2. everything except the exe as a ZIP  3. publish again, with the ZIP
#
#   scripts/build.sh release <release-key.pem> [output folder]
#     → <output folder>/<v>/:
#       Starmetry-Setup-<v>.exe           setup for download
#       Starmetry-<v>-win-x64.zip (+.sig) package for the auto-update (content = publish folder), signed ECDSA P-256
#       SHA256SUMS.txt, THIRD-PARTY-NOTICES.txt
#     notes.md ("What's new") is written separately; it becomes the text of the release.
set -euo pipefail
cd "$(dirname "$0")/.."
V=$(grep -o "<Version>[^<]*" Directory.Build.props | cut -d'>' -f2)

zip_dir() { # zip_dir <folder> <zip> [file to leave out]
    python3 - "$@" <<'PY'
import os, sys, zipfile
src, dst = sys.argv[1], sys.argv[2]
skip = sys.argv[3] if len(sys.argv) > 3 else None
with zipfile.ZipFile(dst, "w", zipfile.ZIP_DEFLATED) as z:
    for root, _, files in os.walk(src):
        for f in sorted(files):
            full = os.path.join(root, f)
            rel = os.path.relpath(full, src).replace(os.sep, "/")
            if rel != skip:
                z.write(full, rel)
print(f"{os.path.basename(dst)}: {len(zipfile.ZipFile(dst).namelist())} files")
PY
}

build_setup() { # build_setup <output folder>
    local out=$1 pub1 payload
    pub1=$(mktemp -d)
    payload=$(mktemp -d)/payload.zip
    local args=(-c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true)

    dotnet publish src/ScTelemetrie.Web "${args[@]}" -o "$pub1" >/dev/null
    rm -f "$pub1"/*.pdb
    # without blazor.web.js the UI does not work (it was missing e.g. with OutputType WinExe)
    test -f "$pub1/wwwroot/_framework/blazor.web.js" || { echo "ERROR: wwwroot/_framework/blazor.web.js is missing from the publish output" >&2; exit 1; }
    zip_dir "$pub1" "$payload" Starmetry.exe

    rm -rf "$out/pub"; mkdir -p "$out"
    dotnet publish src/ScTelemetrie.Web "${args[@]}" -p:SetupPayload="$payload" -o "$out/pub" >/dev/null
    rm -f "$out/pub"/*.pdb
    # the program files must be identical in both passes
    diff -rq -x Starmetry.exe "$pub1" "$out/pub"
    cp "$out/pub/Starmetry.exe" "$out/Starmetry-Setup-$V.exe"
    rm -rf "$pub1" "$(dirname "$payload")"
    ls -la "$out/Starmetry-Setup-$V.exe"
}

build_release() { # build_release <release-key.pem> <output folder>
    local key=$1 out=$2/$V build zip pub
    build=$(mktemp -d)
    build_setup "$build"
    mkdir -p "$out"
    cp "$build/Starmetry-Setup-$V.exe" "$out/"
    zip="$out/Starmetry-$V-win-x64.zip"
    rm -f "$zip"
    zip_dir "$build/pub" "$zip"
    dotnet run --project tools/ScTelemetrie.Tool -c Release -- sign "$zip" "$key" >/dev/null
    # verify against the public key built into the exe
    pub=$(mktemp)
    python3 - src/ScTelemetrie.Core/Update/Update.cs "$pub" <<'PY'
import re, sys
s = open(sys.argv[1], encoding="utf-8").read()
open(sys.argv[2], "w").write(re.search(r"-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----", s, re.S).group(0) + "\n")
PY
    dotnet run --project tools/ScTelemetrie.Tool -c Release -- verify "$zip" "$pub"
    cp THIRD-PARTY-NOTICES.txt "$out/"
    (cd "$out" && sha256sum "Starmetry-Setup-$V.exe" "Starmetry-$V-win-x64.zip" > SHA256SUMS.txt && cat SHA256SUMS.txt)
    rm -rf "$build" "$pub"
}

case "${1:-}" in
    setup)   build_setup "${2:-$HOME/setup-out}" ;;
    release) build_release "${2:?path to release-key.pem}" "${3:-$HOME/release-out}" ;;
    *)       echo "usage: scripts/build.sh setup [output folder] | release <release-key.pem> [output folder]" >&2; exit 2 ;;
esac
