// Records what the web version really does (in Chrome), for the Windows tests to compare with.
//   npm install playwright   (anywhere; run this with NODE_PATH or from that folder)
//   node windows/tools/make-golden.mjs <folder with node_modules>
// All pictures are made up here. Writes windows/Tests/golden/.
import { createRequire } from 'node:module';
import { createServer } from 'node:http';
import { readFileSync, writeFileSync, mkdirSync } from 'node:fs';
import { gzipSync } from 'node:zlib';
import { dirname, join, resolve } from 'node:path';
import { fileURLToPath } from 'node:url';

const { chromium } = createRequire(resolve(process.argv[2] || '.', 'x.js'))('playwright');
const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const out = join(root, 'windows/Tests/golden');
mkdirSync(out, { recursive: true });

const types = { html: 'text/html', js: 'text/javascript', css: 'text/css' };
const server = createServer((req, res) => {
  const name = req.url === '/' ? 'index.html' : req.url.slice(1);
  if (!/^[\w.-]+$/.test(name)) { res.writeHead(404); res.end(); return; }
  let body;
  try { body = readFileSync(join(root, name)); } catch { res.writeHead(404); res.end(); return; }
  if (name === 'app.js') { // let the test reach the functions inside
    body = String(body).replace('window.ImagePrinter = {', 'window.ImagePrinter = { cellsMm, imageArea, effectiveRot, applyAutoGrid, dims, collator, ');
  }
  res.writeHead(200, { 'content-type': types[name.split('.').pop()] || 'application/octet-stream' });
  res.end(body);
}).listen(0, '127.0.0.1');
await new Promise((r) => server.once('listening', r));

const browser = await chromium.launch({ channel: process.env.CHANNEL || undefined });
const page = await browser.newPage();
await page.goto(`http://127.0.0.1:${server.address().port}/`);

const data = await page.evaluate(async () => {
  const b64 = (u8) => { let s = ''; for (let i = 0; i < u8.length; i += 32768) s += String.fromCharCode(...u8.subarray(i, i + 32768)); return btoa(s); };
  const pixels = (c) => ({ w: c.width, h: c.height, rgba: b64(c.getContext('2d').getImageData(0, 0, c.width, c.height).data) });
  const make = (w, h, f) => {
    const c = document.createElement('canvas'); c.width = w; c.height = h;
    const ctx = c.getContext('2d'), img = ctx.createImageData(w, h);
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) img.data.set(f(x, y), (y * w + x) * 4);
    ctx.putImageData(img, 0, 0);
    return c;
  };
  // "Text": short dark bars in lines.
  const text = (x, y, x0, y0, x1, y1) => x > x0 && x < x1 && y > y0 && y < y1 && y % 14 < 6 && (x * 7 + Math.floor(y / 14) * 31) % 23 > 6;
  const pics = {
    // a photographed page: warm light, a shadow to one side
    document: make(300, 420, (x, y) => {
      const light = 0.55 + 0.4 * (x / 300) - 0.12 * (y / 420), ink = text(x, y, 30, 40, 270, 380) ? 0.25 : 1;
      return [245 * light * ink, 232 * light * ink, 205 * light * ink, 255];
    }),
    // a dull photo with a lot of texture, like leaves
    photo: make(360, 240, (x, y) => { const t = ((x >> 2) * 37 + (y >> 2) * 91) % 97; return [50 + t + 30 * x / 360, 60 + t + 20 * y / 240, 40 + t * 0.7 + 20 * Math.sin(x / 25), 255]; }),
    // a scan with wide white borders and some dust
    scan: make(320, 440, (x, y) => (x > 90 && x < 230 && y > 110 && y < 300 ? [40 + (x % 50), 90, 160 - (y % 60), 255] : (x === 12 && y === 20 ? [0, 0, 0, 255] : [252, 252, 250, 255]))),
    // a logo with a see-through background
    logo: make(200, 200, (x, y) => { const r = Math.hypot(x - 100, y - 100); return r < 60 ? [220, 40, 60, 255] : r < 80 ? [30, 60, 200, 128] : [0, 0, 0, 0]; }),
  };
  const res = { pics: {}, analyze: {}, auto: {}, process: [], layout: [], autoGrid: [], pages: [] };
  const adjs = [
    { brightness: 20, contrast: 30, saturation: 0, sharpness: 0, colorFix: false },
    { brightness: -15, contrast: -40, saturation: 60, sharpness: 0, colorFix: false },
    { brightness: 0, contrast: 0, saturation: -100, sharpness: 80, colorFix: false },
    { brightness: 0, contrast: 0, saturation: 0, sharpness: 0, colorFix: true },
  ];
  for (const [name, c] of Object.entries(pics)) {
    res.pics[name] = pixels(c);
    res.analyze[name] = Adjust.analyze(c);
    res.auto[name] = Adjust.autoValues(res.analyze[name]);
    for (const [i, a] of [...adjs, res.auto[name]].entries()) {
      const scale = i === 2 ? 3 : 1;
      res.process.push({ pic: name, adj: a, scale, ...pixels(Adjust.process(c, a, res.analyze[name], scale)) });
    }
  }

  const IP = window.ImagePrinter, S = IP.state;
  const base = { ...S.s, autoGrid: false };
  const fake = (w, h, extra) => ({ w, h, adj: { trim: false }, crop: null, manualRot: false, rot: 0, copies: 1, ...extra });
  const shapes = [fake(4000, 3000), fake(3000, 4000), fake(1000, 1010), fake(5000, 800), fake(1000, 1500, { adj: { trim: true }, crop: { x: 0.1, y: 0.4, w: 0.8, h: 0.2 } }), fake(800, 600, { manualRot: true, rot: 180 })];
  for (const paper of ['A4', 'A3', 'A5', 'Letter', 'Legal']) for (const orient of ['portrait', 'landscape'])
    for (const [cols, rows, margin, gap] of [[1, 1, 0, 0], [2, 2, 10, 5], [3, 4, 7, 2], [10, 12, 30, 20]])
      for (const extra of [{}, { captions: true, pageNumbers: true }, { autoRotate: false }]) {
        const s = { ...base, paper, orient, cols, rows, margin, gap, ...extra };
        const cells = IP.cellsMm(s), area = IP.imageArea(cells[0], s);
        res.layout.push({ s, first: cells[0], last: cells[cells.length - 1], area, rots: shapes.map((i) => IP.effectiveRot(i, area, s)) });
      }
  res.shapes = shapes;
  for (const mix of [[0], [1, 1], [0, 0, 1], [3, 3, 3, 3], [0, 1, 2, 3, 4, 5], Array.from({ length: 23 }, (_, i) => i % 6), Array.from({ length: 150 }, () => 1)])
    for (const extra of [{}, { captions: true, pageNumbers: true, margin: 5 }]) {
      Object.assign(S.s, base, extra);
      S.items = mix.map((i) => shapes[i]);
      IP.applyAutoGrid();
      res.autoGrid.push({ mix, s: { ...base, ...extra }, orient: S.s.orient, cols: S.s.cols, rows: S.s.rows });
    }
  S.items = [];

  // Whole pages, drawn by the app itself.
  Object.assign(S.s, base);
  const files = await Promise.all(Object.entries(pics).map(async ([n, c]) => new File([await new Promise((r) => c.toBlob(r, 'image/png'))], n + '.png', { type: 'image/png' })));
  await IP.addFiles(files);
  res.order = S.items.map((i) => i.name);
  const off = { brightness: 0, contrast: 0, saturation: 0, sharpness: 0, colorFix: false, trim: false };
  const pageOf = (label, s, tweak) => {
    Object.assign(S.s, base, s);
    S.items.forEach((i) => Object.assign(i, { adj: { ...off }, rot: 0, manualRot: false, zoom: 1, panX: 0, panY: 0, copies: 1 }));
    const items = Object.fromEntries(S.items.map((i) => [i.name.replace('.png', ''), i]));
    if (tweak) tweak(items);
    const saved = S.items.map((i) => ({ name: i.name.replace('.png', ''), adj: i.adj, rot: i.rot, manualRot: i.manualRot, zoom: i.zoom, panX: i.panX, panY: i.panY, copies: i.copies }));
    res.pages.push({ label, s: { ...S.s }, items: saved, dpi: 75, ...pixels(IP.renderPageCanvas(0, 75)) });
  };
  pageOf('plain', {});
  pageOf('landscape-fill', { orient: 'landscape', fit: 'cover', gap: 0, margin: 0 });
  pageOf('turned-moved', {}, (i) => { Object.assign(i.document, { manualRot: true, rot: 90, zoom: 1.7, panX: 0.2, panY: -0.1 }); Object.assign(i.photo, { manualRot: true, rot: 180 }); Object.assign(i.scan, { manualRot: true, rot: 270, zoom: 0.6 }); });
  pageOf('adjusted-trimmed', { cols: 3, rows: 2 }, (i) => { i.document.adj = { ...off, ...res.auto.document }; i.scan.adj = { ...off, trim: true }; i.photo.adj = { ...off, ...res.auto.photo }; i.logo.copies = 3; });
  pageOf('enhance-cutlines', { enhance: true, cutLines: true });
  pageOf('grey', { grayscale: true, zoom: 125 });

  // The PDF writer.
  const jpegs = [new Uint8Array([255, 216, 1, 2, 3, 255, 217]), new Uint8Array(Array.from({ length: 1000 }, (_, i) => i % 256))];
  const pt = (mm) => (mm * 72) / 25.4;
  const blob = PdfWriter.build(jpegs.map((jpeg, i) => ({ wPt: pt([210, 355.6][i]), hPt: pt([297, 215.9][i]), pxW: 100 + i, pxH: 200 + i, jpeg })), { title: 'prints (1) \\ é' });
  res.pdf = b64(new Uint8Array(await blob.arrayBuffer()));
  const names = ['page10.jpg', 'Page2.jpg', 'page1.jpg', 'scan 3 - page 07', 'scan 3 - page 11', 'scan 12 - page 01', 'Éclair.png', 'eclair 2.png', 'zebra.png', 'IMG_0009.JPG', 'img_0010.jpg', 'a-1.png', 'a.png', 'a 1.png', '2.png', '10.png', '1.png', '(1).png', '_x.png'];
  res.names = { given: names, sorted: [...names].sort((a, b) => IP.collator.compare(a, b)) };
  return res;
});

writeFileSync(join(out, 'web.json.gz'), gzipSync(JSON.stringify(data), { level: 9 }));
console.log('order of the items:', data.order.join(', '));
console.log(data.auto, data.names.sorted);
await browser.close();
server.close();
