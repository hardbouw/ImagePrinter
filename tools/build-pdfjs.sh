#!/usr/bin/env bash
# Rebuilds lib/pdf.min.js and lib/pdf.worker.min.js from pdfjs-dist as classic scripts,
# so PDF input also works when index.html is opened directly (file://).
# Usage: tools/build-pdfjs.sh [pdfjs-dist version]
set -euo pipefail
VER="${1:-6.5.438}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"
npm init -y >/dev/null
npm install --ignore-scripts --no-audit --no-fund "pdfjs-dist@$VER" esbuild >/dev/null
P=node_modules/pdfjs-dist
cp "$P/build/pdf.worker.mjs" worker.mjs
cp "$P/wasm/jbig2_nowasm_fallback.js" jbig2.mjs
cp "$P/wasm/openjpeg_nowasm_fallback.js" openjpeg.mjs
# Replace the decoder's dynamic import (blocked on file://) with the bundled JS decoders.
python3 - <<'PY'
s = open('worker.mjs').read()
pat = 'await import(\n    /*webpackIgnore: true*/\n    /*@vite-ignore*/\n    `${WasmImage.#wasmUrl}${this._noWasmFilename}`)'
assert s.count(pat) == 1, 'pdf.js worker changed; update the patch in tools/build-pdfjs.sh'
open('worker.mjs', 'w').write(s.replace(pat, 'await globalThis.__pdfjsNoWasm(this._noWasmFilename)'))
PY
cat > worker-entry.mjs <<'JS'
import jbig2 from './jbig2.mjs';
import openjpeg from './openjpeg.mjs';
import { WorkerMessageHandler } from './worker.mjs';
globalThis.__pdfjsNoWasm = async (name) => ({ default: name.startsWith('jbig2') ? jbig2 : openjpeg });
globalThis.pdfjsWorker = { WorkerMessageHandler };
JS
ES=node_modules/.bin/esbuild
mkdir -p "$ROOT/lib"
$ES "$P/build/pdf.mjs" --bundle --minify --format=iife --global-name=pdfjsLib --log-level=error --outfile="$ROOT/lib/pdf.min.js"
$ES worker-entry.mjs --bundle --minify --format=iife --log-level=error --outfile="$ROOT/lib/pdf.worker.min.js"
cp "$P/LICENSE" "$ROOT/lib/LICENSE-pdfjs.txt"
cp "$P/wasm/LICENSE_JBIG2" "$ROOT/lib/LICENSE-jbig2.txt"
cp "$P/wasm/LICENSE_OPENJPEG" "$ROOT/lib/LICENSE-openjpeg.txt"
echo "Built pdf.js $VER into $ROOT/lib"
