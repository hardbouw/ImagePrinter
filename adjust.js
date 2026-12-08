/*
 * Image analysis and adjustments: brightness, contrast, saturation, sharpness,
 * colour-cast removal, white-border detection and "Auto" values.
 * Pure canvas/pixel code, no dependencies.
 */
(function (global) {
  'use strict';

  const clamp = (v, a, b) => Math.min(b, Math.max(a, v));

  const DEFAULT_ADJ = Object.freeze({
    brightness: 0,   // -100..100
    contrast: 0,     // -100..100
    saturation: 0,   // -100 (grey) .. 100
    sharpness: 0,    // 0..100
    colorFix: false, // neutralise colour cast / whiten paper
    trim: false,     // crop away plain borders
  });

  const hasPixelChanges = (a) => !!(a.brightness || a.contrast || a.saturation || a.sharpness || a.colorFix);
  const pixelKey = (a) => [a.brightness, a.contrast, a.saturation, a.sharpness, a.colorFix ? 1 : 0].join(',');
  const isDefault = (a) => !hasPixelChanges(a) && !a.trim;

  function percentile(hist, total, p) {
    const target = total * p;
    let acc = 0;
    for (let i = 0; i < 256; i++) {
      acc += hist[i];
      if (acc >= target) return i;
    }
    return 255;
  }

  function sizeOf(src) {
    return { w: src.naturalWidth || src.width, h: src.naturalHeight || src.height };
  }

  /** Finds the bounding box of the content that differs from the border colour. Returns fractions or null. */
  function findCrop(d, w, h) {
    const rs = [], gs = [], bs = [];
    const take = (x, y) => { const i = (y * w + x) * 4; rs.push(d[i]); gs.push(d[i + 1]); bs.push(d[i + 2]); };
    const stepX = Math.max(1, Math.floor(w / 200)), stepY = Math.max(1, Math.floor(h / 200));
    for (let x = 0; x < w; x += stepX) { take(x, 0); take(x, h - 1); }
    for (let y = 0; y < h; y += stepY) { take(0, y); take(w - 1, y); }
    const median = (a) => a.sort((p, q) => p - q)[a.length >> 1];
    const br = median(rs), bg = median(gs), bb = median(bs);

    const THRESHOLD = 48;
    const rows = new Uint32Array(h), cols = new Uint32Array(w);
    for (let y = 0; y < h; y++) {
      let i = y * w * 4;
      for (let x = 0; x < w; x++, i += 4) {
        const diff = Math.max(Math.abs(d[i] - br), Math.abs(d[i + 1] - bg), Math.abs(d[i + 2] - bb));
        if (diff > THRESHOLD) { rows[y]++; cols[x]++; }
      }
    }
    // Ignore dust and specks: a row/column needs a minimum amount of content.
    const minRow = Math.max(3, Math.round(w * 0.006));
    const minCol = Math.max(3, Math.round(h * 0.006));
    let top = 0, bottom = h - 1, left = 0, right = w - 1;
    while (top < h && rows[top] < minRow) top++;
    while (bottom > top && rows[bottom] < minRow) bottom--;
    while (left < w && cols[left] < minCol) left++;
    while (right > left && cols[right] < minCol) right--;
    if (top >= bottom || left >= right) return null;

    const pad = Math.round(Math.max(w, h) * 0.015);
    const x0 = Math.max(0, left - pad), y0 = Math.max(0, top - pad);
    const x1 = Math.min(w, right + 1 + pad), y1 = Math.min(h, bottom + 1 + pad);
    const cw = (x1 - x0) / w, ch = (y1 - y0) / h;
    if (cw > 0.97 && ch > 0.97) return null; // nothing worth trimming
    return { x: x0 / w, y: y0 / h, w: cw, h: ch };
  }

  function makeCanvas(w, h) {
    const c = document.createElement('canvas');
    c.width = w;
    c.height = h;
    return c;
  }

  /** Separable max filter on the RGB channels of a small RGBA grid. */
  function maxFilter(d, w, h, r) {
    const tmp = new Uint8ClampedArray(d.length);
    for (let y = 0; y < h; y++) {
      for (let x = 0; x < w; x++) {
        for (let c = 0; c < 3; c++) {
          let m = 0;
          for (let k = Math.max(0, x - r); k <= Math.min(w - 1, x + r); k++) m = Math.max(m, d[(y * w + k) * 4 + c]);
          tmp[(y * w + x) * 4 + c] = m;
        }
      }
    }
    for (let y = 0; y < h; y++) {
      for (let x = 0; x < w; x++) {
        for (let c = 0; c < 3; c++) {
          let m = 0;
          for (let k = Math.max(0, y - r); k <= Math.min(h - 1, y + r); k++) m = Math.max(m, tmp[(k * w + x) * 4 + c]);
          d[(y * w + x) * 4 + c] = m;
        }
        d[(y * w + x) * 4 + 3] = 255;
      }
    }
  }

  /**
   * Estimates the paper colour at every pixel (lighting, shadows, colour cast) by taking a coarse
   * grid of the image, removing the text with a max filter and smoothing it. Returns full-size RGBA.
   */
  function backgroundMap(src, w, h) {
    const cell = Math.max(2, Math.round(Math.max(w, h) / 160));
    const gw = Math.max(1, Math.round(w / cell)), gh = Math.max(1, Math.round(h / cell));
    const small = makeCanvas(gw, gh);
    const sctx = small.getContext('2d', { willReadFrequently: true });
    sctx.imageSmoothingQuality = 'high';
    sctx.drawImage(src, 0, 0, gw, gh);
    const img = sctx.getImageData(0, 0, gw, gh);
    const r = Math.max(2, Math.round(Math.max(gw, gh) / 40));
    maxFilter(img.data, gw, gh, r);
    const smooth = boxBlur(img.data, gw, gh, r);
    for (let i = 0; i < smooth.length; i += 4) smooth[i + 3] = 255;
    sctx.putImageData(new ImageData(smooth, gw, gh), 0, 0);
    const big = makeCanvas(w, h);
    const bctx = big.getContext('2d', { willReadFrequently: true });
    bctx.imageSmoothingQuality = 'high';
    bctx.drawImage(small, 0, 0, w, h);
    return bctx.getImageData(0, 0, w, h).data;
  }

  /** Divides out the paper colour so the paper becomes white and the shading disappears. In place. */
  function whitenPaper(d, bg) {
    for (let i = 0; i < d.length; i += 4) {
      d[i] = (d[i] * 255) / Math.max(bg[i], 24);
      d[i + 1] = (d[i + 1] * 255) / Math.max(bg[i + 1], 24);
      d[i + 2] = (d[i + 2] * 255) / Math.max(bg[i + 2], 24);
    }
  }

  function lumHistogram(d, w, h) {
    const step = Math.max(1, Math.floor(Math.sqrt((w * h) / 300000)));
    const hist = new Uint32Array(256);
    let n = 0;
    for (let y = 0; y < h; y += step) {
      for (let x = 0; x < w; x += step) {
        const i = (y * w + x) * 4;
        if (d[i + 3] < 10) continue;
        hist[(0.299 * d[i] + 0.587 * d[i + 1] + 0.114 * d[i + 2]) | 0]++;
        n++;
      }
    }
    return { hist, n: Math.max(1, n) };
  }

  /** Analyses a (preview-sized) canvas once at load time. */
  function analyze(canvas) {
    const w = canvas.width, h = canvas.height;
    const d = canvas.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, w, h).data;
    const raw = lumHistogram(d, w, h);
    const norm = new Uint8ClampedArray(d);
    whitenPaper(norm, backgroundMap(canvas, w, h));
    const nh = lumHistogram(norm, w, h);
    // Looks like a document if most of it is near-white once the paper is whitened.
    let bright = 0;
    for (let v = 200; v < 256; v++) bright += nh.hist[v];
    return {
      crop: findCrop(d, w, h),
      docLike: bright / nh.n > 0.55,
      raw: { lo: percentile(raw.hist, raw.n, 0.005), hi: percentile(raw.hist, raw.n, 0.995) },
      norm: { lo: percentile(nh.hist, nh.n, 0.005), hi: percentile(nh.hist, nh.n, 0.6) },
    };
  }

  // brightness/contrast sliders ↔ linear mapping out = (in - 128) * C + 128 + B
  const toSliders = (C, B) => ({
    brightness: clamp(Math.round(B / 1.5), -100, 100),
    contrast: clamp(Math.round((C - 1) * 50), -100, 100),
  });

  /** Suggested settings for one image. Documents: whiten paper + gentle stretch; photos: mild levels. */
  function autoValues(stats) {
    if (!stats || !stats.norm) return { ...DEFAULT_ADJ };
    if (stats.docLike) {
      const { lo, hi } = stats.norm; // hi = typical paper after whitening, lo = darkest text
      const C = clamp(245 / Math.max(40, hi - lo), 1, 1.8);
      const B = 255 - (hi - 128) * C - 128; // keep the paper white; text darkens from there
      return { ...toSliders(C, B), saturation: 0, sharpness: 30, colorFix: true };
    }
    const { lo, hi } = stats.raw;
    const C = clamp(250 / Math.max(40, hi - lo), 1, 1.5);
    // Centre the stretch between the black and white points (matters when C is capped).
    const B = ((3 - (lo - 128) * C - 128) + (252 - (hi - 128) * C - 128)) / 2;
    return { ...toSliders(C, B), saturation: 10, sharpness: 20, colorFix: false };
  }

  function boxBlur(src, w, h, r) {
    const tmp = new Uint8ClampedArray(src.length);
    const out = new Uint8ClampedArray(src.length);
    const win = 2 * r + 1;
    for (let y = 0; y < h; y++) {
      const row = y * w;
      for (let c = 0; c < 3; c++) {
        let sum = 0;
        for (let k = -r; k <= r; k++) sum += src[(row + clamp(k, 0, w - 1)) * 4 + c];
        for (let x = 0; x < w; x++) {
          tmp[(row + x) * 4 + c] = sum / win;
          sum += src[(row + Math.min(w - 1, x + r + 1)) * 4 + c] - src[(row + Math.max(0, x - r)) * 4 + c];
        }
      }
    }
    for (let x = 0; x < w; x++) {
      for (let c = 0; c < 3; c++) {
        let sum = 0;
        for (let k = -r; k <= r; k++) sum += tmp[(clamp(k, 0, h - 1) * w + x) * 4 + c];
        for (let y = 0; y < h; y++) {
          out[(y * w + x) * 4 + c] = sum / win;
          sum += tmp[(Math.min(h - 1, y + r + 1) * w + x) * 4 + c] - tmp[(Math.max(0, y - r) * w + x) * 4 + c];
        }
      }
    }
    return out;
  }

  /**
   * Returns a new canvas with the adjustments applied.
   * scale = how many source pixels correspond to one preview pixel (keeps sharpening consistent).
   */
  function process(src, adj, stats, scale = 1) {
    const { w, h } = sizeOf(src);
    const out = document.createElement('canvas');
    out.width = w;
    out.height = h;
    const ctx = out.getContext('2d', { willReadFrequently: true });
    ctx.drawImage(src, 0, 0);
    const img = ctx.getImageData(0, 0, w, h);
    const d = img.data;

    if (adj.colorFix) whitenPaper(d, backgroundMap(src, w, h));
    const C = adj.contrast >= 0 ? 1 + adj.contrast / 50 : 1 + adj.contrast / 100;
    const B = adj.brightness * 1.5;
    const lut = new Uint8ClampedArray(256);
    for (let v = 0; v < 256; v++) lut[v] = (v - 128) * C + 128 + B;
    const lr = lut, lg = lut, lb = lut;
    const S = 1 + adj.saturation / 100;
    const len = d.length;
    if (S !== 1) {
      for (let i = 0; i < len; i += 4) {
        const r = lr[d[i]], gg = lg[d[i + 1]], b = lb[d[i + 2]];
        const y = 0.299 * r + 0.587 * gg + 0.114 * b;
        d[i] = y + (r - y) * S;
        d[i + 1] = y + (gg - y) * S;
        d[i + 2] = y + (b - y) * S;
      }
    } else {
      for (let i = 0; i < len; i += 4) {
        d[i] = lr[d[i]];
        d[i + 1] = lg[d[i + 1]];
        d[i + 2] = lb[d[i + 2]];
      }
    }

    if (adj.sharpness > 0) {
      const amount = (adj.sharpness / 100) * 1.5;
      const blur = boxBlur(d, w, h, Math.max(1, Math.round(scale)));
      for (let i = 0; i < len; i += 4) {
        d[i] = d[i] + amount * (d[i] - blur[i]);
        d[i + 1] = d[i + 1] + amount * (d[i + 1] - blur[i + 1]);
        d[i + 2] = d[i + 2] + amount * (d[i + 2] - blur[i + 2]);
      }
    }
    ctx.putImageData(img, 0, 0);
    return out;
  }

  global.Adjust = { DEFAULT_ADJ, analyze, autoValues, process, hasPixelChanges, pixelKey, isDefault };
})(window);
