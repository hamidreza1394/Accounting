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
const OUT = process.env.SHOT_DIR || require('os').tmpdir();

const FONT = "Tahoma, 'DejaVu Sans', sans-serif";
const C = { ink:'#172b3a', muted:'#5d7280', line:'#dbe4ea', soft:'#e8eef2', primary:'#176b68',
  wash:'#f5f8f9', success:'#1f693b', successWash:'#eef8f1', warn:'#7a5510', warnWash:'#fdf6e4',
  bg:'#f4f7f8' };

const esc = s => String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
function text(x,y,s,{size=13,fill=C.ink,anchor='start',weight='400'}={}) {
  // Persian text is anchored at its right edge (RTL start).
  return `<text x="${x}" y="${y}" font-family="${FONT}" font-size="${size}" fill="${fill}" text-anchor="${anchor===('start')?'end':anchor}" font-weight="${weight}" direction="rtl">${esc(s)}</text>`;
}
function ltr(x,y,s,{size=13,fill=C.ink,anchor='start'}={}) {
  return `<text x="${x}" y="${y}" font-family="${FONT}" font-size="${size}" fill="${fill}" text-anchor="${anchor}" direction="ltr">${esc(s)}</text>`;
}
function rect(x,y,w,h,{fill='#fff',stroke=C.line,r=14,sw=1}={}) {
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="${r}" fill="${fill}" stroke="${stroke}" stroke-width="${sw}"/>`;
}
function pill(x,y,w,h,label,{bg='#e9eef2',fg='#5a6d7b'}={}) {
  return rect(x,y,w,h,{fill:bg,stroke:'none',r:h/2}) +
    text(x+w/2, y+h/2+3.5, label, {size:10,fill:fg,anchor:'middle',weight:'700'});
}

const BADGES = { unchecked:'بررسی نشده', success:'موفق', checking:'در حال بررسی' };

function render(layout, opts) {
  const W = layout.viewport, pad = layout.card_padding;
  const shellW = layout.shell_width;
  const sx = (W - shellW) / 2;           // shell left edge
  const colW = layout.column_width, gap = layout.column_gap;
  let y = 24;
  const g = [];
  g.push(`<rect width="${W}" height="100%" fill="${C.bg}"/>`);

  // ---- header card
  const headH = 82;
  g.push(rect(sx, y, shellW, headH));
  const bx = sx + shellW - pad - 48;                 // RTL: badge on the right
  g.push(rect(bx, y + (headH-48)/2, 48, 48, {fill:'#eaf4f2',stroke:'#d3e7e3',r:14}));
  g.push(text(bx+24, y + headH/2 + 8, 'V', {size:22,fill:C.primary,anchor:'middle',weight:'700'}));
  const tx = bx - 16;
  g.push(text(tx, y+24, 'FARANOU · VENDOR', {size:11,fill:C.primary,weight:'700'}));
  g.push(text(tx, y+48, 'راه‌اندازی دیتابیس Vendor', {size:22,weight:'700'}));
  g.push(text(tx, y+70, 'راهنمای اتصال، بررسی و آماده‌سازی دیتابیس Vendor', {size:13,fill:C.muted}));
  y += headH + 16;

  // ---- status card
  const stCols = layout.status_columns, stGap = 10;
  const stW = (shellW - 2*pad - (stCols-1)*stGap) / stCols;
  const rows = Math.ceil(6/stCols);
  const stCardH = pad*2 + 22 + 14 + rows*42 + (rows-1)*10;
  g.push(rect(sx, y, shellW, stCardH));
  g.push(text(sx + shellW - pad, y + pad + 15, 'وضعیت راه‌اندازی', {size:15,weight:'700'}));
  const labels = ['ارتباط با SQL Server','اعتبارسنجی دسترسی','وضعیت دیتابیس','ساختار و Migration','حساب Runtime','ذخیره اتصال'];
  labels.forEach((l,i) => {
    const r = Math.floor(i/stCols), c = i%stCols;
    const x = sx + pad + c*(stW+stGap);
    const iy = y + pad + 22 + 14 + r*(42+10);
    g.push(rect(x, iy, stW, 42, {fill:C.wash, stroke:C.soft, r:10, sw:1}));
    g.push(text(x + stW - 12, iy + 26, l, {size:12.5,weight:'600'}));
    const badge = opts.status[i];
    const bw = 62;
    g.push(pill(x + 12, iy + 11, bw, 20, BADGES[badge], badge==='success' ? {bg:'#d5efdf',fg:C.success} : {}));
  });
  y += stCardH + 16;

  // ---- guide (collapsed)
  const guideH = 46;
  g.push(rect(sx, y, shellW, guideH));
  g.push(text(sx + shellW - pad, y + 28, 'قبل از اتصال — راهنما', {size:14,weight:'700'}));
  g.push(text(sx + pad, y + 28, '›', {size:20,fill:C.primary}));
  y += guideH + 16;

  // ---- challenge card
  const chH = pad*2 + 22 + 10 + 38 + 12 + 20;
  g.push(rect(sx, y, shellW, chH));
  g.push(text(sx + shellW - pad, y + pad + 15, 'نشست راه‌اندازی', {size:15,weight:'700'}));
  const csY = y + pad + 22 + 10;
  g.push(rect(sx + pad, csY, shellW - 2*pad, 38, {fill:C.successWash, stroke:'#c6e3d1', r:10}));
  g.push(text(sx + shellW - pad - 12, csY + 24,
    'نشست راه‌اندازی به‌صورت خودکار دریافت شد؛ نیازی به کپی کد از کنسول نیست.', {size:12.5, fill:C.success}));
  g.push(text(sx + shellW - pad, csY + 38 + 24, 'ورود دستی کد نشست (فقط برای عیب‌یابی)', {size:12.5, fill:C.muted, weight:'600'}));
  y += chH + 16;

  // ---- form card
  const labelRowH = 20, lg = layout.label_to_control_gap, ch = layout.control_height;
  const field1H = labelRowH + lg + ch;      // one row: label + control
  const stacked = layout.columns === 1;
  const hintH = opts.hints ? (stacked ? 58 : 30) : 0;
  const rowExtra = stacked ? (labelRowH + lg + ch + 14) : 0;
  const aCols = layout.actions_columns, aGap = 10;
  const aRows = Math.ceil(4/aCols);
  const actionsH = aRows*ch + (aRows-1)*aGap;

  // Block metrics used by both the walk below and the card height, so they cannot diverge.
  const BLOCK_GAP = 20;
  const FIELDSET_H = 50;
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
    const h1 = '◆  برای نمونهٔ نام‌دار از SERVER\\INSTANCE و برای پورت ثابت از SERVER,PORT استفاده کنید.';
    const h2 = '◆  نام دیتابیس مستقل Vendor (معمولاً VendorDb)؛ دیتابیس Customer را انتخاب نکنید.';
    if (stacked) {
      g.push(text(right, cy + 12, h1, {size:11,fill:C.muted}));
      g.push(text(right, cy + 30, h2, {size:11,fill:C.muted}));
    } else {
      g.push(text(right, cy + 12, h1, {size:11,fill:C.muted}));
      g.push(text(c2x + colW, cy + 12, h2, {size:11,fill:C.muted}));
    }
    cy += hintH;
  }
  // fieldset
  cy += BLOCK_GAP;
  g.push(rect(fx0, cy, shellW - 2*pad, FIELDSET_H, {stroke:C.line, r:12}));
  g.push(text(right - 16, cy + 30, 'احراز هویت ویندوز', {size:13}));
  g.push(text(right - 190, cy + 30, 'نام کاربری و گذرواژهٔ SQL', {size:13}));
  g.push(text(right, cy - 4, 'روش ورود', {size:12.5,fill:C.muted,weight:'700'}));
  cy += FIELDSET_H + BLOCK_GAP;
  // trust checkbox
  g.push(text(right, cy + 14, 'اعتماد به گواهی سرور (فقط برای SQL محلی/توسعه)', {size:13}));
  cy += TRUST_H + BLOCK_GAP;
  // runtime block
  g.push(rect(fx0, cy, shellW - 2*pad, RUNTIME_H, {fill:C.wash, stroke:C.soft, r:12}));
  g.push(text(right - 16, cy + 26, 'تنظیم حساب Runtime (اختیاری)', {size:13.5,weight:'700'}));
  cy += RUNTIME_H + BLOCK_GAP;
  // actions
  const aW = (shellW - 2*pad - (aCols-1)*aGap) / aCols;
  const acts = ['آزمون اتصال','بازرسی سرور و دیتابیس','راه‌اندازی کامل','ذخیره به‌عنوان اتصال Runtime'];
  const actionsEnd = y + pad + aboveActions;
  if (Math.abs(cy - actionsEnd) > 0.5) {
    throw new Error(`render: actions start at ${cy} but the card height assumes ${actionsEnd}`);
  }
  acts.forEach((a,i) => {
    const r = Math.floor(i/aCols), c = i%aCols;
    const x = right - aW - c*(aW+aGap);
    const yy = cy + r*(ch+10);
    const primary = i===2;
    g.push(rect(x, yy, aW, ch, {fill: primary ? C.primary : '#eef3f5', stroke: primary ? 'none':'#dde5ea', r:10}));
    g.push(text(x + aW/2, yy + ch/2 + 4.5, a, {size:12.5, fill: primary ? '#fff' : C.ink, anchor:'middle', weight:'700'}));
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
    const png = new Resvg(svg).render().asPng();
    const file = path.join(OUT, `${name}-${lay.viewport}.png`);
    fs.writeFileSync(file, png);
    console.log(file, png.length + ' bytes');
  }
}
