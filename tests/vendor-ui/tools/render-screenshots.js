// Draws the layout that `measure-layout.py` estimated, as a PNG, with resvg.
//
// Usage (both tools must agree on one file, and the estimator must emit a JSON array):
//   npm i --no-save @resvg/resvg-js
//   python3 tests/vendor-ui/tools/measure-layout.py --json > /tmp/layouts.json
//   LAYOUTS_JSON=/tmp/layouts.json SHOT_DIR=/tmp/shots \
//     node tests/vendor-ui/tools/render-screenshots.js
//
// This is an illustration of estimated geometry, NOT a browser screenshot, and the two
// variants it writes are the same layout with/without annotations (not before/after).
// resvg is not a project dependency.
const { Resvg } = require(process.env.RESVG_PATH || '@resvg/resvg-js');
const fs = require('fs');
const path = require('path');
const os = require('os');

// Real Persian text needs the project font. point resvg at the instantiated TTFs
// (convert with fontTools: Vazirmatn-Variable.woff2 -> Vazirmatn-<Weight>.ttf).
const FONT_DIR = process.env.FONT_DIR || os.tmpdir();
function fontFiles() {
  const names = ['Regular', 'Medium', 'SemiBold', 'Bold'];
  const found = [];
  for (const name of names) {
    for (const ext of ['.ttf', '.otf']) {
      const candidate = path.join(FONT_DIR, `Vazirmatn-${name}${ext}`);
      if (fs.existsSync(candidate)) { found.push(candidate); break; }
    }
  }
  return found;
}
const LOADED_FONTS = fontFiles();
function resvgOptions(svg) {
  const opts = { fitTo: { mode: 'original' } };
  if (LOADED_FONTS.length) {
    opts.font = { fontFiles: LOADED_FONTS, loadSystemFonts: false, defaultFontFamily: 'Vazirmatn' };
  }
  return opts;
}
const OUT = process.env.SHOT_DIR || os.tmpdir();

const FONT = LOADED_FONTS.length ? 'Vazirmatn' : "Tahoma, 'DejaVu Sans', sans-serif";

// Real advance widths, so text is wrapped at the same place the browser would wrap it.
// (Generated from the font with fontTools; see the tool header.)
const WIDTHS = (() => {
  try { return JSON.parse(fs.readFileSync(process.env.GLYPH_WIDTHS || path.join(os.tmpdir(), 'vazirmatn-widths.json'), 'utf8')); }
  catch { return null; }
})();

function measure(text, size) {
  if (!WIDTHS) return text.length * size * 0.52;      // crude fallback
  let units = 0;
  for (const ch of text) {
    units += WIDTHS.widths[String(ch.codePointAt(0))] ?? WIDTHS.widths['*'];
  }
  return units * size;
}

// Greedy wrap into at most `maxLines`; returns the lines. Single over-long words are kept.
function wrap(text, size, maxWidth, maxLines = 2) {
  if (measure(text, size) <= maxWidth) return [text];
  const words = text.split(' ');
  const lines = [];
  let current = '';
  for (const word of words) {
    const candidate = current ? current + ' ' + word : word;
    if (measure(candidate, size) <= maxWidth || !current) current = candidate;
    else { lines.push(current); current = word; if (lines.length === maxLines) break; }
  }
  if (current && lines.length < maxLines) lines.push(current);
  return lines;
}
const C = { ink:'#1c2b3a', ink2:'#3d5168', muted:'#62748a', line:'#dce4ed', soft:'#e8eef4',
  navy:'#172b45', navySoft:'#243c5a', brand:'#138a83', brandSolid:'#12766f', brandWash:'#e8f5f3',
  surface:'#ffffff', surface2:'#f7f9fc', surface3:'#f1f5f9', bg:'#f3f6fa',
  success:'#16845b', successInk:'#0f6544', successWash:'#eaf7f0', successLine:'#bfe6d2',
  warn:'#b7791f', warnInk:'#8a5a12', warnWash:'#fff6e5', warnLine:'#f0dcb4',
  danger:'#c44545', dangerInk:'#a23535', dangerWash:'#fdeeee', dangerLine:'#f2c9c9',
  info:'#2f6f9f', infoWash:'#eef5fb', infoLine:'#c9dff0' };

const esc = s => String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
function text(x,y,s,{size=13.5,fill=C.ink,anchor='start',weight=400}={}) {
  // Persian text is anchored at its right edge (RTL start).
  return `<text x="${x}" y="${y}" font-family="${FONT}" font-size="${size}" fill="${fill}" text-anchor="${anchor===('start')?'end':anchor}" font-weight="${weight}" direction="rtl">${esc(s)}</text>`;
}
// Wrapped RTL text anchored at `x` (its right edge). Returns the height the block used,
// so callers can grow the surrounding box instead of cropping the text.
function textBlock(g, x, y, value, { size = 13, fill = C.ink, weight = 400, width, maxLines = 2, lineHeight = 1.7 } = {}) {
  if (!width) return 0;
  const lines = wrap(value, size, width, maxLines);
  lines.forEach((line, i) => {
    const yy = y + i * size * lineHeight;
    g.push(`<text x="${x}" y="${yy}" font-family="${FONT}" font-size="${size}" fill="${fill}" text-anchor="end" font-weight="${weight}" direction="rtl">${esc(line)}</text>`);
  });
  return lines.length * size * lineHeight;
}

function ltr(x,y,s,{size=13,fill=C.ink,anchor='start'}={}) {
  return `<text x="${x}" y="${y}" font-family="${FONT}" font-size="${size}" fill="${fill}" text-anchor="${anchor}" direction="ltr">${esc(s)}</text>`;
}
function rect(x,y,w,h,{fill='#fff',stroke=C.line,r=14,sw=1}={}) {
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${r}" fill="${fill}" stroke="${stroke}" stroke-width="${sw}"/>`;
}
function pill(x,y,w,h,label,{bg='#f1f5f9',fg='#3d5168',stroke='none'}={}) {
  // Badge = dot + text, matching .status-badge::before.
  const dotR = 2.6;
  const dotX = x + w - 11;
  return rect(x,y,w,h,{fill:bg,stroke,r:h/2}) +
    `<circle cx="${dotX}" cy="${y+h/2}" r="${dotR}" fill="${fg}"/>` +
    text(dotX - 8, y+h/2+3.5, label, {size:10.5,fill:fg,anchor:'end',weight:600});
}

const BADGES = { unchecked:'بررسی نشده', success:'موفق', checking:'در حال بررسی', failed:'ناموفق', action:'نیازمند اقدام' };

function render(layout, opts) {
  const W = layout.viewport, pad = layout.card_padding;
  const shellW = layout.shell_width;
  const sx = (W - shellW) / 2;           // shell left edge
  const colW = layout.column_width, gap = layout.column_gap;
  let y = 24;
  const g = [];
  g.push(`<rect width="${W}" height="100%" fill="${C.bg}"/>`);

  // ---- header card
  // Header: type scale and badge shrink at <=620px, and the card grows if the title wraps.
  const narrow = layout.viewport <= 620;
  const badgeSize = narrow ? 44 : 52;
  const h1Size = narrow ? 19 : Math.min(25, Math.max(20, layout.viewport * 0.024));
  const introSize = narrow ? 12.5 : 13.5;
  const textW = shellW - 2 * pad - badgeSize - 18;
  const h1Lines = wrap('راه‌اندازی دیتابیس Vendor', h1Size, textW, 2).length;
  const introLines = wrap('راهنمای اتصال، بررسی و آماده‌سازی دیتابیس Vendor', introSize, textW, 2).length;
  const headH = 24 + 16 + h1Lines * h1Size * 1.4 + introLines * introSize * 1.75 + 18;
  g.push(rect(sx, y, shellW, headH, {r:18}));
  g.push(`<rect x="${sx + shellW - 3}" y="${y}" width="3" height="${headH}" fill="${C.brand}"/>`);
  const bx = sx + shellW - pad - badgeSize;
  const by = y + (headH - badgeSize) / 2;
  g.push(rect(bx, by, badgeSize, badgeSize, {fill: C.navy, stroke: 'none', r: narrow ? 12 : 14}));
  g.push(text(bx + badgeSize/2, by + badgeSize/2 + 8, 'V',
    { size: narrow ? 19 : 23, fill: '#ffffff', anchor: 'middle', weight: 600 }));
  const tx = bx - 18;
  g.push(text(tx, y + 26, 'FARANOU · VENDOR', { size: 11, fill: '#0d6660', weight: 600 }));
  let hy = y + 26 + 4 + h1Size * 1.05;
  wrap('راه‌اندازی دیتابیس Vendor', h1Size, textW, 2).forEach((line, i) => {
    g.push(text(tx, hy + i * h1Size * 1.4, line, { size: h1Size, weight: 700, fill: C.navy }));
  });
  hy += (h1Lines - 1) * h1Size * 1.4 + introSize * 1.5;
  wrap('راهنمای اتصال، بررسی و آماده‌سازی دیتابیس Vendor', introSize, textW, 2).forEach((line, i) => {
    g.push(text(tx, hy + i * introSize * 1.75, line, { size: introSize, fill: C.muted, weight: 400 }));
  });
  y += headH + 16;

  // ---- status card
  const stCols = layout.status_columns, stGap = 10;
  const stW = (shellW - 2*pad - (stCols-1)*stGap) / stCols;
  const rows = Math.ceil(6/stCols);
  const stCardH = pad*2 + 24 + 14 + rows*50 + (rows-1)*10;
  g.push(rect(sx, y, shellW, stCardH));
  g.push(text(sx + shellW - pad, y + pad + 17, 'وضعیت راه‌اندازی', {size:17,weight:600,fill:C.navy}));
  const labels = ['ارتباط با SQL Server','اعتبارسنجی دسترسی','وضعیت دیتابیس','ساختار و Migration','حساب Runtime','ذخیره اتصال'];
  labels.forEach((l,i) => {
    const r = Math.floor(i/stCols), c = i%stCols;
    const x = sx + pad + c*(stW+stGap);
    const iy = y + pad + 24 + 14 + r*(50+10);
    const st = opts.status[i];
    const surf = st === 'success' ? { fill: C.successWash, stroke: C.successLine }
      : st === 'failed' ? { fill: C.dangerWash, stroke: C.dangerLine }
      : st === 'checking' ? { fill: C.warnWash, stroke: C.warnLine }
      : st === 'action' ? { fill: C.infoWash, stroke: C.infoLine }
      : { fill: C.surface2, stroke: C.soft };
    g.push(rect(x, iy, stW, 50, {...surf, r:12, sw:1}));
    const labelColor = st === 'success' ? C.successInk : st === 'failed' ? C.dangerInk
      : st === 'checking' ? C.warnInk : st === 'action' ? C.info : C.ink2;
    const labelW = stW - 14 - 76 - 12;   // right padding + badge width + gap
    textBlock(g, x + stW - 14, iy + 30, l,
      { size: 13, weight: 500, fill: labelColor, width: labelW, maxLines: 2, lineHeight: 1.5 });
    const badge = opts.status[i];
    const bw = 76;
    const skin = badge === 'success' ? { bg: C.surface, fg: C.success, stroke: C.successLine }
      : badge === 'failed' ? { bg: C.surface, fg: C.danger, stroke: C.dangerLine }
      : badge === 'checking' ? { bg: C.surface, fg: C.warn, stroke: C.warnLine }
      : { bg: C.surface3, fg: C.ink2, stroke: 'none' };
    g.push(pill(x + 12, iy + 13, bw, 22, BADGES[badge], skin));
  });
  y += stCardH + 16;

  // ---- guide (collapsed)
  const guideH = 46;
  g.push(rect(sx, y, shellW, guideH));
  g.push(text(sx + shellW - pad, y + 30, 'قبل از اتصال — راهنما', {size:17,weight:600,fill:C.navy}));
  g.push(`<path d="M ${sx + pad + 4} ${y + 20} l -4 5 l 4 5" fill="none" stroke="${C.brand}" stroke-width="2"/>`);
  y += guideH + 16;

  // ---- challenge card
  // Measure everything first, then draw the card that must contain it.
  const sessionMsg = 'نشست راه‌اندازی به‌صورت خودکار دریافت شد؛ نیازی به کپی کد از کنسول نیست.';
  const sessionTextW = shellW - 2*pad - 48;
  const sessionLines = wrap(sessionMsg, 12.5, sessionTextW, 3).length;
  const sessionPanelH = 22 + sessionLines * 12.5 * 1.6;   // 11px padding top/bottom + lines
  const chH = pad*2 + 24 + 14 + sessionPanelH + 14 + 18;
  g.push(rect(sx, y, shellW, chH));
  g.push(text(sx + shellW - pad, y + pad + 17, 'نشست راه‌اندازی', {size:17,weight:600,fill:C.navy}));
  const csY = y + pad + 22 + 10;
  g.push(rect(sx + pad, csY, shellW - 2*pad, sessionPanelH, {fill:C.successWash, stroke:C.successLine, r:12}));
  g.push(`<circle cx="${sx + shellW - pad - 17}" cy="${csY + 19}" r="8" fill="${C.success}"/>`);
  g.push(text(sx + shellW - pad - 18, csY + 23, '✓', {size:10, fill:'#ffffff', anchor:'middle', weight:600}));
  textBlock(g, sx + shellW - pad - 34, csY + 24, sessionMsg,
    { size: 12.5, fill: C.successInk, width: sessionTextW, maxLines: 3, lineHeight: 1.6 });
  g.push(text(sx + shellW - pad, csY + 38 + 24, 'ورود دستی کد نشست (فقط برای عیب‌یابی)', {size:12.5, fill:C.muted, weight:'600'}));
  y += chH + 16;

  // ---- form card
  const labelRowH = 20, lg = layout.label_to_control_gap, ch = layout.control_height;
  const field1H = labelRowH + lg + ch;      // one row: label + control
  const stacked = layout.columns === 1;
  const hintH = opts.hints ? (stacked ? 108 : 46) : 0;
  const rowExtra = stacked ? (labelRowH + lg + ch + 14) : 0;
  // hint bullet, drawn beside the first hint line
  const aCols = layout.actions_columns, aGap = 10;
  const aRows = Math.ceil(4/aCols);
  const actionsH = aRows*ch + (aRows-1)*aGap;

  // Block metrics used by both the walk below and the card height, so they cannot diverge.
  const BLOCK_GAP = 20;
  // Two choices sit side by side when there is room; below that they stack and the
  // box (and the card) must grow, exactly as flex-wrap does in the stylesheet.
  const fsInner = shellW - 2*pad - 32;
  const twoChoices = fsInner > 340;
  const FIELDSET_H = twoChoices ? 50 : 78;
  const TRUST_H = 34;   // one line of label plus its breathing room
  const RUNTIME_H = 56;
  const aboveActions = field1H + rowExtra + hintH
    + BLOCK_GAP + (FIELDSET_H + BLOCK_GAP) + (TRUST_H + BLOCK_GAP) + (RUNTIME_H + BLOCK_GAP);
  const formH = pad*2 + aboveActions + actionsH;
  g.push(rect(sx, y, shellW, formH));
  const fx0 = sx + pad;            // content left
  const right = sx + shellW - pad; // content right (RTL start)
  // Row 1: two equal columns, or one stacked column below the breakpoint.
  const c1x = right - colW;                     // first column (right, RTL)
  const c2x = stacked ? right - colW : c1x - gap - colW;
  const c1y = y + pad;
  const c2y = stacked ? c1y + labelRowH + lg + ch + 14 : c1y;
  [[c1x, c1y, 'آدرس SQL Server', 'localhost\\SQLEXPRESS'],
   [c2x, c2y, 'نام دیتابیس Vendor', 'VendorDb']].forEach(([x, yy, lab, ph]) => {
    g.push(text(x + colW, yy + 15, lab, {size:13,weight:'600'}));
    g.push(rect(x, yy + labelRowH + lg, colW, ch, {r:10, stroke:'#cbd8df'}));
    g.push(ltr(x + colW - 13, yy + labelRowH + lg + 27, ph, {size:13, fill:'#9bacb7'}));
  });
  // alignment guides (only in the annotated "after" render)
  if (opts.guides) {
    const top = y + pad + labelRowH + lg;
    g.push(`<line x1="${fx0}" y1="${top}" x2="${right}" y2="${top}" stroke="#c2410c" stroke-width="1" stroke-dasharray="4 3"/>`);
    g.push(`<line x1="${fx0}" y1="${y+pad}" x2="${right}" y2="${y+pad}" stroke="#1d4ed8" stroke-width="1" stroke-dasharray="4 3"/>`);
  }
  let cy = y + pad + field1H + rowExtra;
  if (opts.hints) {
    const h1 = 'برای نمونهٔ نام‌دار از SERVER\\INSTANCE و برای پورت ثابت از SERVER,PORT استفاده کنید.';
    const h2 = 'نام دیتابیس مستقل Vendor (معمولاً VendorDb)؛ دیتابیس Customer را انتخاب نکنید.';
    const hintW = (stacked ? colW : colW) - 16;
    if (stacked) {
      const used = textBlock(g, right - 8, cy + 14, h1,
        { size: 12, fill: C.muted, width: hintW, maxLines: 3, lineHeight: 1.6 });
      textBlock(g, right - 8, cy + 14 + used + 4, h2,
        { size: 12, fill: C.muted, width: hintW, maxLines: 3, lineHeight: 1.6 });
    } else {
      textBlock(g, right - 8, cy + 14, h1,
        { size: 12, fill: C.muted, width: hintW, maxLines: 3, lineHeight: 1.6 });
      textBlock(g, c2x + colW - 8, cy + 14, h2,
        { size: 12, fill: C.muted, width: hintW, maxLines: 3, lineHeight: 1.6 });
    }
    cy += hintH;
  }
  // fieldset: a legend sits on the top border, the two radio choices sit inside.
  cy += BLOCK_GAP;
  g.push(rect(fx0, cy, shellW - 2*pad, FIELDSET_H, {fill:C.surface2, stroke:C.line, r:12}));
  g.push(rect(right - 62, cy - 8, 56, 16, {fill:C.surface, stroke:'none', r:3}));
  g.push(text(right - 10, cy + 4, 'روش ورود', {size:12, fill:C.muted, weight:600}));
  // radio group: selected (windows) + unselected (sql), RTL from the right edge
  const choiceY = cy + 36;
  g.push(`<circle cx="${right - 76}" cy="${choiceY}" r="9" fill="${C.brand}"/>`);
  g.push(`<circle cx="${right - 76}" cy="${choiceY}" r="4" fill="${C.surface}"/>`);
  if (twoChoices) {
    g.push(text(right - 92, choiceY + 4.5, 'احراز هویت ویندوز', {size:13.5, fill:C.ink}));
    g.push(`<circle cx="${right - 292}" cy="${choiceY}" r="8.2" fill="none" stroke="#c8d4e0" stroke-width="1.5"/>`);
    g.push(text(right - 306, choiceY + 4.5, 'نام کاربری و گذرواژهٔ SQL', {size:13.5, fill:C.ink}));
  } else {
    g.push(text(right - 92, choiceY + 4.5, 'احراز هویت ویندوز', {size:13.5, fill:C.ink}));
    const y2 = choiceY + 30;
    g.push(`<circle cx="${right - 76}" cy="${y2}" r="8.2" fill="none" stroke="#c8d4e0" stroke-width="1.5"/>`);
    g.push(text(right - 92, y2 + 4.5, 'نام کاربری و گذرواژهٔ SQL', {size:13.5, fill:C.ink}));
  }
  cy += FIELDSET_H + BLOCK_GAP;
  // trust checkbox
  g.push(rect(right - 19, cy + 2, 18, 18, {fill:C.surface, stroke:'#c8d4e0', r:5}));
  textBlock(g, right - 28, cy + 16, 'اعتماد به گواهی سرور (فقط برای SQL محلی/توسعه)',
    { size: 13.5, width: shellW - 2*pad - 34, maxLines: 2, lineHeight: 1.5 });
  cy += TRUST_H + BLOCK_GAP;
  // runtime block
  g.push(rect(fx0, cy, shellW - 2*pad, RUNTIME_H, {fill:C.surface2, stroke:C.soft, r:12}));
  g.push(text(right - 18, cy + 30, 'تنظیم حساب Runtime (اختیاری)', {size:14.5, weight:600, fill:C.navy}));
  cy += RUNTIME_H + BLOCK_GAP;
  // actions
  const aW = (shellW - 2*pad - (aCols-1)*aGap) / aCols;
  const acts = ['آزمون اتصال','بازرسی سرور و دیتابیس','راه‌اندازی کامل','ذخیره به‌عنوان اتصال Runtime'];
  const actionsEnd = y + pad + aboveActions;
  if (Math.abs(cy - actionsEnd) > 0.5) {
    throw new Error(`render: actions start at ${cy} but the card height assumes ${actionsEnd}`);
  }
  // Mirror the stylesheet: every button is a navy .secondary unless it is the page's
  // primary CTA (#test-button = teal) or the destructive one (.danger).
  const ACT_STYLE = {
    'آزمون اتصال':       { fill: C.brandSolid, fg: '#ffffff', stroke: C.brandSolid, weight: 600 },
    'بازرسی سرور و دیتابیس': { fill: C.surface,    fg: C.navy,     stroke: C.line,        weight: 500 },
    'راه‌اندازی کامل':     { fill: C.surface,    fg: C.navy,     stroke: C.line,        weight: 500 },
    'ذخیره به‌عنوان اتصال Runtime': { fill: C.surface, fg: C.navy, stroke: C.line,      weight: 500 },
  };
  acts.forEach((a,i) => {
    const r = Math.floor(i/aCols), c = i%aCols;
    const x = right - aW - c*(aW+aGap);
    const yy = cy + r*(ch+10);
    const st = ACT_STYLE[a] || { fill: C.surface, fg: C.navy, stroke: C.line, weight: 500 };
    g.push(rect(x, yy, aW, ch, {fill: st.fill, stroke: st.stroke, r:10}));
    g.push(text(x + aW/2, yy + ch/2 + 5, a, {size:12.5, fill: st.fg, anchor:'middle', weight: st.weight}));
  });
  y += formH + 16;

  const H = y + 10;
  return `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}" viewBox="0 0 ${W} ${H}">
    ${g.join('\n')}</svg>`;
}

const layoutsPath = process.env.LAYOUTS_JSON || '/tmp/layouts.json';
let layouts;
try {
  layouts = JSON.parse(fs.readFileSync(layoutsPath, 'utf8'));
} catch (error) {
  throw new Error(`cannot read a JSON array from ${layoutsPath}: ${error.message}. ` +
    'Generate it with: python3 tests/vendor-ui/tools/measure-layout.py --json > ' + layoutsPath);
}
if (!Array.isArray(layouts) || layouts.length === 0) {
  throw new Error(`${layoutsPath} must contain a non-empty JSON array (use --json)`);
}

// IMPORTANT: these are two *illustrations of the current layout*, not a before/after pair.
// Both use the same measured geometry; only the hint band, the status values and the
// alignment guides differ. A true "before" image would need the pre-change stylesheet
// measured with the same tool, which this script deliberately does not do.
const variants = [
  ['current-plain', { hints:true, guides:false,
    status:['unchecked','unchecked','unchecked','unchecked','unchecked','unchecked'] }],
  ['current-annotated', { hints:true, guides:true,
    status:['success','success','success','success','success','unchecked'] }],
];
for (const [name, opts] of variants) {
  for (const lay of layouts) {
    const svg = render(lay, opts);
    const png = new Resvg(svg, resvgOptions(svg)).render().asPng();
    const file = path.join(OUT, `${name}-${lay.viewport}.png`);
    fs.writeFileSync(file, png);
    console.log(file, png.length + ' bytes');
  }
}
