# ImagePrinter

Print many images or PDF pages on one sheet: a Windows app, or straight from the browser.

## Description
ImagePrinter lays out images and PDF pages on a page grid so you can print contracts, scans, photos and receipts 2, 4, 9 or more to a sheet. There are two versions with the same features: a native Windows app, and a static web app for any computer with no install, no build step and no server (open `index.html` and work offline). No uploads: your files are read on your own computer and go nowhere else.

## Download
| Version | Download |
|---|---|
| Windows 10 or 11 (x64) | [ImagePrinter-1.0-windows-x64.exe](https://github.com/hardbouw/ImagePrinter/releases/download/windows-v1.0/ImagePrinter-1.0-windows-x64.exe) (66 MB) |
| Web: Windows, Mac, Linux | [ImagePrinter-1.0.zip](https://github.com/hardbouw/ImagePrinter/releases/download/windows-v1.0/ImagePrinter-1.0.zip) (0.7 MB) |

- **Windows:** one program file with nothing to install. It is not signed, so SmartScreen may warn the first time: choose **More info**, then **Run anyway**.
- **Web:** unzip it and open `index.html` in Chrome, Edge or Firefox.

Both are also on the [latest release](https://github.com/hardbouw/ImagePrinter/releases/latest).

## Features
- **Add images and PDFs:** drag and drop onto the window, click **Add images**, or paste with Ctrl+V. Every page of a PDF is added as its own image (rendered at 200 DPI). New files are sorted by name in natural order (`page2` before `page10`). Password-protected PDFs are not supported.
- **Layout presets:** 1 per page, 1 landscape, 2 stacked, 2 side by side, 4, 4 landscape, 6, 8, 9, 12 and 16 per page, and **All on 1 page**, or set columns and rows yourself.
- **Page setup:** A4, A3, A5, US Letter and US Legal; portrait or landscape; margin and gap; **Fit** (whole image) or **Fill** (crop to the cell); auto-rotate; and a zoom for all images.
- **Arrange:** select one image, Ctrl-click to add or remove, Shift-click for a range, or select all. Move the selection to a position, to the first or last place, or step it up and down (Alt+arrow keys); reverse or sort the list; drag in the list to reorder.
- **Per-image control:** Ctrl+scroll on the page to zoom, drag to move, double-click to reset; rotate, set the number of copies (or fill a whole page with copies), or copy one image's zoom and position to every image.
- **Adjust:** brightness, contrast, saturation, sharpness, **Whiten paper** (removes shadows, uneven lighting and colour casts from photographed documents) and **Trim white borders**. **Auto** tunes each selected image on its own. Images adjusted together form a group you can select again from a chip above the list.
- **Remembers your work:** page settings and per-image adjustments are kept on your computer (in the browser's local storage, or in `%APPDATA%\ImagePrinter` for the Windows app) and restored when you add the same file again.
- **Output:** **Print** (Ctrl+P), **PDF** (all pages in one file), **PNG** or **JPG** (one file per page). **Quality** sets the resolution; 300 DPI is good for print.
- **Print options:** black and white, *Enhance scans* for crisper text, cut lines, file names under images and page numbers.

### Only in the Windows app
- **Prints straight to the printer:** choose the printer, pages and copies in the app. It sends the exact paper size, tells you which edges the printer can't reach and can shrink the page to fit. The driver's own window (tray, two-sided, colour) is one click away.
- **Sharp PDFs:** PDF pages are drawn again at the print resolution instead of being enlarged from 200 DPI.
- **More ways in:** drop a whole folder, or drop files on the program's icon. Every page of a TIFF is added.
- **Dark mode** follows Windows.
- **HEIC, AVIF and WebP** pictures need Microsoft's free extensions from the Microsoft Store (HEIF Image Extensions, AV1 Video Extension, WebP Image Extensions; HEIC also needs HEVC Video Extensions, which can cost a little). Many PCs already have them, and the app says which one is missing.

### Printing tips (web version)
The page size is sent to the printer automatically. If the browser's print dialog shows margins, choose **Margins: None** and **Scale: 100%** so the printout matches the preview.

## Screenshots
![Four photos on one A4 page with the 4 landscape preset](docs/screenshots/01-layout.png)

![A receipt photo and a 3-page PDF laid out 2 side by side, with the receipt selected and the Adjust panel open](docs/screenshots/02-adjust.png)

The Windows app, with a photographed receipt made white:

![The Windows app with three pictures and a whitened receipt on one A4 page](docs/screenshots/03-windows.png)

## Project structure
```
ImagePrinter/
├── index.html        # layout and controls
├── styles.css        # styling and print rules
├── app.js            # layout engine, preview, interaction and export
├── adjust.js         # image adjustments, paper whitening, border detection and Auto
├── pdfwriter.js      # small built-in PDF writer for exports
├── lib/              # bundled Mozilla pdf.js (Apache-2.0) with its licence files
├── tools/
│   └── build-pdfjs.sh  # rebuilds or upgrades the bundled pdf.js
├── windows/          # the Windows app
│   ├── Core/         # layout, adjustments, page drawing and PDF writer (no Windows code)
│   ├── App/          # the WPF window, printing, picture and PDF reading, About page
│   ├── Tests/        # unit tests, compared with what the web version really produces
│   ├── tools/        # record the web version's results, make the icon
│   ├── licenses/     # PDFium's licences
│   ├── fetch-pdfium.sh  # downloads the pinned PDFium and checks it
│   └── build.sh      # tests and builds the .exe
├── about-page.json   # the Windows app's About page: changelog and licences
├── releases/         # the web app as a zip, the Windows app as an .exe
└── docs/screenshots/ # README images
```

## Tech stack
Web:
- Plain HTML, CSS and JavaScript (no framework, no build step)
- [pdf.js](https://mozilla.github.io/pdf.js/) 6.5.438 for reading PDFs, bundled as classic scripts with its JBIG2 and JPEG 2000 decoders so it also works from `file://`
- Canvas 2D for layout, adjustments and export

Windows:
- C# and WPF on .NET 10, built as one self-contained file
- [PDFium](https://pdfium.googlesource.com/pdfium/) (chromium/8138, from [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries)) for reading PDFs; Windows' own decoders for pictures
- The layout, adjustments and PDF writer are ported from the web version and tested against its real output

## Build & run locally
### Web
Requires a current Chrome, Edge or Firefox.

Open `index.html` directly (double-click works), or serve the folder:

```bash
python3 -m http.server 8791
```

Then open <http://localhost:8791>.

To rebuild or upgrade the bundled pdf.js (needs Node.js, npm and network access):

```bash
tools/build-pdfjs.sh 6.5.438   <!-- UNVERIFIED -->
```

### Windows
Builds on a Mac or Linux computer with Docker. This runs the tests and writes `releases/windows/ImagePrinter-1.0-windows-x64.exe`:

```bash
windows/build.sh
```

`windows/build.sh --test` runs only the tests.

## Deployment notes
The web version is a static app. To host it, copy the folder to any static web host; there is no server code.

## About
ImagePrinter is a free app by Hardus Bouwer.

- **Support my work:** a small gift keeps these apps free. Pay any amount with PayShap (ShapID `0723755590@fnb`), or e-mail for bank details.
- **Get in touch:** [apps@hbit.co.za](mailto:apps@hbit.co.za) · [hbit.co.za](https://hbit.co.za). Questions, ideas or a bug? No sign-up, it goes straight to me.
- **Built with Claude:** designed and directed by Hardus Bouwer; the code was written with Claude Code by Anthropic.
- **More apps:** Free: [Disk Scout](https://github.com/hardbouw/diskscout), [DroidDeck](https://github.com/hardbouw/droiddeck), [Photo Measure](https://github.com/hardbouw/photo-measure), [ImagePrinter](https://github.com/hardbouw/ImagePrinter), [PhotoMark](https://github.com/hardbouw/photomark), [ReaderDeck](https://github.com/hardbouw/readerdeck), [Sonoff Dashboard](https://github.com/hardbouw/sonoff-dashboard), [ScanDeck](https://github.com/hardbouw/scandeck), [CodeDeck](https://github.com/hardbouw/codedeck), [SpeedDeck](https://github.com/hardbouw/speeddeck), [Keyboard Cleaner](https://github.com/hardbouw/keyboard-cleaner), WatchDesk, YoutubeDeck. For businesses: ServiceDeck, Toolify, MailDeck.
- **Need a custom app?** [E-mail me](mailto:apps@hbit.co.za?subject=I%20need%20a%20custom%20app).

## Licence
[MIT](LICENSE). The bundled pdf.js and its image decoders in `lib/` keep their own licences (see the licence files there). The Windows app contains PDFium (BSD 3-Clause and Apache-2.0), pdfium-binaries (MIT) and the code inside PDFium, whose licences are in [`windows/licenses/`](windows/licenses/), and the .NET runtime and WPF (MIT). They can also be read in the app under **About**.

## Author
Hardus Bouwer ([hardbouw](https://github.com/hardbouw)).
