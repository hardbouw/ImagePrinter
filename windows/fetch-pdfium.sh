#!/bin/bash
# Downloads PDFium (reads the PDF pages) for Windows x64 into windows/vendor/pdfium, checked against PDFIUM_SHA256.
# Ready-built by https://github.com/bblanchon/pdfium-binaries, version in PDFIUM_VERSION.
set -euo pipefail
cd "$(dirname "$0")"
TAG="$(cat PDFIUM_VERSION)"
[ -f vendor/pdfium/bin/pdfium.dll ] && [ "$(cat vendor/pdfium/TAG 2>/dev/null)" = "$TAG" ] && exit 0
rm -rf vendor/pdfium; mkdir -p vendor/pdfium
curl -fsSL -o vendor/pdfium-win-x64.tgz "https://github.com/bblanchon/pdfium-binaries/releases/download/$TAG/pdfium-win-x64.tgz"
(cd vendor && shasum -a 256 -c ../PDFIUM_SHA256)
tar xzf vendor/pdfium-win-x64.tgz -C vendor/pdfium
rm vendor/pdfium-win-x64.tgz
echo "$TAG" > vendor/pdfium/TAG
