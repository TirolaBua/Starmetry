#!/usr/bin/env bash
# Builds the program files for the setup and signs the release. Linux, dotnet 10 on the PATH.
# The setup exe itself is built on Windows with Inno Setup: installer\build-setup.bat (ISCC.exe).
#
#   scripts/build.sh publish [output folder]
#     → publish\win-x64\ (default): self-contained folder (no single file), input for installer\Starmetry.iss
#
#   scripts/build.sh release <release-key.pem> [setup folder] [output folder]
#     → publish\release\<v>\ (default):
#       Starmetry-Setup-<v>.exe (+ .sig)  setup for download and for the auto-update, signed ECDSA P-256
#       SHA256SUMS.txt, THIRD-PARTY-NOTICES.txt
#     The setup is taken from publish\setup\ (default), built before with installer\build-setup.bat.
#     notes.md ("What's new") is written separately; it becomes the text of the release.
set -euo pipefail
cd "$(dirname "$0")/.."
V=$(grep -o "<Version>[^<]*" Directory.Build.props | cut -d'>' -f2)

build_publish() { # build_publish <output folder>
    local out=$1
    rm -rf "$out"; mkdir -p "$out"
    dotnet publish src/ScTelemetrie.Web -c Release -r win-x64 --self-contained -o "$out" >/dev/null
    rm -f "$out"/*.pdb
    # without blazor.web.js the UI does not work (it was missing e.g. with OutputType WinExe)
    test -f "$out/wwwroot/_framework/blazor.web.js" || { echo "ERROR: wwwroot/_framework/blazor.web.js is missing from the publish output" >&2; exit 1; }
    test -f "$out/Starmetry.exe" || { echo "ERROR: Starmetry.exe is missing" >&2; exit 1; }
    echo "Starmetry $V: $(find "$out" -type f | wc -l) files in $out"
}

build_release() { # build_release <release-key.pem> <setup folder> <output folder>
    local key=$1 setup=$2/Starmetry-Setup-$V.exe out=$3/$V pub
    test -f "$setup" || { echo "ERROR: $setup is missing – build it first with installer\\build-setup.bat" >&2; exit 1; }
    mkdir -p "$out"
    cp "$setup" "$out/"
    dotnet run --project tools/ScTelemetrie.Tool -c Release -- sign "$out/Starmetry-Setup-$V.exe" "$key" >/dev/null
    # verify against the public key built into the exe
    pub=$(mktemp)
    python3 - src/ScTelemetrie.Core/Update/Update.cs "$pub" <<'PY'
import re, sys
s = open(sys.argv[1], encoding="utf-8").read()
open(sys.argv[2], "w").write(re.search(r"-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----", s, re.S).group(0) + "\n")
PY
    dotnet run --project tools/ScTelemetrie.Tool -c Release -- verify "$out/Starmetry-Setup-$V.exe" "$pub"
    cp THIRD-PARTY-NOTICES.txt "$out/"
    (cd "$out" && sha256sum "Starmetry-Setup-$V.exe" > SHA256SUMS.txt && cat SHA256SUMS.txt)
    rm -f "$pub"
}

case "${1:-}" in
    publish) build_publish "${2:-publish/win-x64}" ;;
    release) build_release "${2:?path to release-key.pem}" "${3:-publish/setup}" "${4:-publish/release}" ;;
    *)       echo "usage: scripts/build.sh publish [output folder] | release <release-key.pem> [setup folder] [output folder]" >&2; exit 2 ;;
esac
