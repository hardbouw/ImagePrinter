/*
 * Minimal dependency-free PDF writer.
 * Each page is a single full-page JPEG image (DCTDecode), which keeps the
 * output identical to the on-screen preview and the PNG/JPG exports.
 */
(function (global) {
  'use strict';

  function num(n) {
    return (Math.round(n * 1000) / 1000).toString();
  }

  /**
   * @param {Array<{wPt:number,hPt:number,pxW:number,pxH:number,jpeg:Uint8Array}>} pages
   * @param {{title?:string}} [meta]
   * @returns {Blob}
   */
  function build(pages, meta) {
    const enc = new TextEncoder();
    const parts = [];
    const offsets = [];
    let offset = 0;

    const push = (data) => {
      const bytes = typeof data === 'string' ? enc.encode(data) : data;
      parts.push(bytes);
      offset += bytes.length;
    };
    const obj = (id, chunks) => {
      offsets[id] = offset;
      push(id + ' 0 obj\n');
      chunks.forEach(push);
      push('\nendobj\n');
    };

    // Header (the binary comment marks the file as binary for transfer tools).
    push('%PDF-1.4\n');
    push(new Uint8Array([0x25, 0xe2, 0xe3, 0xcf, 0xd3, 0x0a]));

    // Object layout: 1 catalog, 2 page tree, 3 info, then 3 objects per page.
    const firstPageObj = 4;
    const kids = pages.map((_, i) => (firstPageObj + i * 3) + ' 0 R').join(' ');

    obj(1, ['<< /Type /Catalog /Pages 2 0 R >>']);
    obj(2, ['<< /Type /Pages /Kids [' + kids + '] /Count ' + pages.length + ' >>']);
    const title = ((meta && meta.title) || 'ImagePrinter').replace(/[\\()]/g, '\\$&').replace(/[^\x20-\x7e]/g, '');
    obj(3, ['<< /Producer (ImagePrinter) /Title (' + title + ') >>']);

    pages.forEach((p, i) => {
      const pageId = firstPageObj + i * 3;
      const contentId = pageId + 1;
      const imageId = pageId + 2;
      const w = num(p.wPt);
      const h = num(p.hPt);
      obj(pageId, [
        '<< /Type /Page /Parent 2 0 R /MediaBox [0 0 ' + w + ' ' + h + ']' +
        ' /Resources << /XObject << /Im0 ' + imageId + ' 0 R >> >>' +
        ' /Contents ' + contentId + ' 0 R >>'
      ]);
      const content = 'q ' + w + ' 0 0 ' + h + ' 0 0 cm /Im0 Do Q';
      obj(contentId, ['<< /Length ' + content.length + ' >>\nstream\n' + content + '\nendstream']);
      obj(imageId, [
        '<< /Type /XObject /Subtype /Image /Width ' + p.pxW + ' /Height ' + p.pxH +
        ' /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length ' + p.jpeg.length + ' >>\nstream\n',
        p.jpeg,
        '\nendstream'
      ]);
    });

    const total = firstPageObj + pages.length * 3; // object count incl. free object 0
    const xrefStart = offset;
    let xref = 'xref\n0 ' + total + '\n0000000000 65535 f \n';
    for (let id = 1; id < total; id++) {
      xref += String(offsets[id]).padStart(10, '0') + ' 00000 n \n';
    }
    push(xref);
    push('trailer\n<< /Size ' + total + ' /Root 1 0 R /Info 3 0 R >>\nstartxref\n' + xrefStart + '\n%%EOF\n');

    return new Blob(parts, { type: 'application/pdf' });
  }

  global.PdfWriter = { build };
})(window);
