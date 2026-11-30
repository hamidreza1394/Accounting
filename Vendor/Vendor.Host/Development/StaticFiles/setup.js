import { createSetupState, parseChallengeFragment } from "./database-setup-state.mjs";

const form=document.querySelector("#connection-form");
const testButton=document.querySelector("#test-button");
const inspectButton=document.querySelector("#inspect-button");
const provisionButton=document.querySelector("#provision-button");
const saveButton=document.querySelector("#save-button");
const result=document.querySelector("#result");
const sourceNotice=document.querySelector("#source-notice");
const savedSection=document.querySelector("#saved-section");
const deleteButton=document.querySelector("#delete-button");
const deleteConfirm=document.querySelector("#delete-confirm");
const deleteConfirmYes=document.querySelector("#delete-confirm-yes");
const deleteCancel=document.querySelector("#delete-cancel");
const challengeInput=document.querySelector("#challenge-input");
const challengeStatus=document.querySelector("#challenge-status");
const challengeSection=document.querySelector("#challenge-section");
const statusList=document.querySelector("#setup-status-list");
const trustWarning=document.querySelector("#trust-warning");
const stagesPanel=document.querySelector("#stages-panel");
const stageList=document.querySelector("#stage-list");
const inspectionPanel=document.querySelector("#inspection-panel");
const runtimePanel=document.querySelector("#runtime-panel");
const nextStepPanel=document.querySelector("#next-step-panel");
let requestToken="";
const setupState=createSetupState();
let canSave=false;
let setupOnly=true;
let autoChallenge="";
let challengeSource="missing";

const stageNames={connection:"اعتبارسنجی اتصال",test:"آزمون اتصال",inspect:"بازرسی سرور و دیتابیس",createDatabase:"ایجاد دیتابیس",migrate:"اعمال Migrationها",runtimeIdentity:"هویت Runtime کم‌اختیار",verify:"بررسی آمادگی"};
const stateNames={pending:"در انتظار",running:"در حال اجرا",success:"انجام شد",skipped:"رد شد",failed:"ناموفق"};
const statusNames={unchecked:"بررسی نشده",checking:"در حال بررسی",success:"موفق",failed:"ناموفق",action:"نیازمند اقدام"};
const statusLabels={connection:"ارتباط با SQL Server",access:"اعتبارسنجی دسترسی",database:"وضعیت دیتابیس",schema:"ساختار و Migration",runtime:"حساب Runtime",saved:"ذخیره اتصال"};

async function api(path,options={}) {
  const response=await fetch(path,{credentials:"same-origin",cache:"no-store",...options});
  const body=await response.json().catch(()=>({}));
  return {response,body};
}
function challenge(){return challengeInput.value.trim()||autoChallenge;}
function challengeIsReady(){return setupOnly===false||challenge()!=="";}
function guardHeaders(challengeValue=challenge()){
  return {"Content-Type":"application/json","X-CSRF-TOKEN":requestToken,"X-Faranou-Setup-Challenge":challengeValue};
}
function showResult(text,ok){result.className="result "+(ok?"success":"error");result.textContent=text;}
function showError(body,fallback){
  const tracking=body&&body.trackingId?` (شناسه پیگیری: ${body.trackingId})`:"";
  showResult((body&&body.message?body.message:fallback)+tracking,false);
}
function requireChallenge(){
  if(challengeIsReady())return true;
  showResult("نشست راه‌اندازی دریافت نشده است؛ صفحه را از کنسول Vendor باز کنید یا کد کنسول را در بخش «ورود دستی» وارد کنید.",false);
  return false;
}
function guardRefusal(body){
  showResult("عملیات رد شد: نشست راه‌اندازی معتبر نیست (ممکن است فرآیند Vendor دوباره اجرا شده و نشست قبلی منقضی شده باشد) یا گاردهای امنیتی کامل نشد. صفحه را دوباره باز کنید.",false);
}
function renderSetupStatus(){
  if(!statusList)return;
  const status=setupState.getSetupStatus();
  statusList.replaceChildren(...Object.keys(statusLabels).map(key=>{
    const item=document.createElement("li");
    item.className="status-item "+status[key];
    const label=document.createElement("span");label.className="status-label";label.textContent=statusLabels[key];
    const badge=document.createElement("span");badge.className="status-badge";badge.textContent=statusNames[status[key]]||status[key];
    item.append(label,badge);
    return item;
  }));
}
function updateChallengeStatus(){
  if(!challengeStatus)return;
  challengeStatus.className="challenge-status "+challengeSource;
  challengeStatus.textContent=challengeSource==="auto"
    ?"نشست راه‌اندازی به‌صورت خودکار دریافت شد؛ نیازی به کپی کد از کنسول نیست."
    :challengeSource==="manual"
    ?"کد نشست به‌صورت دستی وارد شده است."
    :"نشست خودکار دریافت نشد؛ صفحه را از کنسول Vendor باز کنید یا کد کنسول را در بخش «ورود دستی» وارد کنید.";
}
function renderStages(stages){
  stagesPanel.hidden=false;
  stageList.replaceChildren(...(stages||[]).map(stage=>{
    const item=document.createElement("li");
    item.className="stage "+stage.state;
    const title=document.createElement("div");title.className="stage-title";
    const name=document.createElement("span");name.textContent=stageNames[stage.key]||stage.key;
    const state=document.createElement("span");state.className="state";state.textContent=stateNames[stage.state]||stage.state;
    title.append(name,state);
    item.append(title);
    if(stage.message&&(stage.state==="failed"||stage.state==="running"||stage.state==="skipped")){
      const message=document.createElement("p");message.textContent=stage.message;item.append(message);
    }
    return item;
  }));
}
function renderInspection(body){
  inspectionPanel.hidden=false;
  const rows=[
    ["نسخهٔ SQL Server",body.serverVersion],
    ["دیتابیس مقصد",body.databaseExists?"موجود است":"ساخته نشده است"],
    ["نشانهٔ مالکیت Vendor",body.ownershipMarkerValid?"معتبر":"ناموجود/نامعتبر"],
    ["تاریخچهٔ Migration",body.historyTableExists?"موجود است":"ناموجود"],
    ["Migrationهای اعمال‌شده",body.appliedMigrationsCount],
    ["Migrationهای باقی‌مانده",body.pendingMigrationsCount],
    ["Login Runtime",body.runtimeLoginExists?"موجود است":"ساخته نشده است"],
    ["جدول‌های کاربر",body.userTableCount]
  ];
  const list=document.createElement("dl");
  rows.forEach(([label,value])=>{
    const term=document.createElement("dt");term.textContent=label;
    const detail=document.createElement("dd");detail.textContent=String(value);
    list.append(term,detail);
  });
  const title=document.createElement("h2");title.textContent="نتیجهٔ بازرسی";
  const summary=document.createElement("p");summary.textContent=body.message||"";
  inspectionPanel.replaceChildren(title,list,summary);
}
function applyProvisionStatus(body){
  const byKey={};(body.stages||[]).forEach(stage=>{byKey[stage.key]=stage.state;});
  setupState.setSetupStatus("connection",byKey.connection==="success"?"success":byKey.connection==="failed"?"failed":"unchecked");
  setupState.setSetupStatus("access",byKey.test==="success"?"success":byKey.test==="failed"?"failed":"unchecked");
  setupState.setSetupStatus("database",byKey.createDatabase==="success"||byKey.createDatabase==="skipped"?"success":byKey.createDatabase==="failed"?"failed":"unchecked");
  setupState.setSetupStatus("schema",byKey.migrate==="success"||byKey.migrate==="skipped"?"success":byKey.migrate==="failed"?"failed":"unchecked");
  setupState.setSetupStatus("runtime",byKey.runtimeIdentity==="success"||byKey.verify==="success"?"success":byKey.runtimeIdentity==="failed"||byKey.verify==="failed"?"failed":"unchecked");
  if(body.savedToCredentialManager===true)setupState.setSetupStatus("saved","success");
  renderSetupStatus();
}
async function loadPageState() {
  const token=await api("/api/development/database-setup/antiforgery");
  requestToken=token.body.requestToken||"";
  const {body}=await api("/api/development/database-setup/status");
  canSave=body.canSave===true;
  setupOnly=body.setupOnly!==false;
  savedSection.hidden=body.savedInWindowsCredentialManager!==true;
  if(setupOnly===false&&challengeSection)challengeSection.hidden=true;
  if(body.savedInWindowsCredentialManager===true)setupState.setSetupStatus("saved","success");
  if(!canSave) {
    sourceNotice.hidden=false;
    sourceNotice.textContent=body.source==="environment"
      ?"اتصال از متغیر محیطی می‌آید؛ تغییر آن باید در تنظیمات اجرای Visual Studio انجام شود و ذخیرهٔ اتصال Runtime انجام نمی‌شود."
      :"اتصال از تنظیمات برنامه می‌آید؛ این صفحه برای جلوگیری از نادیده‌گرفته‌شدن مقدار ذخیره، ذخیره یا حذف را غیرفعال کرده است.";
  }
  renderSetupStatus();
  syncActionButtons();
}
function signature() {
  const data=new FormData(form);
  return JSON.stringify([...data.entries()].map(([key,value])=>[key,key==="password"||key==="runtimePassword"?"provided":value]));
}
function syncActionButtons() {
  const busy=setupState.isBusy();
  testButton.disabled=busy||setupState.isTestInFlight()||testButton.dataset.loading==="1";
  inspectButton.disabled=busy||setupState.isTestInFlight()||setupState.isInspectionInFlight()||inspectButton.dataset.loading==="1";
  provisionButton.disabled=busy||provisionButton.dataset.loading==="1";
  saveButton.disabled=busy||!setupState.canSave(signature(),canSave)||saveButton.dataset.loading==="1";
  deleteButton.disabled=busy||!canSave||deleteButton.dataset.loading==="1";
  if(deleteConfirmYes)deleteConfirmYes.disabled=busy||!canSave||deleteConfirmYes.dataset.loading==="1";
}
function setButtonLoading(button,loading){
  if(loading){
    button.dataset.original=button.textContent;
    button.textContent="در حال اجرا…";
    button.dataset.loading="1";
  } else {
    button.textContent=button.dataset.original||button.textContent;
    delete button.dataset.loading;
  }
  syncActionButtons();
}
function setFormBusy(busy) {
  form.querySelectorAll("input,select,textarea").forEach(control=>{control.disabled=busy;});
  syncActionButtons();
}
function provisioningPayload() {
  const data=new FormData(form);
  return {
    server:data.get("server"),database:data.get("database"),
    authentication:data.get("authentication"),username:data.get("username"),
    password:data.get("password"),trustServerCertificate:data.has("trustServerCertificate"),
    runtimeUsername:data.get("runtimeUsername")||null,runtimePassword:data.get("runtimePassword")||null
  };
}
function applyAuthMode(){
  const mode=document.querySelector('input[name="authentication"]:checked').value;
  document.querySelector("#sql-credentials").hidden=mode!=="sql";
  if(mode!=="sql"){
    // SQL secrets must not linger in the DOM when SQL authentication is not selected.
    form.querySelector('input[name="username"]').value="";
    form.querySelector('input[name="password"]').value="";
  }
  setupState.invalidateTest();
  setupState.invalidateSetupStatus(["connection","access","database","schema","runtime"]);
  renderSetupStatus();
  syncActionButtons();
}
document.querySelectorAll('input[name="authentication"]').forEach(input=>input.addEventListener("change",applyAuthMode));
form.addEventListener("input",()=>{
  setupState.invalidateTest();
  setupState.invalidateSetupStatus(["connection","access","database","schema","runtime"]);
  renderSetupStatus();
  syncActionButtons();
});
document.querySelectorAll("[data-toggle-password]").forEach(button=>button.addEventListener("click",()=>{
  const target=document.querySelector(button.dataset.togglePassword);
  if(!target)return;
  const show=target.type==="password";
  target.type=show?"text":"password";
  button.textContent=show?"پنهان کردن":"نمایش";
  button.setAttribute("aria-pressed",String(show));
}));
const trustCheckbox=form.querySelector('input[name="trustServerCertificate"]');
if(trustCheckbox&&trustWarning){
  trustCheckbox.addEventListener("change",()=>{trustWarning.hidden=!trustCheckbox.checked;});
}
challengeInput.addEventListener("input",()=>{
  challengeSource=challengeInput.value.trim()?"manual":(autoChallenge?"auto":"missing");
  updateChallengeStatus();
});
testButton.addEventListener("click",async()=>{
  if(!requireChallenge()||setupState.isBusy())return;
  const testSignature=signature();
  const payload=provisioningPayload();
  const token=setupState.beginTest(testSignature);
  if(!token)return;
  setupState.setSetupStatus("connection","checking");
  setupState.setSetupStatus("access","checking");
  renderSetupStatus();
  setButtonLoading(testButton,true);
  result.className="result";result.textContent="در حال آزمون اتصال…";
  try {
    const {response,body}=await api("/api/development/database-setup/test",{
      method:"POST",headers:guardHeaders(),body:JSON.stringify(payload)
    });
    const outcome=setupState.completeTest(token,signature(),response.ok&&body.success===true);
    if(outcome==="stale")return;
    if(response.status===403){guardRefusal(body);setupState.setSetupStatus("connection","failed");setupState.setSetupStatus("access","failed");renderSetupStatus();return;}
    if(outcome==="passed"){
      setupState.setSetupStatus("connection","success");
      setupState.setSetupStatus("access","success");
      setupState.setSetupStatus("database",body.databaseExists===true?"success":"action");
      result.textContent=body.message||"اتصال برقرار شد.";
      result.className="result success";
    } else {
      setupState.setSetupStatus("connection","failed");
      setupState.setSetupStatus("access","failed");
      setupState.setSetupStatus("database","unchecked");
      showError(body,"آزمون اتصال انجام نشد.");
    }
    renderSetupStatus();
  } catch {
    const outcome=setupState.completeTest(token,signature(),false);
    if(outcome!=="stale"){
      setupState.setSetupStatus("connection","failed");
      setupState.setSetupStatus("access","failed");
      renderSetupStatus();
      showResult("آزمون اتصال ممکن نشد؛ اتصال صفحه به برنامه بررسی شود و دوباره تلاش کنید.",false);
    }
  } finally {
    setButtonLoading(testButton,false);
  }
});
form.addEventListener("submit",async event=>{
  event.preventDefault();
  if(!requireChallenge())return;
  const payload=provisioningPayload();
  const challengeValue=challenge();
  if(!setupState.beginProvisioning())return;
  setFormBusy(true);
  setButtonLoading(provisionButton,true);
  result.className="result";result.textContent="راه‌اندازی هفت‌مرحله‌ای در حال اجرا است؛ این عملیات دیتابیس و هویت Runtime را می‌سازد…";
  stagesPanel.hidden=false;stageList.replaceChildren();
  runtimePanel.hidden=true;
  nextStepPanel.hidden=true;
  try {
    const token=await api("/api/development/database-setup/provision-token");
    if(!token.response.ok){showResult("دریافت نشست یک‌بارمصرف راه‌اندازی ممکن نشد؛ دوباره تلاش کنید.",false);return;}
    const {response,body}=await api("/api/development/database-setup/provision",{
      method:"POST",
      headers:{...guardHeaders(challengeValue),"X-Faranou-Setup-Token":token.body.token||""},
      body:JSON.stringify(payload)
    });
    if(response.status===403){guardRefusal(body);renderStages([]);return;}
    renderStages(body.stages);
    applyProvisionStatus(body);
    const ok=response.ok&&body.success===true;
    if(ok){
      result.textContent=body.message||"راه‌اندازی کامل شد.";
      result.className="result success";
    } else {
      showError(body,"راه‌اندازی ناموفق بود؛ مراحل بالا را بررسی کنید.");
    }
    if(ok&&body.runtimeUsername){
      runtimePanel.hidden=false;
      nextStepPanel.hidden=false;
      document.querySelector("#runtime-username").textContent="نام کاربری Runtime: "+body.runtimeUsername;
      const passwordWrap=document.querySelector("#runtime-password-wrap");
      passwordWrap.hidden=!body.generatedPassword;
      if(body.generatedPassword)document.querySelector("#runtime-password").textContent=body.generatedPassword;
      document.querySelector("#runtime-saved").textContent=body.savedToCredentialManager===true
        ?"اتصال Runtime برای کاربر فعلی در Windows Credential Manager ذخیره شد؛ برای اعمال، Vendor را دوباره اجرا کنید."
        :"اتصال Runtime ذخیره نشد؛ در حالت پیکربندی محیطی، اتصال Runtime باید در همان منبع تنظیم شود.";
    }
  } catch {
    // Transport failure: the outcome is genuinely unknown — some stages may have completed.
    showResult("نتیجهٔ راه‌اندازی نامشخص است؛ احتمالاً برخی مراحل روی سرور کامل شده‌اند. قبل از هر تلاش دوباره، با «بازرسی سرور و دیتابیس» وضعیت را بررسی کنید.",false);
  } finally {
    setupState.endProvisioning();
    setFormBusy(false);
    setButtonLoading(provisionButton,false);
  }
});
inspectButton.addEventListener("click",async()=>{
  if(!requireChallenge()||setupState.isBusy())return;
  const inspectToken=setupState.beginInspection();
  if(!inspectToken)return;
  const payload=provisioningPayload();
  setupState.setSetupStatus("connection","checking");
  setupState.setSetupStatus("access","checking");
  renderSetupStatus();
  setButtonLoading(inspectButton,true);
  result.className="result";result.textContent="در حال بازرسی سرور و دیتابیس…";
  inspectionPanel.hidden=true;runtimePanel.hidden=true;
  try {
    const {response,body}=await api("/api/development/database-setup/inspect",{
      method:"POST",headers:guardHeaders(),body:JSON.stringify(payload)
    });
    const outcome=setupState.completeInspection(inspectToken,response.ok&&body.success===true);
    // A response for inputs the operator has already changed must not overwrite
    // the panel or a newer inspection's state.
    if(outcome==="stale")return;
    if(response.status===403){guardRefusal(body);setupState.setSetupStatus("connection","failed");setupState.setSetupStatus("access","failed");renderSetupStatus();return;}
    renderStages(body.stages);
    if(outcome==="passed"){
      setupState.setSetupStatus("connection","success");
      setupState.setSetupStatus("access","success");
      setupState.setSetupStatus("database",body.databaseExists?"success":"action");
      setupState.setSetupStatus("schema",body.databaseExists?(body.pendingMigrationsCount>0?"action":"success"):"unchecked");
      setupState.setSetupStatus("runtime",body.runtimeLoginExists?"success":"action");
      renderSetupStatus();
      renderInspection(body);
      result.textContent=body.message||"بازرسی کامل شد.";
      result.className="result success";
    } else {
      // A failed inspection must not present its stage values as database facts.
      setupState.setSetupStatus("connection","failed");
      setupState.setSetupStatus("access","failed");
      setupState.setSetupStatus("database","unchecked");
      setupState.setSetupStatus("schema","unchecked");
      setupState.setSetupStatus("runtime","unchecked");
      renderSetupStatus();
      showError(body,"بازرسی ناموفق بود؛ اتصال و دسترسی هویت پیکربندی بررسی شود.");
    }
  } catch {
    const outcome=setupState.completeInspection(inspectToken,false);
    if(outcome!=="stale"){
      setupState.setSetupStatus("connection","failed");
      setupState.setSetupStatus("access","failed");
      renderSetupStatus();
      showResult("بازرسی ممکن نشد؛ اتصال صفحه به برنامه بررسی شود و دوباره تلاش کنید.",false);
    }
  } finally {
    // Transport errors, exceptions and stale responses must never leave the
    // inspection lock engaged; release it here so Inspect can run again.
    setupState.endInspection();
    setButtonLoading(inspectButton,false);
  }
});
saveButton.addEventListener("click",async()=>{
  if(!requireChallenge())return;
  const saveSignature=signature();
  if(!setupState.beginSave(saveSignature,canSave))return;
  const payload=provisioningPayload();
  setFormBusy(true);
  setButtonLoading(saveButton,true);
  result.className="result";result.textContent="اتصال دوباره بررسی و ذخیره می‌شود…";
  try {
    const {response,body}=await api("/api/development/database-setup/save",{
      method:"POST",headers:guardHeaders(),body:JSON.stringify(payload)
    });
    if(response.status===403){guardRefusal(body);return;}
    if(response.ok){
      result.textContent=body.message||"ذخیره شد.";
      result.className="result success";
      savedSection.hidden=false;
      setupState.setSetupStatus("saved","success");
      renderSetupStatus();
    } else {
      showError(body,"ذخیره انجام نشد.");
    }
  } catch {
    showResult("ذخیرهٔ اتصال ممکن نشد؛ وضعیت Credential Manager را دوباره بررسی کنید.",false);
  } finally {
    setupState.endSave();
    setFormBusy(false);
    setButtonLoading(saveButton,false);
  }
});
deleteButton.addEventListener("click",()=>{
  if(!requireChallenge()||setupState.isBusy())return;
  // Destructive-looking action is always behind an inline confirmation that names
  // exactly what is removed and states that the SQL database is kept.
  deleteConfirm.hidden=false;
  deleteButton.disabled=true;
  deleteConfirmYes.focus();
});
deleteCancel.addEventListener("click",()=>{
  deleteConfirm.hidden=true;
  syncActionButtons();
});
deleteConfirmYes.addEventListener("click",async()=>{
  if(!setupState.beginDelete())return;
  setFormBusy(true);
  setButtonLoading(deleteConfirmYes,true);
  try {
    const {response,body}=await api("/api/development/database-setup/saved",{
      method:"DELETE",headers:{"X-CSRF-TOKEN":requestToken,"X-Faranou-Setup-Challenge":challenge()}
    });
    if(response.status===403){guardRefusal(body);return;}
    if(response.ok){
      result.textContent=body.message||"حذف شد.";
      result.className="result success";
      savedSection.hidden=true;
      setupState.setSetupStatus("saved","unchecked");
      renderSetupStatus();
    } else {
      showError(body,"حذف انجام نشد.");
    }
  } catch {
    showResult("حذف اتصال ذخیره‌شده ممکن نشد؛ وضعیت Credential Manager را دوباره بررسی کنید.",false);
  } finally {
    deleteConfirm.hidden=true;
    setupState.endDelete();
    setFormBusy(false);
    setButtonLoading(deleteConfirmYes,false);
  }
});
// Auto-delivered setup session: the Vendor process opens this page with the challenge
// in the URL fragment. Consume it into memory and strip it from the address bar so it
// never lands in history, logs or Referer headers.
const fragmentChallenge=parseChallengeFragment(window.location.hash);
if(fragmentChallenge){
  autoChallenge=fragmentChallenge;
  challengeSource="auto";
  window.history.replaceState(null,"",window.location.pathname+window.location.search);
}
updateChallengeStatus();
loadPageState();
