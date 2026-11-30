import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";

// Layout contract of the Vendor database-setup page. The page is a self-contained static
// document (no build step, no framework), so these tests assert the invariants that were
// broken: equal columns, one shared label-to-control gap, a control height that does not
// depend on hints, hints outside the field boxes, and no alignment hacks.
const ROOT = new URL("../../Vendor/Vendor.Host/Development/StaticFiles/", import.meta.url);
const html = readFileSync(new URL("index.html", ROOT), "utf8");
const css = readFileSync(new URL("setup.css", ROOT), "utf8");

// Top-level rule only: anchor on a declaration break so a media-query override (which
// legitimately re-declares a single property) is never mistaken for the base rule.
const rule = (selector) => {
  const escaped = selector.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
  const match = new RegExp(`(?:^|\\n)${escaped}\\{([^}]*)\\}`, "u").exec(css);
  return match ? match[1] : null;
};

test("the two-column form rows use two equal, explicitly sized tracks", () => {
  const grid = rule(".grid");
  assert.ok(grid, ".grid rule must exist");
  assert.match(grid, /grid-template-columns:repeat\(2,minmax\(0,1fr\)\)/,
    "both columns must be explicitly equal; auto-fit silently collapses to one column");
  // No leftover rule may re-specify the first row's columns differently.
  assert.doesNotMatch(css, /#connection-form>\.grid:first-child/);
});

test("every field shares one label-to-control gap and one control height", () => {
  const field = rule(".field");
  assert.ok(field);
  assert.match(field, /gap:var\(--label-gap\)/);
  assert.match(field, /grid-template-rows:auto auto/);

  // The contract is "one shared token", not a frozen pixel value. The value itself must
  // still sit inside the range the design system allows.
  const root = rule(":root");
  const labelGap = Number(/--label-gap:(\d+)px/.exec(root)?.[1]);
  const controlH = Number(/--control-h:(\d+)px/.exec(root)?.[1]);
  assert.ok(labelGap >= 8 && labelGap <= 12, `--label-gap ${labelGap}px outside 8-12px`);
  assert.ok(controlH >= 46 && controlH <= 50, `--control-h ${controlH}px outside 46-50px`);

  const input = rule("input:not([type=radio]):not([type=checkbox])");
  assert.match(input, /height:var\(--control-h\)/);

  // The masked-password wrapper must occupy exactly the same control box.
  const passwordField = rule(".password-field");
  assert.match(passwordField, /height:var\(--control-h\)/);
});

test("hints sit outside the field boxes so they cannot shift a control", () => {
  const firstRow = /<div class="field-row">([\s\S]*?)<fieldset>/.exec(html);
  assert.ok(firstRow, "the first form row must be wrapped in .field-row");

  const row = firstRow[1];
  const hintsIndex = row.indexOf('class="field-hints"');
  assert.ok(hintsIndex > 0, "hints must live in their own band inside the row");
  // Hints must come after the grid that holds the inputs.
  assert.ok(row.indexOf('class="grid"') < hintsIndex);

  // No hint element may remain inside a .field.
  const fields = [...row.matchAll(/<div class="field">([\s\S]*?)<\/div>\s*(?=<div class="field">|<\/div>)/g)];
  for (const [, body] of fields) {
    assert.doesNotMatch(body, /class="field-hint"|field-hints/, "hints must not be inside .field");
  }
});

test("each hint is programmatically associated with its input", () => {
  assert.match(html, /id="server-input"[^>]*aria-describedby="server-help"/);
  assert.match(html, /id="server-help"/);
  assert.match(html, /id="database-input"[^>]*aria-describedby="database-help"/);
  assert.match(html, /id="database-help"/);
});

test("the hint band mirrors the form grid exactly", () => {
  const hints = rule(".field-hints");
  assert.match(hints, /grid-template-columns:repeat\(2,minmax\(0,1fr\)\)/);
  const root = rule(":root");
  assert.match(root, /--col-gap:/);
});

test("no alignment hacks: no negative margins and no absolute form layout", () => {
  const lines = css.split("\n").filter((line) => !line.trimStart().startsWith("--"));
  for (const line of lines) {
    assert.doesNotMatch(line, /margin[^:]*:\s*-/, `negative margin found: ${line.trim()}`);
  }
  // Absolute positioning is allowed only for a decorative pseudo-element (the header
  // hairline and the loading spinner). It must never position form content.
  for (const line of lines) {
    if (!/position:\s*absolute/.test(line)) continue;
    const isPseudoElement = /content:""/.test(line) || /::(before|after)/.test(line);
    assert.ok(isPseudoElement, `absolute positioning on real content: ${line.trim()}`);
  }
});

test("!important stays limited to the two global overrides", () => {
  // Strip comments first: prose may mention the flag without being a declaration.
  const withoutComments = css.replace(/\/\*[\s\S]*?\*\//g, "");
  const important = linesWith(withoutComments, "!important");
  assert.equal(important.length, 2, `unexpected !important usage: ${important.join(" | ")}`);
  assert.ok(important.some((line) => line.includes("[hidden]")));
  // The second one is the reduced-motion block; assert the declaration sits inside it.
  assert.match(withoutComments, /@media\(prefers-reduced-motion:reduce\)\{[^}]*!important/);
});

test("cards share one padding token instead of per-section values", () => {
  assert.match(rule(".card"), /padding:var\(--card-pad\)/);
  for (const selector of [".stages,.inspection,.runtime,.next-step,.saved", ".challenge"]) {
    assert.match(rule(selector), /padding:var\(--card-pad\)/, `${selector} must use the shared padding`);
  }
});

test("the shell is capped so the form cannot stretch on large monitors", () => {
  const shell = rule(".shell");
  const cap = Number(/width:min\((\d+)px,calc\(100% - \d+px\)\)/.exec(shell)?.[1]);
  assert.ok(cap >= 1000 && cap <= 1280, `shell cap ${cap}px outside 1000-1280px`);
});

test("status items form a balanced grid, never an orphan row", () => {
  assert.match(rule(".status-list"), /grid-template-columns:repeat\(3,minmax\(0,1fr\)\)/);
  // Six statuses: 3 columns on desktop, 2 on tablet, 1 on phones.
  assert.match(css, /@media\(max-width:900px\)[\s\S]*?\.status-list\{grid-template-columns:repeat\(2,minmax\(0,1fr\)\)\}/);
  assert.match(css, /@media\(max-width:620px\)[\s\S]*?\.status-list\{grid-template-columns:1fr/);

});

test("two columns survive to 901px and collapse to one at 900px and below", () => {
  const collapse = /@media\(max-width:900px\)\{([\s\S]*?)\n\}/.exec(css);
  assert.ok(collapse, "a breakpoint must collapse the two-column rows");
  assert.match(collapse[1], /\.grid,\.field-hints\{grid-template-columns:1fr/);
  // The same threshold must also be documented in the tool that estimates geometry.
  const tool = readFileSync(new URL("tools/measure-layout.py", import.meta.url), "utf8");
  assert.ok(tool.includes(".grid,.field-hints{grid-template-columns:1fr"),
    "the estimator must key off the same collapse rule, not a hardcoded number");
});

test("hint sentences keep normal inline flow so their text is not split into grid items", () => {
  // A grid/flex container turns every text run and every inline <span dir="ltr"> into its
  // own item, which would push SERVER\INSTANCE onto a new row mid-sentence.
  const hints = rule(".field-hints p");
  assert.doesNotMatch(hints, /display:\s*(grid|flex|inline-grid|inline-flex)/,
    "hint paragraphs must stay in normal inline flow");
  assert.match(hints, /display:block/);
  const markup = /<p id="server-help">([\s\S]*?)<\/p>/.exec(html);
  assert.ok(markup, "server hint paragraph must exist");
  assert.match(markup[1], /<span dir="ltr">SERVER\\INSTANCE<\/span>/,
    "the LTR token must stay inline inside the sentence");
});

test("long LTR tokens cannot widen a card on a phone", () => {
  assert.match(rule(".field-hints p"), /overflow-wrap:anywhere/);
  assert.match(rule(".hint"), /overflow-wrap:anywhere/);
  assert.match(rule(".challenge-status"), /overflow-wrap:anywhere/);
});

test("accessibility affordances are preserved", () => {
  assert.match(html, /<html lang="fa" dir="rtl">/);
  // Every visible control keeps a real label bound by for/id.
  for (const id of ["server-input", "database-input", "challenge-input",
                    "username-input", "password-input",
                    "runtime-username-input", "runtime-password-input"]) {
    assert.match(html, new RegExp(`<label for="${id}"`), `${id} must have a label`);
  }
  assert.match(rule("input:not([type=radio]):not([type=checkbox]):focus"), /box-shadow:var\(--focus-ring\)/);
  assert.match(rule("button:focus-visible"), /box-shadow:var\(--focus-ring\)/);
});

function linesWith(source, needle) {
  return source.split("\n").filter((line) => line.includes(needle));
}

/* ---------------------------------------------------------------------------
   Design system contract (added with the visual upgrade).
   These lock the *system*, not a frozen pixel value: the palette roles, the local
   font, one shared control geometry, and visible state affordances.
   --------------------------------------------------------------------------- */

const tokenValue = (name) => {
  const found = new RegExp(`--${name}:\\s*([^;]+);`).exec(rule(":root"));
  return found ? found[1].trim() : null;
};

test("the typeface is the project's local Vazirmatn, never a remote font", () => {
  assert.match(css, /@font-face\{[\s\S]*?font-family:"Vazirmatn"/);
  const face = /@font-face\{([\s\S]*?)\}/.exec(css)[1];
  assert.match(face, /url\("\/fonts\/vazirmatn\/Vazirmatn-Variable\.woff2"\)/);
  assert.doesNotMatch(face, /https?:\/\//, "the font must be served locally");
  // The variable axis must cover the weights the hierarchy uses.
  assert.match(face, /font-weight:100 900/);
  // The HTML must preload the same file so first paint uses real metrics.
  assert.match(html, /rel="preload"[^>]*Vazirmatn-Variable\.woff2/);
});

test("no stylesheet, script, icon or font is loaded from a CDN", () => {
  const remote = [...css.matchAll(/url\(\s*["']?(https?:)?\/\//g)].map((m) => m[0]);
  assert.deepEqual(remote, [], `remote asset reference: ${remote.join(", ")}`);
  const remoteLinks = [...html.matchAll(/<(?:link|script)[^>]*(?:href|src)="(https?:)?\/\/[^"]*"/g)];
  assert.deepEqual(remoteLinks.map((m) => m[0]), []);
});

test("the palette keeps the documented roles: navy structure, teal accent, semantic states", () => {
  // Navy owns structure/identity.
  assert.equal(tokenValue("navy"), "#172b45");
  assert.equal(tokenValue("navy-deep"), "#10243a");
  // Teal is the accent/focus/active colour.
  assert.equal(tokenValue("brand"), "#138a83");
  // Semantic colours exist and are distinct from the brand accent.
  for (const name of ["success", "warn", "danger", "info"]) {
    assert.ok(tokenValue(name), `--${name} must be defined`);
  }
  assert.notEqual(tokenValue("success"), tokenValue("brand"));
  assert.notEqual(tokenValue("danger"), tokenValue("brand"));
  // Surfaces and lines.
  assert.equal(tokenValue("bg"), "#f3f6fa");
  assert.equal(tokenValue("surface"), "#ffffff");
  assert.equal(tokenValue("line"), "#dce4ed");
});

test("input, button and password control share one geometry", () => {
  const controlH = tokenValue("control-h");
  assert.match(rule("input:not([type=radio]):not([type=checkbox])"), /height:var\(--control-h\)/);
  assert.match(rule("button"), /min-height:var\(--control-h\)/);
  assert.match(rule(".password-field"), /height:var\(--control-h\)/);
  assert.ok(controlH, "--control-h must be a token so the three cannot drift");
});

test("every interactive state is defined, not left to the browser default", () => {
  assert.match(css, /input:not\(\[type=radio\]\):not\(\[type=checkbox\]\):hover:not\(:disabled\):not\(:focus\)/);
  assert.match(css, /input:not\(\[type=radio\]\):not\(\[type=checkbox\]\):focus\{/);
  assert.match(css, /input:not\(\[type=radio\]\):not\(\[type=checkbox\]\):disabled\{/);
  assert.match(css, /input:not\(\[type=radio\]\):not\(\[type=checkbox\]\):invalid:not\(:placeholder-shown\)/);
  assert.match(css, /button:hover:not\(:disabled\)/);
  assert.match(css, /button:active:not\(:disabled\)/);
  assert.match(css, /button:disabled/);
  assert.match(css, /button:focus-visible/);
});

test("the loading state is visible and blocks a second click", () => {
  // The spinner is drawn from the data flag the script sets.
  assert.match(css, /button\[data-loading="1"\]::after\{/);
  assert.match(css, /@keyframes spin/);
  // And the script marks the button busy so syncActionButtons disables it.
  const script = readFileSync(new URL("../../Vendor/Vendor.Host/Development/StaticFiles/setup.js", import.meta.url), "utf8");
  assert.match(script, /button\.dataset\.loading="1"/);
  assert.match(script, /dataset\.loading==="1"/);
});

test("status badges are readable and carry a state indicator", () => {
  const badge = rule(".status-badge");
  const size = Number(/font-size:([\d.]+)px/.exec(badge)?.[1]);
  assert.ok(size >= 11 && size <= 12, `badge font-size ${size}px outside 11-12px`);
  // A dot indicator means colour is never the only signal.
  assert.match(rule(".status-badge::before"), /border-radius:50%/);
  // Every one of the four states has its own styling.
  for (const state of ["checking", "success", "failed", "action"]) {
    assert.match(css, new RegExp(`\\.status-item\\.${state}\\{`), `state ${state} must be styled`);
  }
});

test("radios and checkboxes are styled rather than left as raw browser controls", () => {
  assert.match(css, /appearance:none/);
  assert.match(css, /\.choice input\[type=radio\]:checked/);
  assert.match(css, /\.choice input\[type=checkbox\]:checked/);
  assert.match(css, /\.choice input\[type=radio\]:focus-visible/);
});

test("cards share one radius family, one padding token and a soft shadow", () => {
  const card = rule(".card");
  assert.match(card, /border-radius:var\(--radius-lg\)/);
  assert.match(card, /padding:var\(--card-pad\)/);
  assert.match(card, /box-shadow:var\(--shadow-sm\)/);
  const pad = tokenValue("card-pad");
  assert.match(pad, /^clamp\(/);
  // The clamp must stay inside the brief's 20-28px band.
  const bounds = pad.match(/(\d+)px/g).map((v) => parseInt(v, 10));
  assert.ok(bounds.every((v) => v >= 20 && v <= 28), `card padding ${pad} outside 20-28px`);
});

test("no heavy/coloured shadows or gradient effects were introduced", () => {
  const shadows = [...css.matchAll(/--shadow[^:]*:\s*([^;]+);/g)].map((m) => m[1]);
  assert.ok(shadows.length >= 3, "the elevation scale must exist");
  for (const shadow of shadows) {
    // Neutral, low-alpha shadows only: no rgb() colour glows.
    assert.doesNotMatch(shadow, /rgb\(|hsla?\(/, `coloured shadow: ${shadow}`);
  }
  const gradients = [...css.matchAll(/linear-gradient\(([^)]*)\)/g)].map((m) => m[1]);
  assert.ok(gradients.length <= 4, `too many gradients (${gradients.length})`);
});

test("every text token clears 4.5:1 on the surface it is used on", () => {
  // WCAG gives placeholder text no lower threshold than any other text at the same size.
  const hex = (name) => {
    const value = tokenValue(name);
    assert.match(value, /^#[0-9a-f]{6}$/i, `--${name} must be a hex colour, got ${value}`);
    return value;
  };
  const luminance = (value) => {
    const [r, g, b] = [1, 3, 5].map((i) => parseInt(value.slice(i, i + 2), 16) / 255)
      .map((c) => (c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4));
    return 0.2126 * r + 0.7152 * g + 0.0722 * b;
  };
  const ratio = (a, b) => {
    const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x);
    return (hi + 0.05) / (lo + 0.05);
  };

  const pairs = [
    ["ink", "surface"], ["ink", "bg"], ["ink-2", "surface"], ["ink-2", "surface-2"],
    ["muted", "surface"], ["muted", "surface-2"],
    ["placeholder", "surface"],            // 13.5px placeholder text -> 4.5:1
    ["navy", "surface"], ["brand-strong", "surface"],
    ["success-ink", "success-wash"], ["warn-ink", "warn-wash"], ["danger-ink", "danger-wash"],
    ["info", "info-wash"], ["muted-2", "bg"], ["muted-2", "surface"],
  ];
  const failures = pairs
    .map(([fg, bg]) => [fg, bg, ratio(hex(fg), hex(bg))])
    .filter(([, , value]) => value < 4.5);
  assert.deepEqual(failures, [],
    `below 4.5:1 -> ${failures.map(([f, b, v]) => `${f}/${b}=${v.toFixed(2)}`).join(", ")}`);

  // White text is used on the two filled button surfaces; both must clear 4.5:1.
  for (const surface of ["navy", "brand-solid", "brand-strong"]) {
    assert.ok(ratio("#ffffff", hex(surface)) >= 4.5,
      `white on --${surface} is ${ratio("#ffffff", hex(surface)).toFixed(2)}:1`);
  }
});

test("the loading label cannot outrank the loading state", () => {
  // #test-button keeps its own colour rule; the loading rule must match that specificity.
  const loading = /button\[data-loading="1"\]([^{]*)\{([^}]*)\}/.exec(css);
  assert.ok(loading, "a loading rule must exist");
  const hasIdQualifier = /\.actions button\[data-loading="1"\]/.test(css);
  assert.ok(hasIdQualifier, "the loading selector must also cover .actions button");
  assert.match(loading[2], /color:transparent/);
});

test("the loading spinner is visible on light AND dark buttons", () => {
  // A white-only spinner disappears on the light secondary/danger buttons, leaving the
  // control looking blank while it is busy. currentColor works on both.
  const spinner = /button\[data-loading="1"\]::after\{([^}]*)\}/.exec(css);
  assert.ok(spinner, "the spinner rule must exist");
  assert.match(spinner[1], /border:2px solid currentColor/,
    "the spinner must inherit the button's own text colour");
  // And the light variants must keep a readable colour for it to inherit.
  assert.match(rule(".secondary"), /color:var\(--navy\)/);
  assert.match(rule(".danger"), /color:var\(--danger-ink\)/);
});

test("forced-colours mode restores a visible selection indicator", () => {
  const block = /@media\(forced-colors:active\)\{([\s\S]*?)\n\}/.exec(css);
  assert.ok(block, "a forced-colors block must exist");
  assert.match(block[1], /appearance:auto/, "native control must come back in high contrast");
  assert.match(block[1], /input\[type=radio\]/);
});

test("reduced motion and forced colours are respected", () => {
  assert.match(css, /@media\(prefers-reduced-motion:reduce\)/);
  assert.match(css, /@media\(forced-colors:active\)/);
});
