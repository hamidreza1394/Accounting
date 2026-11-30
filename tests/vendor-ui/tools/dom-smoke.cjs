// Loads the real setup page and the real setup.js in a DOM, with only fetch stubbed.
// Usage: node tests/vendor-ui/tools/dom-smoke.cjs   (requires a local `jsdom` install,
// which is not a project dependency; run `npm i --no-save jsdom` in the repo root first.)
const path = require("node:path");
const require_ = (name) => {
  try { return require(name); }
  catch { return require(path.join(process.cwd(), "node_modules", name)); }
};
const { JSDOM } = require_("jsdom");
const fs = require("fs");
const ROOT = require("node:path").join(__dirname, "../../../Vendor/Vendor.Host/Development/StaticFiles") + "/";
const html = fs.readFileSync(ROOT + "index.html", "utf8");
const results = [];
const ok = (n, c, extra="") => results.push([c ? "PASS" : "FAIL", n, extra]);

const statusBody = { source:"windowsCredentialManager", canSave:true,
  savedInWindowsCredentialManager:false, setupOnly:true, challengeActive:true };
const fetchStub = (url) => {
  const u = String(url);
  if (u.includes("antiforgery")) return Promise.resolve({ ok:true, status:200, json: async()=>({requestToken:"local-token"}), text: async()=>'{"requestToken":"local-token"}' });
  if (u.includes("/status")) return Promise.resolve({ ok:true, status:200, json: async()=>statusBody, text: async()=>JSON.stringify(statusBody) });
  return Promise.resolve({ ok:true, status:200, json: async()=>({success:true,message:"انجام شد"}), text: async()=>'{"success":true,"message":"انجام شد"}' });
};

const dom = new JSDOM(html, { runScripts:"outside-only", url:"http://localhost/development/database-setup", pretendToBeVisual:true });
const w = dom.window;
w.fetch = fetchStub;
w.crypto = w.crypto || {};
w.HTMLElement.prototype.scrollIntoView = () => {};
w.location.hash = "#setup=" + encodeURIComponent("AbCdEfGhIjKlMnOpQrStUv");

const stateSrc = fs.readFileSync(ROOT + "setup-state.mjs", "utf8")
  .replace(/^export\s+/gm, "");
const pageSrc = fs.readFileSync(ROOT + "setup.js", "utf8")
  .replace(/^import[^;]+;\s*/m, "");
try { w.eval(stateSrc + "\n" + pageSrc); ok("setup.js executes against the real markup", true); }
catch (e) { ok("setup.js executes against the real markup", false, e.message); }

setTimeout(() => {
  const d = w.document;
  const $ = (s) => d.querySelector(s);
  const all = (s) => [...d.querySelectorAll(s)].length;

  // Structure preserved after the markup change
  ok("connection form still present", !!$("#connection-form"));
  ok("server input still inside the form", !!$("#connection-form #server-input"));
  ok("database input still inside the form", !!$("#connection-form #database-input"));
  ok("server input keeps aria-describedby", $("#server-input").getAttribute("aria-describedby") === "server-help");
  ok("server-help resolves outside the field", !!$("#server-help") && !$("#server-help").closest(".field"));
  ok("database-help resolves", !!$("#database-help"));
  ok("hints band is a sibling of the field grid", $("#server-help").closest(".field-hints").previousElementSibling.classList.contains("grid"));
  ok("labels still bound to controls", $("#server-input").labels.length === 1 && $("#database-input").labels.length === 1);

  // Behaviour: status rendering
  const items = d.querySelectorAll("#setup-status-list .status-item");
  ok("six status items rendered", items.length === 6, `got ${items.length}`);
  ok("every status item has a label and a badge", [...items].every(i => i.querySelector(".status-label") && i.querySelector(".status-badge")));
  ok("unchecked steps show the pending badge", [...items].filter(i => i.querySelector(".status-badge").textContent === "بررسی نشده").length === 6);
  ok("setup state is not fabricated as success", [...items].every(i => !i.className.includes("success")));

  // Behaviour: form operations still wired
  const btns = ["#test-button","#inspect-button","#provision-button","#save-button"].map(s => !!$(s));
  ok("all four action buttons exist", btns.every(Boolean));
  ok("buttons are inside the form", !!$("#connection-form #test-button"));

  // Behaviour: auth-mode switching still works
  const radios = d.querySelectorAll('input[name="authentication"]');
  ok("auth radios exist", radios.length === 2, `got ${radios.length}`);
  const sql = [...radios].find(r => /sql/i.test(r.value) || /sql/i.test(r.id));
  if (sql) {
    sql.checked = true;
    sql.dispatchEvent(new w.Event("change", { bubbles:true }));
    ok("SQL auth reveals the credentials block", $("#sql-credentials") && !$("#sql-credentials").hidden);
    const win = [...radios].find(r => r !== sql);
    win.checked = true;
    win.dispatchEvent(new w.Event("change", { bubbles:true }));
    ok("Windows auth hides the credentials block", $("#sql-credentials").hidden);
  }

  // Behaviour: password toggle
  const pwd = $("#password-input"), toggle = d.querySelector("[data-toggle-password]");
  ok("password toggle present", !!toggle);
  if (toggle) {
    pwd.type = "password"; toggle.click();
    ok("password toggle switches to text", pwd.type === "text", `type=${pwd.type}`);
  }

  // Behaviour: challenge parsed from the fragment (session logic untouched)
  ok("session delivered automatically from the fragment", $("#challenge-status").textContent.includes("به‌صورت خودکار"));
  ok("manual entry stays available but secondary", !!$(".manual-challenge") && $(".manual-challenge").tagName === "DETAILS");

  // Behaviour: clicking "test" issues a request and reports a result
  let called = 0, lastHeaders = null;
  const orig = w.fetch;
  w.fetch = (u, o) => { called++; lastHeaders = (o && o.headers) || null; return orig(u, o); };
  $("#server-input").value = "localhost\\SQLEXPRESS";
  $("#database-input").value = "VendorDb";
  $("#test-button").click();
  setTimeout(() => {
    ok("test button issues a network call", called >= 1, `calls=${called}`);
    ok("request carries the antiforgery token", !!lastHeaders && lastHeaders["X-CSRF-TOKEN"] === "local-token");
    ok("request carries the setup challenge", !!lastHeaders && lastHeaders["X-Faranou-Setup-Challenge"] === "AbCdEfGhIjKlMnOpQrStUv");
    ok("result area receives text", $("#result").textContent.trim().length > 0, JSON.stringify($("#result").textContent.slice(0,40)));
    const after = d.querySelectorAll("#setup-status-list .status-item");
    ok("successful test marks connection + access successful",
       after[0].className.includes("success") && after[1].className.includes("success"),
       after[0].className + " | " + after[1].className);
    const fails = results.filter(r => r[0] === "FAIL");
    for (const [s,n,e] of results) console.log(`${s}  ${n}${e ? "  [" + e + "]" : ""}`);
    console.log(`\n${results.length - fails.length}/${results.length} DOM checks passed`);
    process.exit(fails.length ? 1 : 0);
  }, 400);
}, 500);
