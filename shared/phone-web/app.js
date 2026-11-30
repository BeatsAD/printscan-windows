"use strict";
const $ = (id) => document.getElementById(id);
const terminal = new Set(["succeeded","partial","failed","cancelled","expired","interrupted"]);
const labels = {pending:"等待电脑接收",accepted:"电脑已接收",preparing:"正在准备扫描",scanning:"正在扫描",saving:"正在保存",succeeded:"扫描完成",partial:"已保留部分页面",failed:"扫描未完成",cancelled:"扫描已取消",expired:"请求已过期",interrupted:"任务已中断"};
let device = null, jobs = [], submitting = false, requestKey = null, pairTicket = null, pairing = null, pollTimer = null;
let lastRenderSignature = "", pairDeadline = 0, pairVersion = 0, pairMessage = "", cancellingJob = null;
try {
  const fragment = new URLSearchParams(location.hash.slice(1));
  pairTicket = fragment.get("ticket");
  history.replaceState(null,"",location.pathname+(location.search||""));
  const saved = sessionStorage.getItem("scanPending");
  if (saved) requestKey = JSON.parse(saved);
} catch (_) {}
function notice(message) { $("notice").textContent = message || ""; $("notice").hidden = !message; }
async function api(path, options = {}) {
  const headers = Object.assign({"X-Scan-Request":"1"},options.headers || {});
  if (options.body) headers["Content-Type"] = "application/json";
  const response = await fetch(path,Object.assign({credentials:"same-origin",cache:"no-store"},options,{headers,signal:AbortSignal.timeout(12000)}));
  const data = await response.json().catch(() => ({}));
  if (!response.ok) { const e = new Error(data.error || "连接暂时中断，请稍后重试。"); e.status = response.status; throw e; }
  return data;
}
function showPair(message) {
  if(window.PhoneUI)window.PhoneUI.setAuthorized(false);
  $("pair-panel").hidden = false; $("scan-panel").hidden = true;
  if (message) pairMessage = message;
  $("pair-message").textContent = pairMessage || "请在电脑应用中开启“手机远程扫描”，用手机相机扫描配对二维码。";
  $("pair-form").hidden = !pairTicket || !!pairing;
}
// Reusing a tab changes only the fragment. Ignore responses from the previous pairing.
window.addEventListener("hashchange", () => {
  const next = new URLSearchParams(location.hash.slice(1)).get("ticket");
  if (!next) return;
  pairVersion++; pairTicket = next; pairing = null;
  history.replaceState(null, "", location.pathname+(location.search||""));
  $("pair-button").disabled = false; notice("");
  if(window.PhoneUI)window.PhoneUI.resetForTicket();
  showPair("给手机起个名字，再到电脑上确认一次配对。");
});
function updateStart() {
  const active = jobs.find((j) => !terminal.has(j.status));
  const cancelling = active && (active.cancelRequested || cancellingJob === active.id);
  $("start-button").disabled = active ? !!cancelling : submitting || !!requestKey || !device || !device.ready;
  $("start-button").firstElementChild.textContent = active ? (cancelling ? "正在请求取消…" : "取消扫描") : submitting ? "正在提交…" : (requestKey ? "核对提交结果" : "开始扫描");
  $("start-button").lastElementChild.textContent = active ? "×" : "↗";
  $("start-hint").textContent = active ? (labels[active.status] || "正在扫描") + (active.pages > 0 ? " · 已收到 " + active.pages + " 页" : "") : requestKey ? "提交结果尚未确认，请使用下方按钮重试核对。" : (device && device.ready ? "扫描文件自动保存到电脑" : "等待电脑与扫描仪就绪");
  $("device-status").textContent = device ? device.message : "连接暂时中断，正在重试…";
  $("start-hint").hidden = !active && !requestKey && !!device && device.ready;
  if(window.PhoneUI)window.PhoneUI.update({device,jobs,submitting,requestKey,cancellingJob});
  $("device-dot").classList.toggle("ready",!!device && device.ready);
}
async function cancelJob(job) {
  if (job.cancelRequested || cancellingJob === job.id) return;
  cancellingJob = job.id; notice(""); renderJobs(); updateStart();
  try { await api("/api/jobs/" + job.id + "/cancel", {method:"POST"}); await refresh(); }
  catch(e) { notice(e.message); }
  finally { cancellingJob = null; renderJobs(); updateStart(); }
}
function node(tag, className, text) { const e=document.createElement(tag); if(className)e.className=className;if(text!==undefined)e.textContent=text;return e; }
function renderJobs() {
  const signature=JSON.stringify({jobs,requestKey,submitting,cancellingJob});
  if(signature===lastRenderSignature)return;
  lastRenderSignature=signature;
  if(window.PhoneUI)window.PhoneUI.update({device,jobs,submitting,requestKey,cancellingJob});
}
async function refresh() {
  if (document.hidden || pairing || pairTicket) return;
  const version=pairVersion;
  try {
    const data=await api("/api/device");
    if(version!==pairVersion || pairing || pairTicket)return;
    pairMessage="";device=data.device;jobs=data.jobs||[];
    $("pair-panel").hidden=true;$("scan-panel").hidden=false;
    if(window.PhoneUI)window.PhoneUI.setAuthorized(true);
    renderJobs();updateStart();
  } catch(e) {
    if(version!==pairVersion || pairing || pairTicket)return;
    if(e.status===401){showPair();return;}
    device=null;updateStart();
  }
}
function parameters() {const data=new FormData($("scan-form"));return {source:data.get("source"),color:data.get("color"),resolution:Number(data.get("resolution")),format:data.get("format"),paperSize:"A4"};}
async function submitParameters(p,key) {
  if(submitting)return;
  submitting=true;requestKey={key,parameters:p};
  try{sessionStorage.setItem("scanPending",JSON.stringify(requestKey));}catch(_){}
  notice("");updateStart();
  try {
    await api("/api/jobs",{method:"POST",headers:{"Idempotency-Key":key},body:JSON.stringify(p)});
    requestKey=null;sessionStorage.removeItem("scanPending");
    await refresh();
  } catch(e) {
    // Explicit rejection is safe to retry as a new action. A transport timeout is ambiguous.
    if(e.status && e.status<500){requestKey=null;try{sessionStorage.removeItem("scanPending");}catch(_){}}
    notice(e.message);
  } finally {submitting=false;renderJobs();updateStart();}
}
$("scan-form").addEventListener("submit",(e)=>{
  e.preventDefault();
  const active=jobs.find((j)=>!terminal.has(j.status));
  if(active)cancelJob(active);
  else submitParameters(parameters(),crypto.randomUUID());
});
$("pair-form").addEventListener("submit",async(e)=>{
  e.preventDefault();$("pair-button").disabled=true;notice("");
  const version=++pairVersion;
  try {
    const result=await api("/api/pairings",{method:"POST",body:JSON.stringify({ticket:pairTicket,name:$("phone-name").value})});
    if(version!==pairVersion)return;
    pairing=result;
    pairDeadline=Date.now()+120000;
    pairTicket=null;showPair("请在电脑应用中确认这部手机的配对请求。");
    pollPairing();
  }catch(err){if(version!==pairVersion)return;notice(err.message);$("pair-button").disabled=false;}
});
async function pollPairing(){
  const current=pairing;
  if(!current)return;
  try{
    const result=await api("/api/pairings/"+current.id,{headers:{"X-Pairing-Claim":current.claim}});
    if(pairing!==current)return;
    if(result.status==="approved"){pairing=null;await refresh();return;}
    if(result.status==="rejected"){pairing=null;showPair("电脑已拒绝配对。需要使用时请重新扫码。");return;}
    setTimeout(()=>{if(pairing===current)pollPairing();},1500);
  }catch(e){
    if(pairing!==current)return;
    if((!e.status||e.status>=500)&&Date.now()<pairDeadline){
      $("pair-message").textContent="连接暂时中断，正在核对配对结果…";
      setTimeout(()=>{if(pairing===current)pollPairing();},2000);
    }else{pairing=null;showPair(e.message);}
  }
}
document.addEventListener("visibilitychange",()=>{if(!document.hidden){if(pairing)pollPairing();else refresh();}});
window.ScanApp={
  api,refresh,cancelJob,
  getState:()=>({device,jobs,submitting,requestKey,cancellingJob}),
  expireSession:()=>showPair(),
  retrySubmit:()=>requestKey&&submitParameters(requestKey.parameters,requestKey.key),
  notice
};
if(window.PhoneUI)window.PhoneUI.init(window.ScanApp);
if(pairTicket)showPair("给手机起个名字，再到电脑上确认一次配对。");
else refresh();
pollTimer=setInterval(()=>{if(!pairTicket)refresh();},1500);
