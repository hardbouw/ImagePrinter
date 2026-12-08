# ImagePrinter

Print many images or PDF pages per page: contracts, scans, photos, receipts. A single static web app
with no install, no build step and no internet needed. Images never leave your computer.

## Run

Open `index.html` in Chrome, Edge or Firefox (double-click works), or serve the folder:

```bash
python3 -m http.server 8791
```

## Use

1. **Add images or PDFs:** drag & drop onto the window, click **Add images**, or paste with Ctrl+V.
   Every page of a PDF is added as its own image (rendered at 200 DPI), so a 2-page contract
   prints 2-up with the **2 side by side** preset. New files are sorted by name in natural
   order (`page2` before `page10`). Password-protected PDFs are not supported.
2. **Pick a layout preset** (1, 2, 4, 6, 8, 9, 12, 16 per page, or **All on 1 page**, which
   picks the best grid automatically), or set columns/rows yourself.
3. Adjust paper (A4/A3/A5/Letter/Legal), orientation, margin, gap, **Fit** (whole image) or
   **Fill** (crop to cell), auto-rotate and the **zoom** for all images.
4. **Select images:** click one on the page or in the list. **Ctrl-click** adds/removes,
   **Shift-click** selects a range, **All** / Ctrl+A selects everything. The panel then acts on
   every selected image:
   - **Position / Move:** type a position and press Enter, or use First / ↑ / ↓ / Last
     (Alt+↑ / Alt+↓ / Alt+Home / Alt+End). **Reverse** flips the whole list. You can also drag in
     the list; dragging a selected image moves the whole selection.
   - **Ctrl + scroll** on the page (or trackpad pinch) to zoom, **drag** to move, **double-click** to reset;
     rotate, set **copies**, **Fill page**, or **Apply to all**.
5. **Adjust** the selected images: brightness, contrast, saturation, sharpness,
   **Whiten paper** (removes shadows, uneven lighting and colour casts from photographed documents)
   and **Trim white borders**. **✦ Auto** tunes each selected image individually (documents get
   whiter paper and darker text; photos a mild levels stretch). Double-click a slider to reset it.
   - Images adjusted together become a **group** (coloured chip above the list). Click the chip
     to select the group again; ✕ ungroups but keeps each image's settings.
   - Settings are **saved per image** (by file name and size) and restored when you add the same
     file again.
6. Output: **Print** (Ctrl+P), **PDF** (all pages in one file), **PNG** or **JPG** (one file per page).
   **Quality** sets the resolution (300 DPI is good for print).

Options: black & white, *Enhance scans* (grayscale + contrast for crisper text on contracts),
cut lines, file names under images, page numbers. Settings are remembered between visits.

## Printing tips

The page size is sent to the printer automatically. If the browser dialog shows margins,
choose **Margins: None** and **Scale: 100%** so the printout matches the preview exactly.

## Files

- `index.html`: layout and controls
- `styles.css`: styling and print rules
- `app.js`: layout engine, preview, interaction and export
- `adjust.js`: image adjustments, paper whitening, border detection and Auto
- `pdfwriter.js`: small built-in PDF writer for exports
- `lib/`: Mozilla pdf.js 6.5.438 (Apache-2.0), used to read PDF files. It is bundled as
  classic scripts with its pure-JS JBIG2/JPEG 2000 decoders, so PDFs also open when
  `index.html` is opened directly. Rebuild or upgrade it with `tools/build-pdfjs.sh [version]`.
