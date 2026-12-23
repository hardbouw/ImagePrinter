// Draws windows/App/ImagePrinter.ico (needs playwright, see make-golden.mjs): the app's printer on its blue.
import { createRequire } from 'node:module';
import { writeFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
const { chromium } = createRequire(resolve(process.argv[2] || '.', 'x.js'))('playwright');
const svg = (n) => `<svg width="${n}" height="${n}" viewBox="0 0 48 48" xmlns="http://www.w3.org/2000/svg"><defs><linearGradient id="g" x2="0" y2="1"><stop stop-color="#3b82f6"/><stop offset="1" stop-color="#1d4ed8"/></linearGradient></defs>
<rect x="1" y="1" width="46" height="46" rx="10" fill="url(#g)"/><path d="M14 20V9h20v11" fill="#dbe7ff"/><rect x="8" y="18" width="32" height="16" rx="3.5" fill="#fff"/><circle cx="35" cy="23" r="1.6" fill="#2563eb"/>
<rect x="13" y="27" width="22" height="13" rx="1" fill="#fff" stroke="#1d4ed8" stroke-width="1.6"/><g fill="#7ba5f7"><rect x="15.6" y="29.6" width="7.4" height="3.4"/><rect x="25" y="29.6" width="7.4" height="3.4"/><rect x="15.6" y="34.6" width="7.4" height="3.4"/><rect x="25" y="34.6" width="7.4" height="3.4"/></g></svg>`;
const b = await chromium.launch({ channel: process.env.CHANNEL || undefined });
const page = await b.newPage();
const sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256], pngs = [];
for (const n of sizes) {
  await page.setViewportSize({ width: n, height: n });
  await page.setContent(`<style>body{margin:0}svg{display:block}</style>${svg(n)}`);
  pngs.push(await page.screenshot({ omitBackground: true }));
}
await b.close();
const head = Buffer.alloc(6 + 16 * sizes.length);
head.writeUInt16LE(1, 2); head.writeUInt16LE(sizes.length, 4);
let at = head.length;
pngs.forEach((p, i) => { const o = 6 + 16 * i; head[o] = head[o + 1] = sizes[i] % 256; head.writeUInt16LE(1, o + 4); head.writeUInt16LE(32, o + 6); head.writeUInt32LE(p.length, o + 8); head.writeUInt32LE(at, o + 12); at += p.length; });
const out = join(dirname(fileURLToPath(import.meta.url)), '../App/ImagePrinter.ico');
writeFileSync(out, Buffer.concat([head, ...pngs]));
if (process.argv[3]) writeFileSync(process.argv[3], pngs.at(-1));
