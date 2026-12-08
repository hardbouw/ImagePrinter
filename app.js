(() => {
  'use strict';

  // ---------- Helpers ----------
  const $ = (sel, root = document) => root.querySelector(sel);
  const $$ = (sel, root = document) => Array.from(root.querySelectorAll(sel));
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));
  const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });
  const toBlob = (canvas, type, quality) => new Promise((resolve, reject) =>
    canvas.toBlob((b) => (b ? resolve(b) : reject(new Error('Could not encode image'))), type, quality));

  // ---------- Constants ----------
  const PAPERS = {
    A4: { label: 'A4 (210 × 297 mm)', w: 210, h: 297 },
    A3: { label: 'A3 (297 × 420 mm)', w: 297, h: 420 },
    A5: { label: 'A5 (148 × 210 mm)', w: 148, h: 210 },
    Letter: { label: 'US Letter (8.5 × 11 in)', w: 215.9, h: 279.4 },
    Legal: { label: 'US Legal (8.5 × 14 in)', w: 215.9, h: 355.6 },
  };

  const PRESETS = [
    { id: '1', label: '1 per page', cols: 1, rows: 1, orient: 'portrait' },
    { id: '1L', label: '1 landscape', cols: 1, rows: 1, orient: 'landscape' },
    { id: '2v', label: '2 stacked', cols: 1, rows: 2, orient: 'portrait' },
    { id: '2h', label: '2 side by side', cols: 2, rows: 1, orient: 'landscape' },
    { id: '4', label: '4 per page', cols: 2, rows: 2, orient: 'portrait' },
    { id: '4L', label: '4 landscape', cols: 2, rows: 2, orient: 'landscape' },
    { id: '6', label: '6 per page', cols: 2, rows: 3, orient: 'portrait' },
    { id: '8', label: '8 per page', cols: 2, rows: 4, orient: 'portrait' },
    { id: '9', label: '9 per page', cols: 3, rows: 3, orient: 'portrait' },
    { id: '12', label: '12 per page', cols: 3, rows: 4, orient: 'portrait' },
    { id: '16', label: '16 per page', cols: 4, rows: 4, orient: 'portrait' },
    { id: 'auto', label: 'All on 1 page', auto: true },
  ];

  const ZOOMS = [50, 75, 90, 100, 110, 125, 150];
  const FOOTER_MM = 7;     // space reserved for page numbers
  const CAPTION_MM = 5;    // space reserved for file names
  const PREVIEW_PX_PER_MM = 2.4;
  const PREVIEW_MAX_SIDE = 1200; // preview copy of each image (full image is kept for printing)
  const IMG_EXT = /\.(jpe?g|jfif|png|gif|webp|bmp|avif|svg|ico|tiff?)$/i;
  const STORAGE_KEY = 'imageprinter.settings.v1';
  const ADJ_STORAGE_KEY = 'imageprinter.adjustments.v1';
  const ADJ_STORE_MAX = 1000;
  const GROUP_COLORS = ['#2563eb', '#db2777', '#16a34a', '#ea580c', '#7c3aed', '#0891b2', '#ca8a04', '#dc2626'];

  const DEFAULTS = {
    paper: 'A4', orient: 'portrait', cols: 2, rows: 2, autoGrid: false,
    margin: 10, gap: 5, fit: 'contain', autoRotate: true, zoom: 100,
    grayscale: false, enhance: false, cutLines: false, captions: false, pageNumbers: false,
    dpi: 300,
  };

  // ---------- State ----------
  const state = {
    // item: { id, name, url, img, preview, thumb, w, h, stats, crop, adj, proc, groupId,
    //         rot, manualRot, zoom, panX, panY, copies }
    items: [],
    groups: [],          // { id, name, color }
    s: loadSettings(),
    sel: new Set(),      // selected item ids
    primary: null,       // the item shown in the "Selected" panel / anchor for Shift-click
    previewScale: 1,
    autoFit: true,       // re-fit the preview when the page shape changes, until the user zooms it manually
    fitKey: '',
  };
  let nextId = 1;
  let nextGroupId = 1;

  function loadSettings() {
    try {
      const saved = JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}');
      const s = { ...DEFAULTS, ...saved };
      if (!PAPERS[s.paper]) s.paper = DEFAULTS.paper;
      return s;
    } catch {
      return { ...DEFAULTS };
    }
  }
  function saveSettings() {
    try { localStorage.setItem(STORAGE_KEY, JSON.stringify(state.s)); } catch { /* private mode */ }
  }

  // Per-image adjustments are remembered by file name + pixel size, so re-adding a file restores them.
  const adjStore = (() => {
    try { return JSON.parse(localStorage.getItem(ADJ_STORAGE_KEY) || '{}'); } catch { return {}; }
  })();
  const itemKey = (it) => `${it.name}|${it.w}x${it.h}`;
  let adjSaveTimer;
  function rememberAdj(items) {
    for (const it of items) {
      const k = itemKey(it);
      if (Adjust.isDefault(it.adj)) delete adjStore[k];
      else adjStore[k] = { ...it.adj, t: Date.now() };
    }
    clearTimeout(adjSaveTimer);
    adjSaveTimer = setTimeout(() => {
      const keys = Object.keys(adjStore);
      if (keys.length > ADJ_STORE_MAX) {
        keys.sort((a, b) => (adjStore[a].t || 0) - (adjStore[b].t || 0))
          .slice(0, keys.length - ADJ_STORE_MAX).forEach((k) => delete adjStore[k]);
      }
      try { localStorage.setItem(ADJ_STORAGE_KEY, JSON.stringify(adjStore)); } catch { /* quota */ }
    }, 400);
  }
  function recallAdj(it) {
    const saved = adjStore[itemKey(it)];
    if (!saved) return { ...Adjust.DEFAULT_ADJ };
    const { t, ...adj } = saved;
    return { ...Adjust.DEFAULT_ADJ, ...adj };
  }

  // ---------- Geometry (all in mm) ----------
  function pageSizeMm(s = state.s) {
    const p = PAPERS[s.paper] || PAPERS.A4;
    return s.orient === 'landscape' ? { w: p.h, h: p.w } : { w: p.w, h: p.h };
  }

  function cellsMm(s = state.s) {
    const { w, h } = pageSizeMm(s);
    const cols = Math.max(1, s.cols), rows = Math.max(1, s.rows);
    const m = s.margin, g = s.gap;
    const bottom = m + (s.pageNumbers ? FOOTER_MM : 0);
    const cw = Math.max(1, (w - 2 * m - (cols - 1) * g) / cols);
    const ch = Math.max(1, (h - m - bottom - (rows - 1) * g) / rows);
    const cells = [];
    for (let r = 0; r < rows; r++) {
      for (let c = 0; c < cols; c++) cells.push({ x: m + c * (cw + g), y: m + r * (ch + g), w: cw, h: ch });
    }
    return cells;
  }

  function imageArea(cell, s = state.s) {
    return s.captions ? { x: cell.x, y: cell.y, w: cell.w, h: Math.max(1, cell.h - CAPTION_MM) } : cell;
  }

  /** Visible part of an image (after optional border trim), in source pixels and fractions. */
  function dims(it) {
    const c = it.adj.trim && it.crop ? it.crop : null;
    return c
      ? { w: it.w * c.w, h: it.h * c.h, fx: c.x, fy: c.y, fw: c.w, fh: c.h }
      : { w: it.w, h: it.h, fx: 0, fy: 0, fw: 1, fh: 1 };
  }

  /** Expand items by their copy count into print slots. */
  function slots() {
    const out = [];
    for (const it of state.items) for (let k = 0; k < Math.max(1, it.copies); k++) out.push(it);
    return out;
  }
  const perPage = () => Math.max(1, state.s.cols) * Math.max(1, state.s.rows);
  const pageCount = () => (state.items.length ? Math.ceil(slots().length / perPage()) : 0);

  /** Rotation actually used: manual rotation, or auto-rotate when image and cell orientation differ. */
  function effectiveRot(it, area, s = state.s) {
    if (it.manualRot || !s.autoRotate) return it.rot;
    const { w, h } = dims(it);
    const imgLand = w > h * 1.02, imgPort = h > w * 1.02;
    const cellLand = area.w > area.h * 1.02, cellPort = area.h > area.w * 1.02;
    // 270° = top of the image goes to the left, like printers rotate landscape pages.
    return (imgLand && cellPort) || (imgPort && cellLand) ? 270 : 0;
  }

  /** "All on 1 page": try every grid and orientation, keep the one that shows the most image area. */
  function applyAutoGrid() {
    const sl = slots();
    const n = sl.length;
    if (!n) return;
    let best = null;
    for (const orient of ['portrait', 'landscape']) {
      for (let cols = 1; cols <= Math.min(n, 12); cols++) {
        const rows = Math.ceil(n / cols);
        const s = { ...state.s, orient, cols, rows };
        const area = imageArea(cellsMm(s)[0], s);
        let total = 0;
        for (const it of sl) {
          const d = dims(it);
          const rot = effectiveRot(it, area, s);
          const iw = rot % 180 ? d.h : d.w, ih = rot % 180 ? d.w : d.h;
          const sc = Math.min(area.w / iw, area.h / ih);
          total += iw * ih * sc * sc;
        }
        if (!best || total > best.total * 1.0001) best = { total, orient, cols, rows };
      }
    }
    Object.assign(state.s, { orient: best.orient, cols: best.cols, rows: best.rows });
  }

  // ---------- Image sources (with adjustments) ----------
  function previewSource(it) {
    if (!Adjust.hasPixelChanges(it.adj)) return it.preview;
    const key = Adjust.pixelKey(it.adj);
    if (!it.proc || it.proc.key !== key) {
      it.proc = { key, canvas: Adjust.process(it.preview, it.adj, it.stats, 1) };
    }
    return it.proc.canvas;
  }

  /** Full-resolution source for printing/exporting; cache lives for one page render. */
  function fullSource(it, cache) {
    if (!Adjust.hasPixelChanges(it.adj)) return it.img;
    if (!cache.has(it.id)) cache.set(it.id, Adjust.process(it.img, it.adj, it.stats, it.w / it.preview.width));
    return cache.get(it.id);
  }

  // ---------- Drawing ----------
  function filterFor(s) {
    if (s.enhance) return 'grayscale(1) contrast(1.35) brightness(1.06)';
    if (s.grayscale) return 'grayscale(1)';
    return 'none';
  }

  function drawItem(ctx, it, area, k, s, source) {
    const d = dims(it);
    const rot = effectiveRot(it, area, s);
    const ax = area.x * k, ay = area.y * k, aw = area.w * k, ah = area.h * k;
    const sw = rot % 180 ? d.h : d.w;
    const sh = rot % 180 ? d.w : d.h;
    let sc = s.fit === 'cover' ? Math.max(aw / sw, ah / sh) : Math.min(aw / sw, ah / sh);
    sc *= (s.zoom / 100) * it.zoom;
    const dw = d.w * sc, dh = d.h * sc;
    const cx = ax + aw / 2 + it.panX * aw;
    const cy = ay + ah / 2 + it.panY * ah;
    const srcW = source.naturalWidth || source.width;
    const srcH = source.naturalHeight || source.height;

    ctx.save();
    ctx.beginPath();
    ctx.rect(ax, ay, aw, ah);
    ctx.clip();
    ctx.translate(cx, cy);
    ctx.rotate((rot * Math.PI) / 180);
    ctx.filter = filterFor(s);
    ctx.imageSmoothingEnabled = true;
    ctx.imageSmoothingQuality = 'high';
    ctx.drawImage(source, d.fx * srcW, d.fy * srcH, d.fw * srcW, d.fh * srcH, -dw / 2, -dh / 2, dw, dh);
    ctx.restore();
  }

  function fitText(ctx, text, maxW) {
    if (ctx.measureText(text).width <= maxW) return text;
    let lo = 0, hi = text.length;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (ctx.measureText(text.slice(0, mid) + '…').width <= maxW) lo = mid; else hi = mid - 1;
    }
    return text.slice(0, lo) + '…';
  }

  /** Draws one page. k = canvas pixels per mm. Same code path for preview, print, PDF and image export. */
  function drawPage(ctx, pageIdx, k, opts = {}) {
    const s = state.s;
    const { w, h } = pageSizeMm(s);
    const cells = cellsMm(s);
    const sl = slots();
    const total = pageCount();
    const cache = opts.cache || new Map();

    ctx.save();
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.fillStyle = '#fff';
    ctx.fillRect(0, 0, Math.ceil(w * k), Math.ceil(h * k));
    ctx.restore();

    cells.forEach((cell, i) => {
      const it = sl[pageIdx * cells.length + i];

      if (s.cutLines) {
        ctx.save();
        ctx.strokeStyle = '#8a8f98';
        ctx.lineWidth = Math.max(1, 0.2 * k);
        ctx.setLineDash([2 * k, 1.5 * k]);
        ctx.strokeRect(cell.x * k, cell.y * k, cell.w * k, cell.h * k);
        ctx.restore();
      }

      if (!it) {
        if (opts.preview) {
          ctx.save();
          ctx.fillStyle = '#f7f8fa';
          ctx.fillRect(cell.x * k, cell.y * k, cell.w * k, cell.h * k);
          ctx.strokeStyle = '#dde1e7';
          ctx.lineWidth = Math.max(1, 0.3 * k);
          ctx.setLineDash([1.5 * k, 1.5 * k]);
          ctx.strokeRect(cell.x * k, cell.y * k, cell.w * k, cell.h * k);
          ctx.restore();
        }
        return;
      }

      const area = imageArea(cell, s);
      drawItem(ctx, it, area, k, s, opts.preview ? previewSource(it) : fullSource(it, cache));

      if (s.captions) {
        ctx.save();
        ctx.fillStyle = '#333';
        ctx.font = `${2.8 * k}px system-ui, sans-serif`;
        ctx.textAlign = 'center';
        ctx.textBaseline = 'middle';
        const label = fitText(ctx, it.name, cell.w * k - 2 * k);
        ctx.fillText(label, (cell.x + cell.w / 2) * k, (cell.y + cell.h - CAPTION_MM / 2) * k);
        ctx.restore();
      }

      if (opts.preview && state.sel.has(it.id)) {
        ctx.save();
        ctx.strokeStyle = '#2563eb';
        ctx.lineWidth = Math.max(2, (it.id === state.primary ? 0.8 : 0.5) * k);
        if (it.id !== state.primary) ctx.setLineDash([2 * k, 1 * k]);
        ctx.strokeRect(area.x * k, area.y * k, area.w * k, area.h * k);
        ctx.restore();
      }
    });

    if (s.pageNumbers) {
      ctx.save();
      ctx.fillStyle = '#555';
      ctx.font = `${3 * k}px system-ui, sans-serif`;
      ctx.textAlign = 'center';
      ctx.textBaseline = 'middle';
      ctx.fillText(`Page ${pageIdx + 1} of ${total}`, (w / 2) * k, (h - s.margin - FOOTER_MM / 2) * k);
      ctx.restore();
    }
  }

  function renderPageCanvas(pageIdx, dpi) {
    const { w, h } = pageSizeMm();
    const k = dpi / 25.4;
    const c = document.createElement('canvas');
    c.width = Math.round(w * k);
    c.height = Math.round(h * k);
    drawPage(c.getContext('2d'), pageIdx, k, { preview: false, cache: new Map() });
    return c;
  }

  // ---------- Loading images ----------
  function scaledCanvas(src, w, h, maxSide) {
    const sc = Math.min(1, maxSide / Math.max(w, h));
    const c = document.createElement('canvas');
    c.width = Math.max(1, Math.round(w * sc));
    c.height = Math.max(1, Math.round(h * sc));
    const ctx = c.getContext('2d');
    ctx.imageSmoothingQuality = 'high';
    ctx.drawImage(src, 0, 0, c.width, c.height);
    return c;
  }

  async function loadItem(file) {
    const url = URL.createObjectURL(file);
    const img = new Image();
    img.decoding = 'async';
    img.src = url;
    try {
      await img.decode();
    } catch (e) {
      URL.revokeObjectURL(url);
      throw e;
    }
    const w = img.naturalWidth, h = img.naturalHeight;
    if (!w || !h) { URL.revokeObjectURL(url); throw new Error('Image has no size'); }
    const preview = scaledCanvas(img, w, h, PREVIEW_MAX_SIDE);
    const thumb = scaledCanvas(preview, preview.width, preview.height, 112).toDataURL('image/png');
    let stats = null;
    try { stats = Adjust.analyze(preview); } catch { /* e.g. tainted canvas: no auto/trim */ }
    const it = {
      id: nextId++, name: file.name || 'pasted image', url, img, preview, thumb, w, h,
      stats, crop: stats ? stats.crop : null, proc: null, groupId: null,
      rot: 0, manualRot: false, zoom: 1, panX: 0, panY: 0, copies: 1,
    };
    it.adj = recallAdj(it);
    return it;
  }

  // ---------- PDF input (pdf.js, loaded only when the first PDF arrives) ----------
  const isPdf = (f) => f.type === 'application/pdf' || /\.pdf$/i.test(f.name);
  const PDF_RENDER_DPI = 200; // resolution each PDF page is turned into an image at

  function loadScript(src) {
    return new Promise((resolve, reject) => {
      const s = document.createElement('script');
      s.src = src;
      s.onload = resolve;
      s.onerror = () => reject(new Error(`Could not load ${src}`));
      document.head.append(s);
    });
  }

  let pdfjsReady = null;
  function getPdfjs() {
    if (!pdfjsReady) {
      pdfjsReady = (async () => {
        await loadScript('lib/pdf.min.js');
        if (location.protocol === 'file:') {
          // Browsers block workers on file:// pages, so run pdf.js on the main thread instead.
          await loadScript('lib/pdf.worker.min.js');
        } else {
          window.pdfjsLib.GlobalWorkerOptions.workerSrc = 'lib/pdf.worker.min.js';
        }
        return window.pdfjsLib;
      })();
      pdfjsReady.catch(() => { pdfjsReady = null; });
    }
    return pdfjsReady;
  }

  /** Renders every page of a PDF to a JPEG File, so pages flow through the normal image pipeline. */
  async function pdfToImageFiles(file, onPage) {
    const pdfjsLib = await getPdfjs();
    const task = pdfjsLib.getDocument({
      data: new Uint8Array(await file.arrayBuffer()),
      isEvalSupported: false,
      enableXfa: false,
      useWasm: false,
      useSystemFonts: true,
      verbosity: 0,
    });
    const doc = await task.promise;
    const base = file.name.replace(/\.pdf$/i, '');
    const out = [];
    try {
      for (let n = 1; n <= doc.numPages; n++) {
        onPage(n, doc.numPages);
        const page = await doc.getPage(n);
        const viewport = page.getViewport({ scale: PDF_RENDER_DPI / 72 });
        const c = document.createElement('canvas');
        c.width = Math.max(1, Math.round(viewport.width));
        c.height = Math.max(1, Math.round(viewport.height));
        const ctx = c.getContext('2d');
        ctx.fillStyle = '#fff';
        ctx.fillRect(0, 0, c.width, c.height);
        await page.render({ canvasContext: ctx, canvas: c, viewport }).promise;
        const blob = await toBlob(c, 'image/jpeg', 0.92);
        c.width = c.height = 0;
        page.cleanup();
        const pad = String(n).padStart(String(doc.numPages).length, '0');
        out.push(new File([blob], `${base} - page ${pad}.jpg`, { type: 'image/jpeg' }));
      }
    } finally {
      task.destroy();
    }
    return out;
  }

  async function addFiles(fileList) {
    const all = Array.from(fileList || []);
    const files = all.filter((f) => isPdf(f) || (f.type && f.type.startsWith('image/')) || IMG_EXT.test(f.name));
    const skipped = all.length - files.length;
    if (!files.length) {
      toast(all.length ? 'Those files are not images or PDFs.' : 'No files found.');
      return;
    }
    files.sort((a, b) => collator.compare(a.name, b.name));
    const failed = [];
    const firstNew = state.items.length;
    try {
      for (let i = 0; i < files.length; i++) {
        const f = files[i];
        const prefix = files.length > 1 ? `File ${i + 1} / ${files.length}: ` : '';
        if (isPdf(f)) {
          let pages;
          try {
            busy(`${prefix}Opening ${f.name}…`);
            pages = await pdfToImageFiles(f, (n, total) => busy(`${prefix}Reading ${f.name}, page ${n} of ${total}…`));
          } catch (err) {
            const why = err && err.name === 'PasswordException' ? 'password-protected'
              : err && err.name === 'InvalidPDFException' ? 'not a valid PDF' : (err && err.message) || 'unreadable';
            failed.push(`${f.name} (${why})`);
            continue;
          }
          for (const pf of pages) {
            try { state.items.push(await loadItem(pf)); } catch { failed.push(pf.name); }
          }
          continue;
        }
        if (files.length > 2) busy(`Loading images… ${i + 1} / ${files.length}`);
        try {
          state.items.push(await loadItem(f));
        } catch {
          failed.push(f.name);
        }
      }
    } finally {
      busy(null);
    }
    const msgs = [];
    const added = state.items.slice(firstNew);
    if (added.length) msgs.push(`Added ${added.length} image${added.length > 1 ? 's' : ''}${files.some(isPdf) ? ' / PDF pages' : ''}.`);
    const restored = added.filter((it) => !Adjust.isDefault(it.adj)).length;
    if (restored) msgs.push(`Restored saved adjustments for ${restored}.`);
    if (failed.length) msgs.push(`Could not read ${failed.length}: ${failed.slice(0, 3).join(', ')}${failed.length > 3 ? '…' : ''}`);
    if (skipped) msgs.push(`Skipped ${skipped} non-image file${skipped > 1 ? 's' : ''}.`);
    if (msgs.length) toast(msgs.join(' '));
    changed({ items: true });
  }

  function removeItems(ids) {
    const kill = new Set(ids);
    if (!kill.size) return;
    const firstIdx = state.items.findIndex((i) => kill.has(i.id));
    state.items.filter((i) => kill.has(i.id)).forEach((it) => URL.revokeObjectURL(it.url));
    state.items = state.items.filter((i) => !kill.has(i.id));
    const hadSelection = [...kill].some((id) => state.sel.has(id));
    kill.forEach((id) => state.sel.delete(id));
    if (hadSelection && !state.sel.size) {
      const next = state.items[Math.min(firstIdx, state.items.length - 1)];
      if (next) state.sel.add(next.id);
    }
    if (!state.sel.has(state.primary)) state.primary = state.sel.size ? [...state.sel].pop() : null;
    pruneGroups();
    changed({ items: true });
  }

  function clearAll() {
    if (!state.items.length) return;
    if (!confirm(`Remove all ${state.items.length} images from the layout? (Your files are not touched.)`)) return;
    state.items.forEach((it) => URL.revokeObjectURL(it.url));
    state.items = [];
    state.groups = [];
    state.sel.clear();
    state.primary = null;
    changed({ items: true });
  }

  // ---------- Selection ----------
  const selectedItems = () => state.items.filter((i) => state.sel.has(i.id));
  const primaryItem = () => state.items.find((i) => i.id === state.primary && state.sel.has(i.id)) || selectedItems()[0] || null;

  function setSelection(ids, primary, { scroll = true } = {}) {
    state.sel = new Set(ids);
    state.primary = primary != null ? primary : (ids.length ? ids[ids.length - 1] : null);
    afterSelection(scroll);
  }
  const select = (id, opts) => setSelection(id == null ? [] : [id], id, opts);

  /** Click with Ctrl/Cmd toggles, Shift selects a range, plain click selects one. */
  function clickSelect(id, e, opts) {
    if (e && (e.ctrlKey || e.metaKey)) {
      const ids = new Set(state.sel);
      if (ids.has(id)) {
        ids.delete(id);
        setSelection([...ids], state.primary === id ? [...ids].pop() : state.primary, opts);
      } else {
        ids.add(id);
        setSelection([...ids], id, opts);
      }
    } else if (e && e.shiftKey && state.primary != null) {
      const a = state.items.findIndex((i) => i.id === state.primary);
      const b = state.items.findIndex((i) => i.id === id);
      if (a < 0 || b < 0) { select(id, opts); return; }
      const [lo, hi] = a < b ? [a, b] : [b, a];
      setSelection(state.items.slice(lo, hi + 1).map((i) => i.id), state.primary, opts);
    } else {
      select(id, opts);
    }
  }

  function afterSelection(scroll = true) {
    $$('#list li').forEach((li) => {
      li.classList.toggle('selected', state.sel.has(+li.dataset.id));
      li.classList.toggle('primary', +li.dataset.id === state.primary);
    });
    if (scroll && state.primary != null) {
      const li = $(`#list li[data-id="${state.primary}"]`);
      if (li) li.scrollIntoView({ block: 'nearest' });
    }
    renderSel();
    renderAdj();
    renderGroups();
    redraw();
  }

  // ---------- Reordering ----------
  function moveSelected(where) {
    if (!state.sel.size) return;
    const isSel = (i) => state.sel.has(i.id);
    const chosen = state.items.filter(isSel);
    const rest = state.items.filter((i) => !isSel(i));
    if (where === 'top') state.items = [...chosen, ...rest];
    else if (where === 'bottom') state.items = [...rest, ...chosen];
    else {
      const arr = state.items.slice();
      if (where === 'up') {
        for (let i = 1; i < arr.length; i++) if (isSel(arr[i]) && !isSel(arr[i - 1])) [arr[i - 1], arr[i]] = [arr[i], arr[i - 1]];
      } else {
        for (let i = arr.length - 2; i >= 0; i--) if (isSel(arr[i]) && !isSel(arr[i + 1])) [arr[i], arr[i + 1]] = [arr[i + 1], arr[i]];
      }
      state.items = arr;
    }
    changed({ items: true });
    scrollToItem(state.primary);
  }

  /** Moves the selected images so the first one lands at position pos (1-based). */
  function moveSelectedTo(pos) {
    if (!state.sel.size) return;
    const chosen = state.items.filter((i) => state.sel.has(i.id));
    const rest = state.items.filter((i) => !state.sel.has(i.id));
    const at = clamp(Math.round(pos) - 1, 0, rest.length);
    state.items = [...rest.slice(0, at), ...chosen, ...rest.slice(at)];
    changed({ items: true });
    scrollToItem(state.primary);
  }

  // ---------- Groups ----------
  const groupById = (id) => state.groups.find((g) => g.id === id) || null;

  function pruneGroups() {
    for (const g of state.groups) {
      const members = state.items.filter((i) => i.groupId === g.id);
      if (members.length < 2) members.forEach((i) => { i.groupId = null; });
    }
    state.groups = state.groups.filter((g) => state.items.some((i) => i.groupId === g.id));
  }

  /** Images adjusted together become a group (unless they already are exactly one group). */
  function ensureGroup(items) {
    if (items.length < 2) return false;
    const gid = items[0].groupId;
    if (gid && items.every((i) => i.groupId === gid) && state.items.filter((i) => i.groupId === gid).length === items.length) return false;
    const id = nextGroupId++;
    state.groups.push({ id, name: `Group ${id}`, color: GROUP_COLORS[(id - 1) % GROUP_COLORS.length] });
    items.forEach((i) => { i.groupId = id; });
    pruneGroups();
    return true;
  }

  function ungroup(id) {
    state.items.forEach((i) => { if (i.groupId === id) i.groupId = null; });
    pruneGroups();
    renderList();
    renderGroups();
  }

  // ---------- UI rendering ----------
  const pagesEl = $('#pages');
  const workspace = $('#workspace');
  let pageEls = [];
  let rafPending = false;

  const io = new IntersectionObserver((entries) => {
    for (const e of entries) {
      const pe = pageEls.find((p) => p.canvas === e.target);
      if (pe) pe.visible = e.isIntersecting;
    }
    scheduleRender();
  }, { root: workspace, rootMargin: '600px' });

  function scheduleRender() {
    if (rafPending) return;
    rafPending = true;
    requestAnimationFrame(() => {
      rafPending = false;
      const { w } = pageSizeMm();
      pageEls.forEach((pe, i) => {
        if (pe.dirty && pe.visible) {
          drawPage(pe.canvas.getContext('2d'), i, pe.canvas.width / w, { preview: true });
          pe.dirty = false;
        }
      });
    });
  }

  function redraw() {
    pageEls.forEach((pe) => { pe.dirty = true; });
    scheduleRender();
  }

  function rebuildPages() {
    const n = pageCount();
    $('#empty').hidden = n > 0;
    while (pageEls.length > n) {
      const pe = pageEls.pop();
      io.unobserve(pe.canvas);
      pe.wrap.remove();
    }
    while (pageEls.length < n) {
      const wrap = document.createElement('div');
      wrap.className = 'page';
      const label = document.createElement('div');
      label.className = 'page-label';
      const canvas = document.createElement('canvas');
      canvas.dataset.page = String(pageEls.length);
      attachCanvasEvents(canvas);
      wrap.append(label, canvas);
      pagesEl.append(wrap);
      const pe = { wrap, label, canvas, visible: false, dirty: true };
      pageEls.push(pe);
      io.observe(canvas);
    }
    const { w, h } = pageSizeMm();
    const dpr = window.devicePixelRatio || 1;
    const cssW = Math.round(w * PREVIEW_PX_PER_MM * state.previewScale);
    const cssH = Math.round(h * PREVIEW_PX_PER_MM * state.previewScale);
    pageEls.forEach((pe, i) => {
      const pw = Math.round(cssW * dpr), ph = Math.round(cssH * dpr);
      if (pe.canvas.width !== pw || pe.canvas.height !== ph) {
        pe.canvas.width = pw;
        pe.canvas.height = ph;
      }
      pe.canvas.style.width = cssW + 'px';
      pe.canvas.style.height = cssH + 'px';
      pe.label.textContent = `Page ${i + 1} of ${n}`;
    });
    $('#pz-val').textContent = Math.round(state.previewScale * 100) + '%';
    redraw();
  }

  function renderList() {
    const ul = $('#list');
    ul.textContent = '';
    $('#count').textContent = state.items.length;
    const frag = document.createDocumentFragment();
    state.items.forEach((it, idx) => {
      const li = document.createElement('li');
      li.dataset.id = it.id;
      li.draggable = true;
      li.classList.toggle('selected', state.sel.has(it.id));
      li.classList.toggle('primary', it.id === state.primary);
      const g = groupById(it.groupId);
      if (g) li.style.setProperty('--group', g.color);
      li.classList.toggle('grouped', !!g);
      li.innerHTML = '<span class="idx"></span><img alt=""><div class="meta"><div class="name"></div><div class="sub"></div></div><button class="icon-btn" title="Remove">✕</button>';
      li.querySelector('.idx').textContent = idx + 1;
      li.querySelector('img').src = it.thumb;
      li.querySelector('.name').textContent = it.name;
      li.querySelector('.name').title = it.name;
      const bits = [`${it.w} × ${it.h}px`];
      if (it.copies > 1) bits.push(`${it.copies} copies`);
      if (!Adjust.isDefault(it.adj)) bits.push('adjusted');
      if (g) bits.push(g.name);
      li.querySelector('.sub').textContent = bits.join(' · ');
      frag.append(li);
    });
    ul.append(frag);
  }

  function renderGroups() {
    const box = $('#groups');
    box.textContent = '';
    box.hidden = !state.groups.length;
    for (const g of state.groups) {
      const members = state.items.filter((i) => i.groupId === g.id);
      const allSel = members.every((i) => state.sel.has(i.id)) && members.length === state.sel.size;
      const chip = document.createElement('span');
      chip.className = 'chip' + (allSel ? ' active' : '');
      chip.style.setProperty('--group', g.color);
      chip.innerHTML = '<button class="chip-main"><i></i><span></span></button><button class="chip-x" title="Ungroup (keeps each image\'s adjustments)">✕</button>';
      chip.querySelector('span').textContent = `${g.name} (${members.length})`;
      chip.querySelector('.chip-main').title = `Select the ${members.length} images in ${g.name}`;
      chip.querySelector('.chip-main').addEventListener('click', () => setSelection(members.map((i) => i.id), members[0].id));
      chip.querySelector('.chip-x').addEventListener('click', () => ungroup(g.id));
      box.append(chip);
    }
  }

  function renderSel() {
    const items = selectedItems();
    const it = primaryItem();
    $('#sel').hidden = !it;
    if (!it) return;
    const multi = items.length > 1;
    $('#sel-title').textContent = multi ? `${items.length} images selected` : 'Selected image';
    $('#sel-thumb').src = it.thumb;
    $('#sel-name').textContent = multi ? `${it.name} + ${items.length - 1} more` : it.name;
    $('#sel-name').title = items.map((i) => i.name).join('\n');
    const d = dims(it);
    $('#sel-dims').textContent = `${it.w} × ${it.h}px`
      + (it.adj.trim && it.crop ? ` · trimmed to ${Math.round(d.w)} × ${Math.round(d.h)}` : '')
      + (it.manualRot ? ` · rotated ${it.rot}°` : '');
    $('#sel-zoom').value = Math.round(it.zoom * 100);
    $('#sel-zoom-val').textContent = Math.round(it.zoom * 100) + '%';
    if (document.activeElement !== $('#sel-copies')) $('#sel-copies').value = it.copies;
    const pos = state.items.indexOf(items[0]) + 1;
    if (document.activeElement !== $('#sel-pos')) $('#sel-pos').value = pos;
    $('#sel-pos').max = state.items.length;
    $('#sel-pos-of').textContent = `of ${state.items.length}`;
  }

  function renderAdj() {
    const items = selectedItems();
    const p = primaryItem();
    $('#adj').hidden = !p;
    if (!p) return;
    $('#adj-scope').textContent = items.length > 1 ? `${items.length} images` : '1 image';
    $$('[data-adj]').forEach((el) => {
      const k = el.dataset.adj;
      const mixed = new Set(items.map((i) => i.adj[k])).size > 1;
      if (el.type === 'checkbox') {
        el.checked = !!p.adj[k];
        el.indeterminate = mixed;
      } else if (document.activeElement !== el) {
        el.value = p.adj[k];
      }
      const out = $(`output[data-adj-out="${k}"]`);
      if (out) out.textContent = mixed ? 'mixed' : (p.adj[k] > 0 && k !== 'sharpness' ? '+' : '') + p.adj[k];
    });
    const trimEl = $('[data-adj="trim"]');
    trimEl.closest('label').title = items.some((i) => i.crop)
      ? 'Crop away plain borders around the content'
      : 'No plain border was found on the selected image(s)';
  }

  function updateStatus() {
    const n = state.items.length;
    const slotsN = slots().length;
    const pages = pageCount();
    $('#status').textContent = n
      ? `${n} image${n > 1 ? 's' : ''}${slotsN !== n ? ` (${slotsN} prints)` : ''} · ${pages} page${pages > 1 ? 's' : ''} · ${perPage()} per page`
      : '';
    ['#btn-print', '#btn-pdf', '#btn-png', '#btn-jpg'].forEach((s) => { $(s).disabled = !n; });
  }

  function syncControls() {
    const s = state.s;
    $$('[data-setting]').forEach((el) => {
      const v = s[el.dataset.setting];
      if (el.classList.contains('seg')) {
        $$('button', el).forEach((b) => b.classList.toggle('active', b.dataset.value === String(v)));
      } else if (el.type === 'checkbox') {
        el.checked = !!v;
      } else if (document.activeElement !== el) {
        el.value = v;
      }
    });
    $$('output[data-for]').forEach((o) => { o.textContent = s[o.dataset.for] + (o.dataset.unit || ''); });
    const active = s.autoGrid ? 'auto'
      : (PRESETS.find((p) => !p.auto && p.cols === s.cols && p.rows === s.rows && p.orient === s.orient) || {}).id;
    $$('#presets .preset').forEach((b) => b.classList.toggle('active', b.dataset.id === active));
    $$('#zooms button').forEach((b) => b.classList.toggle('active', +b.dataset.zoom === s.zoom));
    // Enhance implies black & white.
    const gray = $('[data-setting="grayscale"]');
    gray.disabled = s.enhance;
    if (s.enhance) gray.checked = true;
  }

  /** Central "something changed" handler. */
  function changed(opts = {}) {
    if (state.s.autoGrid) applyAutoGrid();
    for (const id of state.sel) if (!state.items.some((i) => i.id === id)) state.sel.delete(id);
    if (!state.sel.has(state.primary)) state.primary = state.sel.size ? [...state.sel].pop() : null;
    saveSettings();
    syncControls();
    if (opts.items) renderList();
    renderSel();
    renderAdj();
    renderGroups();
    const { w, h } = pageSizeMm();
    if (state.autoFit && state.fitKey !== `${w}x${h}`) state.previewScale = fitScale();
    state.fitKey = `${w}x${h}`;
    rebuildPages();
    updateStatus();
  }

  function setSetting(key, v) {
    if (key === 'cols') v = clamp(Math.round(v), 1, 10);
    if (key === 'rows') v = clamp(Math.round(v), 1, 12);
    if (key === 'margin') v = clamp(v, 0, 50);
    if (key === 'gap') v = clamp(v, 0, 50);
    if (key === 'zoom') v = clamp(Math.round(v), 10, 400);
    state.s[key] = v;
    if (key === 'cols' || key === 'rows' || key === 'orient') state.s.autoGrid = false;
    changed();
  }

  // ---------- Build static controls ----------
  function buildControls() {
    const paperSel = $('#paper');
    Object.entries(PAPERS).forEach(([id, p]) => paperSel.add(new Option(p.label, id)));

    const presetsEl = $('#presets');
    PRESETS.forEach((p) => {
      const b = document.createElement('button');
      b.className = 'preset';
      b.dataset.id = p.id;
      b.title = p.auto ? 'Fit every image on a single page, choosing the best grid automatically' : `${p.cols} × ${p.rows}, ${p.orient}`;
      const icon = document.createElement('div');
      icon.className = 'preset-icon';
      if (p.auto) {
        icon.classList.add('auto');
        icon.style.width = '22px';
        icon.style.height = '30px';
        icon.textContent = '✦';
      } else {
        const land = p.orient === 'landscape';
        icon.style.width = (land ? 30 : 22) + 'px';
        icon.style.height = (land ? 22 : 30) + 'px';
        icon.style.gridTemplateColumns = `repeat(${p.cols}, 1fr)`;
        icon.style.gridTemplateRows = `repeat(${p.rows}, 1fr)`;
        for (let i = 0; i < p.cols * p.rows; i++) icon.append(document.createElement('span'));
      }
      const label = document.createElement('span');
      label.textContent = p.label;
      b.append(icon, label);
      b.addEventListener('click', () => {
        if (p.auto) {
          state.s.autoGrid = true;
        } else {
          Object.assign(state.s, { autoGrid: false, cols: p.cols, rows: p.rows, orient: p.orient });
        }
        changed();
      });
      presetsEl.append(b);
    });

    const zoomsEl = $('#zooms');
    ZOOMS.forEach((z) => {
      const b = document.createElement('button');
      b.dataset.zoom = z;
      b.textContent = z + '%';
      b.addEventListener('click', () => setSetting('zoom', z));
      zoomsEl.append(b);
    });

    $$('[data-setting]').forEach((el) => {
      const key = el.dataset.setting;
      if (el.classList.contains('seg')) {
        el.addEventListener('click', (e) => {
          const b = e.target.closest('button[data-value]');
          if (b) setSetting(key, b.dataset.value);
        });
        return;
      }
      const evt = el.tagName === 'SELECT' || el.type === 'checkbox' ? 'change' : 'input';
      el.addEventListener(evt, () => {
        let v;
        if (el.type === 'checkbox') v = el.checked;
        else if (el.type === 'number' || el.type === 'range' || el.dataset.type === 'number') v = parseFloat(el.value);
        else v = el.value;
        if (typeof v === 'number' && !Number.isFinite(v)) return;
        setSetting(key, v);
      });
    });
  }

  // ---------- Preview interaction (select / pan / zoom) ----------
  function hitTest(canvas, clientX, clientY) {
    const r = canvas.getBoundingClientRect();
    const { w, h } = pageSizeMm();
    const mx = ((clientX - r.left) / r.width) * w;
    const my = ((clientY - r.top) / r.height) * h;
    const page = +canvas.dataset.page;
    const cells = cellsMm();
    const sl = slots();
    for (let i = 0; i < cells.length; i++) {
      const c = cells[i];
      if (mx >= c.x && mx <= c.x + c.w && my >= c.y && my <= c.y + c.h) {
        const it = sl[page * cells.length + i];
        if (!it) return null;
        return { it, area: imageArea(c), cssPerMm: r.width / w };
      }
    }
    return null;
  }

  let drag = null;
  function attachCanvasEvents(canvas) {
    canvas.addEventListener('pointerdown', (e) => {
      if (e.button !== 0) return;
      const hit = hitTest(canvas, e.clientX, e.clientY);
      if (!hit) { if (!e.ctrlKey && !e.metaKey && !e.shiftKey) select(null); return; }
      const modified = e.ctrlKey || e.metaKey || e.shiftKey;
      // A plain click on an image that is part of a multi-selection keeps the selection (so you can still pan it).
      if (modified || !state.sel.has(hit.it.id)) clickSelect(hit.it.id, e);
      else if (state.primary !== hit.it.id) { state.primary = hit.it.id; afterSelection(); }
      if (modified) return;
      drag = {
        it: hit.it, x: e.clientX, y: e.clientY, px: hit.it.panX, py: hit.it.panY,
        aw: hit.area.w * hit.cssPerMm, ah: hit.area.h * hit.cssPerMm, moved: false,
      };
      canvas.setPointerCapture(e.pointerId);
    });
    canvas.addEventListener('pointermove', (e) => {
      if (!drag) return;
      const dx = e.clientX - drag.x, dy = e.clientY - drag.y;
      if (!drag.moved && Math.hypot(dx, dy) < 3) return;
      drag.moved = true;
      canvas.classList.add('grabbing');
      drag.it.panX = drag.px + dx / drag.aw;
      drag.it.panY = drag.py + dy / drag.ah;
      redraw();
    });
    const end = (e) => {
      if (drag && !drag.moved && state.sel.size > 1 && !e.ctrlKey && !e.metaKey && !e.shiftKey && e.type === 'pointerup') {
        select(drag.it.id); // plain click without dragging narrows the selection to this image
      }
      drag = null;
      canvas.classList.remove('grabbing');
    };
    canvas.addEventListener('pointerup', end);
    canvas.addEventListener('pointercancel', end);
    canvas.addEventListener('dblclick', (e) => {
      const hit = hitTest(canvas, e.clientX, e.clientY);
      if (!hit) return;
      Object.assign(hit.it, { zoom: 1, panX: 0, panY: 0 });
      renderSel();
      redraw();
    });
  }

  function zoomItems(items, factor) {
    items.forEach((it) => { it.zoom = clamp(it.zoom * factor, 0.1, 10); });
    renderSel();
    redraw();
  }

  function setPreviewScale(v) {
    state.previewScale = clamp(v, 0.3, 4);
    rebuildPages();
  }

  workspace.addEventListener('wheel', (e) => {
    if (!(e.ctrlKey || e.metaKey || e.altKey)) return;
    e.preventDefault();
    const factor = e.deltaY < 0 ? 1.08 : 1 / 1.08;
    const canvas = e.target.closest && e.target.closest('.page canvas');
    const hit = canvas && hitTest(canvas, e.clientX, e.clientY);
    if (hit) {
      if (!state.sel.has(hit.it.id)) select(hit.it.id);
      zoomItems([hit.it], factor);
    } else {
      state.autoFit = false;
      setPreviewScale(state.previewScale * factor);
    }
  }, { passive: false });

  workspace.addEventListener('pointerdown', (e) => {
    if (e.target === workspace || e.target === pagesEl) select(null);
  });

  // ---------- Selected-image panel (acts on every selected image) ----------
  function bindSelPanel() {
    const rotate = (delta) => {
      const items = selectedItems();
      if (!items.length) return;
      const area = imageArea(cellsMm()[0]);
      items.forEach((it) => {
        it.rot = (effectiveRot(it, area) + delta + 360) % 360;
        it.manualRot = true;
      });
      changed();
    };
    $('#sel-rot-l').addEventListener('click', () => rotate(-90));
    $('#sel-rot-r').addEventListener('click', () => rotate(90));
    $('#sel-rot-auto').addEventListener('click', () => {
      selectedItems().forEach((it) => Object.assign(it, { rot: 0, manualRot: false }));
      changed();
    });
    $('#sel-zoom').addEventListener('input', (e) => {
      const z = clamp(+e.target.value / 100, 0.1, 10);
      selectedItems().forEach((it) => { it.zoom = z; });
      $('#sel-zoom-val').textContent = Math.round(z * 100) + '%';
      redraw();
    });
    $('#sel-zoom-in').addEventListener('click', () => zoomItems(selectedItems(), 1.1));
    $('#sel-zoom-out').addEventListener('click', () => zoomItems(selectedItems(), 1 / 1.1));
    $('#sel-reset').addEventListener('click', () => {
      selectedItems().forEach((it) => Object.assign(it, { zoom: 1, panX: 0, panY: 0 }));
      renderSel();
      redraw();
    });
    $('#sel-apply-all').addEventListener('click', () => {
      const it = primaryItem();
      if (!it) return;
      state.items.forEach((o) => Object.assign(o, { zoom: it.zoom, panX: it.panX, panY: it.panY }));
      toast(`Applied ${Math.round(it.zoom * 100)}% zoom and position to all ${state.items.length} images.`);
      redraw();
    });
    $('#sel-copies').addEventListener('input', (e) => {
      const v = parseInt(e.target.value, 10);
      if (!Number.isFinite(v)) return;
      selectedItems().forEach((it) => { it.copies = clamp(v, 1, 999); });
      changed({ items: true });
    });
    $('#sel-fill').addEventListener('click', () => {
      selectedItems().forEach((it) => { it.copies = perPage(); });
      changed({ items: true });
    });
    $('#sel-remove').addEventListener('click', () => removeItems([...state.sel]));

    $('#sel-top').addEventListener('click', () => moveSelected('top'));
    $('#sel-up').addEventListener('click', () => moveSelected('up'));
    $('#sel-down').addEventListener('click', () => moveSelected('down'));
    $('#sel-bottom').addEventListener('click', () => moveSelected('bottom'));
    const pos = $('#sel-pos');
    const applyPos = () => {
      const v = parseInt(pos.value, 10);
      if (Number.isFinite(v)) moveSelectedTo(v);
    };
    pos.addEventListener('change', applyPos);
    pos.addEventListener('keydown', (e) => { if (e.key === 'Enter') { applyPos(); pos.select(); } });
  }

  // ---------- Adjustments panel ----------
  function afterAdjChange(items, layoutChanged) {
    const grouped = ensureGroup(items);
    rememberAdj(items);
    if (layoutChanged || grouped) changed({ items: true });
    else {
      renderAdj();
      redraw();
      clearTimeout(afterAdjChange.t);
      afterAdjChange.t = setTimeout(renderList, 300); // "adjusted" tags in the list
    }
  }

  function bindAdjPanel() {
    $$('[data-adj]').forEach((el) => {
      const k = el.dataset.adj;
      const evt = el.type === 'checkbox' ? 'change' : 'input';
      el.addEventListener(evt, () => {
        const items = selectedItems();
        if (!items.length) return;
        const v = el.type === 'checkbox' ? el.checked : clamp(parseInt(el.value, 10) || 0, -100, 100);
        items.forEach((it) => { it.adj = { ...it.adj, [k]: v }; });
        afterAdjChange(items, k === 'trim');
      });
      if (el.type === 'range') {
        // Double-click a slider to reset just that setting.
        el.addEventListener('dblclick', () => {
          const items = selectedItems();
          items.forEach((it) => { it.adj = { ...it.adj, [k]: 0 }; });
          afterAdjChange(items, false);
        });
      }
    });
    $('#adj-auto').addEventListener('click', () => {
      const items = selectedItems();
      items.forEach((it) => { it.adj = { ...it.adj, ...Adjust.autoValues(it.stats) }; });
      afterAdjChange(items, false);
      toast(items.length > 1 ? `Auto-adjusted ${items.length} images (each tuned individually).` : 'Auto-adjusted.');
    });
    $('#adj-reset').addEventListener('click', () => {
      const items = selectedItems();
      const hadTrim = items.some((it) => it.adj.trim);
      items.forEach((it) => { it.adj = { ...Adjust.DEFAULT_ADJ }; });
      afterAdjChange(items, hadTrim);
    });
  }

  // ---------- Image list: select, remove, reorder ----------
  function bindList() {
    const ul = $('#list');
    const DND_TYPE = 'application/x-imageprinter-id';
    let dragId = null;

    ul.addEventListener('click', (e) => {
      const li = e.target.closest('li');
      if (!li) return;
      const id = +li.dataset.id;
      if (e.target.closest('.icon-btn')) {
        removeItems(state.sel.has(id) && state.sel.size > 1 ? [...state.sel] : [id]);
        return;
      }
      clickSelect(id, e, { scroll: false });
      if (!e.ctrlKey && !e.metaKey && !e.shiftKey) scrollToItem(id);
    });
    ul.addEventListener('dragstart', (e) => {
      const li = e.target.closest('li');
      if (!li) return;
      dragId = +li.dataset.id;
      e.dataTransfer.setData(DND_TYPE, String(dragId));
      e.dataTransfer.effectAllowed = 'move';
      li.classList.add('dragging');
    });
    const clearMarks = () => $$('#list li').forEach((l) => l.classList.remove('drop-before', 'drop-after', 'dragging'));
    ul.addEventListener('dragover', (e) => {
      if (dragId == null) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = 'move';
      const li = e.target.closest('li');
      $$('#list li').forEach((l) => l.classList.remove('drop-before', 'drop-after'));
      if (!li) return;
      const r = li.getBoundingClientRect();
      li.classList.add(e.clientY < r.top + r.height / 2 ? 'drop-before' : 'drop-after');
    });
    ul.addEventListener('drop', (e) => {
      if (dragId == null) return;
      e.preventDefault();
      e.stopPropagation();
      const li = e.target.closest('li');
      // Dragging a selected image moves the whole selection.
      const moving = state.sel.has(dragId) ? state.items.filter((i) => state.sel.has(i.id)) : state.items.filter((i) => i.id === dragId);
      const movingIds = new Set(moving.map((i) => i.id));
      if (!li || !movingIds.has(+li.dataset.id)) {
        const rest = state.items.filter((i) => !movingIds.has(i.id));
        let to = rest.length;
        if (li) {
          const r = li.getBoundingClientRect();
          to = rest.findIndex((i) => i.id === +li.dataset.id) + (e.clientY < r.top + r.height / 2 ? 0 : 1);
        }
        state.items = [...rest.slice(0, to), ...moving, ...rest.slice(to)];
      }
      dragId = null;
      clearMarks();
      changed({ items: true });
    });
    ul.addEventListener('dragend', () => { dragId = null; clearMarks(); });

    $('#btn-sel-all').addEventListener('click', () => setSelection(state.items.map((i) => i.id), state.primary, { scroll: false }));
    $('#btn-sel-none').addEventListener('click', () => select(null));
    $('#btn-reverse').addEventListener('click', () => {
      state.items.reverse();
      changed({ items: true });
    });
  }

  function scrollToItem(id) {
    const idx = slots().findIndex((i) => i.id === id);
    if (idx < 0) return;
    const pe = pageEls[Math.floor(idx / perPage())];
    if (pe) pe.wrap.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  }

  // ---------- File drop / browse / paste ----------
  function bindFileInput() {
    const input = $('#file-input');
    const browse = () => input.click();
    $('#btn-add').addEventListener('click', browse);
    $('#drop-target').addEventListener('click', browse);
    input.addEventListener('change', () => {
      addFiles(input.files);
      input.value = '';
    });

    const overlay = $('#drop-overlay');
    let depth = 0;
    const hasFiles = (e) => e.dataTransfer && Array.from(e.dataTransfer.types || []).includes('Files');
    window.addEventListener('dragenter', (e) => {
      if (!hasFiles(e)) return;
      e.preventDefault();
      depth++;
      overlay.hidden = false;
    });
    window.addEventListener('dragleave', (e) => {
      if (!hasFiles(e)) return;
      depth = Math.max(0, depth - 1);
      if (!depth) overlay.hidden = true;
    });
    window.addEventListener('dragover', (e) => {
      if (!hasFiles(e)) return;
      e.preventDefault();
      e.dataTransfer.dropEffect = 'copy';
    });
    window.addEventListener('drop', (e) => {
      if (!hasFiles(e)) return;
      e.preventDefault();
      depth = 0;
      overlay.hidden = true;
      addFiles(e.dataTransfer.files);
    });

    document.addEventListener('paste', (e) => {
      if (isTyping(e.target)) return;
      const files = Array.from((e.clipboardData && e.clipboardData.files) || []);
      if (!files.length) return;
      e.preventDefault();
      const stamp = new Date().toISOString().slice(0, 19).replace(/[:T]/g, '-');
      const named = files.map((f, i) => (f.name && f.name !== 'image.png')
        ? f : new File([f], `pasted-${stamp}${files.length > 1 ? '-' + (i + 1) : ''}.${(f.type.split('/')[1] || 'png')}`, { type: f.type }));
      addFiles(named);
    });
  }

  const isTyping = (el) => el && (el.tagName === 'INPUT' && !['checkbox', 'range', 'button'].includes(el.type)
    || el.tagName === 'TEXTAREA' || el.isContentEditable);

  // ---------- Output: print / PDF / PNG / JPG ----------
  function busy(text) {
    $('#busy').hidden = !text;
    if (text) $('#busy-text').textContent = text;
  }

  let toastTimer;
  function toast(msg) {
    const t = $('#toast');
    t.textContent = msg;
    t.classList.add('show');
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => t.classList.remove('show'), 3500);
  }

  function download(blob, name) {
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = name;
    document.body.append(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 30000);
  }

  function baseName() {
    const d = new Date();
    const p = (n) => String(n).padStart(2, '0');
    return `prints-${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}`;
  }

  function requireItems() {
    if (state.items.length) return true;
    toast('Add some images first.');
    return false;
  }

  let printUrls = [];
  function clearPrintRoot() {
    $('#print-root').textContent = '';
    printUrls.forEach((u) => URL.revokeObjectURL(u));
    printUrls = [];
  }
  function preparePrintPage() {
    const { w, h } = pageSizeMm();
    $('#page-style').textContent = `@page { size: ${w}mm ${h}mm; margin: 0; }`;
    const div = document.createElement('div');
    div.className = 'print-page';
    div.style.width = w + 'mm';
    div.style.height = h + 'mm';
    return div;
  }

  async function doPrint() {
    if (!requireItems()) return;
    clearPrintRoot();
    const root = $('#print-root');
    const n = pageCount();
    try {
      for (let p = 0; p < n; p++) {
        busy(`Preparing page ${p + 1} of ${n} for printing…`);
        await sleep(0);
        const c = renderPageCanvas(p, state.s.dpi);
        const blob = await toBlob(c, 'image/jpeg', 0.95);
        c.width = c.height = 0;
        const url = URL.createObjectURL(blob);
        printUrls.push(url);
        const img = new Image();
        img.src = url;
        await img.decode();
        const page = preparePrintPage();
        page.append(img);
        root.append(page);
      }
    } catch (err) {
      busy(null);
      clearPrintRoot();
      toast('Could not prepare pages for printing: ' + err.message);
      return;
    }
    busy(null);
    await sleep(60);
    window.print();
  }

  // If the browser's own Print menu is used, build a quick (150 DPI) version synchronously.
  window.addEventListener('beforeprint', () => {
    const root = $('#print-root');
    if (root.childElementCount || !state.items.length) return;
    for (let p = 0; p < pageCount(); p++) {
      const page = preparePrintPage();
      page.append(renderPageCanvas(p, 150));
      root.append(page);
    }
  });
  window.addEventListener('afterprint', clearPrintRoot);

  async function exportPdf() {
    if (!requireItems()) return;
    const n = pageCount();
    const { w, h } = pageSizeMm();
    const pages = [];
    try {
      for (let p = 0; p < n; p++) {
        busy(`Rendering page ${p + 1} of ${n}…`);
        await sleep(0);
        const c = renderPageCanvas(p, state.s.dpi);
        const blob = await toBlob(c, 'image/jpeg', 0.92);
        pages.push({
          wPt: (w * 72) / 25.4, hPt: (h * 72) / 25.4, pxW: c.width, pxH: c.height,
          jpeg: new Uint8Array(await blob.arrayBuffer()),
        });
        c.width = c.height = 0;
      }
      busy('Building PDF…');
      await sleep(0);
      const name = baseName();
      download(PdfWriter.build(pages, { title: name }), name + '.pdf');
      toast(`Saved PDF with ${n} page${n > 1 ? 's' : ''}.`);
    } catch (err) {
      toast('PDF export failed: ' + err.message);
    } finally {
      busy(null);
    }
  }

  async function exportImages(type) {
    if (!requireItems()) return;
    const n = pageCount();
    const ext = type === 'image/png' ? 'png' : 'jpg';
    const name = baseName();
    try {
      for (let p = 0; p < n; p++) {
        busy(`Exporting page ${p + 1} of ${n}…`);
        await sleep(0);
        const c = renderPageCanvas(p, state.s.dpi);
        const blob = await toBlob(c, type, 0.93);
        c.width = c.height = 0;
        download(blob, n > 1 ? `${name}-page-${String(p + 1).padStart(2, '0')}.${ext}` : `${name}.${ext}`);
        if (n > 1) await sleep(250); // give the browser time between downloads
      }
      toast(n > 1 ? `Saved ${n} ${ext.toUpperCase()} files (allow multiple downloads if your browser asks).` : `Saved ${ext.toUpperCase()}.`);
    } catch (err) {
      toast('Export failed: ' + err.message);
    } finally {
      busy(null);
    }
  }

  // ---------- Top bar & keyboard ----------
  function bindTopbar() {
    $('#btn-sort').addEventListener('click', () => {
      state.items.sort((a, b) => collator.compare(a.name, b.name));
      changed({ items: true });
    });
    $('#btn-clear').addEventListener('click', clearAll);
    $('#btn-print').addEventListener('click', doPrint);
    $('#btn-pdf').addEventListener('click', exportPdf);
    $('#btn-png').addEventListener('click', () => exportImages('image/png'));
    $('#btn-jpg').addEventListener('click', () => exportImages('image/jpeg'));
    $('#pz-in').addEventListener('click', () => { state.autoFit = false; setPreviewScale(state.previewScale * 1.15); });
    $('#pz-out').addEventListener('click', () => { state.autoFit = false; setPreviewScale(state.previewScale / 1.15); });
    $('#pz-fit').addEventListener('click', fitPreview);

    document.addEventListener('keydown', (e) => {
      const mod = e.ctrlKey || e.metaKey;
      if (mod && e.key.toLowerCase() === 'p') {
        e.preventDefault();
        doPrint();
        return;
      }
      if (isTyping(e.target)) return;
      if (mod && e.key.toLowerCase() === 'a') {
        e.preventDefault();
        setSelection(state.items.map((i) => i.id), state.primary, { scroll: false });
        return;
      }
      if (e.altKey && state.sel.size) {
        const map = { ArrowUp: 'up', ArrowDown: 'down', Home: 'top', End: 'bottom' };
        if (map[e.key]) {
          e.preventDefault();
          moveSelected(map[e.key]);
          return;
        }
      }
      const idx = state.items.findIndex((i) => i.id === state.primary);
      if ((e.key === 'Delete' || e.key === 'Backspace') && state.sel.size) {
        e.preventDefault();
        removeItems([...state.sel]);
      } else if (e.key === 'Escape') {
        select(null);
      } else if ((e.key === 'ArrowDown' || e.key === 'ArrowRight') && state.items.length && e.target.tagName !== 'INPUT') {
        e.preventDefault();
        const next = state.items[Math.min(state.items.length - 1, idx + 1)];
        clickSelect(next.id, e.shiftKey ? { shiftKey: true } : null);
        scrollToItem(next.id);
      } else if ((e.key === 'ArrowUp' || e.key === 'ArrowLeft') && state.items.length && e.target.tagName !== 'INPUT') {
        e.preventDefault();
        const prev = state.items[Math.max(0, idx - 1)];
        clickSelect(prev.id, e.shiftKey ? { shiftKey: true } : null);
        scrollToItem(prev.id);
      }
    });
  }

  function fitScale() {
    const { w, h } = pageSizeMm();
    const availW = workspace.clientWidth - 80; // leaves room for a vertical scrollbar that may appear
    const availH = workspace.clientHeight - 80;
    return clamp(Math.min(availW / (w * PREVIEW_PX_PER_MM), availH / (h * PREVIEW_PX_PER_MM)), 0.3, 4);
  }

  function fitPreview() {
    state.autoFit = true;
    setPreviewScale(fitScale());
  }

  let resizeTimer;
  window.addEventListener('resize', () => {
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => (state.autoFit ? fitPreview() : rebuildPages()), 150);
  });

  // ---------- Start ----------
  buildControls();
  bindSelPanel();
  bindAdjPanel();
  bindList();
  bindFileInput();
  bindTopbar();
  changed({ items: true });
  fitPreview();

  // Handy for debugging from the console.
  window.ImagePrinter = { state, addFiles, changed, renderPageCanvas };
})();
