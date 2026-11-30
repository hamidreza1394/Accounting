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

  const root = rule(":root");
  assert.match(root, /--label-gap:10px/);
  assert.match(root, /--control-h:44px/);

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

test("no alignment hacks: no negative margins and no absolute positioning", () => {
  const lines = css.split("\n").filter((line) => !line.trimStart().startsWith("--"));
  for (const line of lines) {
    assert.doesNotMatch(line, /margin[^:]*:\s*-/, `negative margin found: ${line.trim()}`);
    assert.doesNotMatch(line, /position:\s*absolute/, `absolute positioning found: ${line.trim()}`);
  }
});

test("!important is limited to the hidden attribute and reduced motion", () => {
  const important = linesWith(css, "!important");
  assert.equal(important.length, 2, `unexpected !important usage: ${important.join(" | ")}`);
  assert.ok(important.some((line) => line.includes("[hidden]")));
  assert.ok(important.some((line) => line.includes("prefers-reduced-motion")));
});

test("cards share one padding token instead of per-section values", () => {
  assert.match(rule(".card"), /padding:var\(--card-pad\)/);
  for (const selector of [".stages,.inspection,.runtime,.next-step,.saved", ".challenge"]) {
    assert.match(rule(selector), /padding:var\(--card-pad\)/, `${selector} must use the shared padding`);
  }
});

test("the shell is capped so the form cannot stretch on large monitors", () => {
  const shell = rule(".shell");
  assert.match(shell, /width:min\(1100px,calc\(100% - 48px\)\)/);
});

test("status items form a balanced grid, never an orphan row", () => {
  assert.match(rule(".status-list"), /grid-template-columns:repeat\(3,minmax\(0,1fr\)\)/);
  // Six statuses: 3 columns on desktop, 2 on tablet, 1 on phones.
  assert.match(css, /@media\(max-width:900px\)[\s\S]*?\.status-list\{grid-template-columns:repeat\(2,minmax\(0,1fr\)\)\}/);
  assert.match(css, /@media\(max-width:600px\)[\s\S]*?\.status-list\{grid-template-columns:1fr/);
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
  assert.match(rule("input:not([type=radio]):not([type=checkbox]):focus"), /box-shadow:0 0 0 3px/);
  assert.match(rule("button:focus-visible"), /outline:3px solid/);
});

function linesWith(source, needle) {
  return source.split("\n").filter((line) => line.includes(needle));
}
