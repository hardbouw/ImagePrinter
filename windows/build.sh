#!/bin/bash
# Builds and tests the Windows app on a Mac or Linux PC, in Microsoft's .NET SDK container (needs Docker).
#   windows/build.sh          tests, then releases/windows/ImagePrinter-<version>-windows-x64.exe
#   windows/build.sh --test   tests only
set -euo pipefail
cd "$(dirname "$0")/.."
windows/fetch-pdfium.sh
mkdir -p build/windows
PUBLISH='dotnet publish App -c Release -nologo -v q -o /tmp/pub && cp /tmp/pub/ImagePrinter.exe /out/'
if [ "${1:-}" = --test ]; then PUBLISH=true; fi
# Source is copied inside the container, so no bin/obj folders land in the project.
docker run --rm --memory 3g -v "$PWD/windows:/src:ro" -v "$PWD/build/windows:/out" -v imageprinter-nuget:/root/.nuget \
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 mcr.microsoft.com/dotnet/sdk:10.0 bash -euc "
    cp -r /src /build && cd /build
    dotnet test Tests -c Release -nologo -v q
    $PUBLISH"
if [ "${1:-}" != --test ]; then
  VERSION="$(sed -n 's:.*<Version>\([0-9]*\.[0-9]*\).*:\1:p' windows/Directory.Build.props)"
  mkdir -p releases/windows; rm -f releases/windows/ImagePrinter-*.exe
  cp build/windows/ImagePrinter.exe "releases/windows/ImagePrinter-$VERSION-windows-x64.exe"
  ls -l releases/windows
fi
