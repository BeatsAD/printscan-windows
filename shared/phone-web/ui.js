"use strict";
window.PhoneUI=(()=>{
  const $=id=>document.getElementById(id);
  const terminal=new Set(["succeeded","partial","failed","cancelled","expired","interrupted"]);
  const labels={pending:"等待接收",accepted:"已接收",preparing:"准备扫描",scanning:"扫描中",saving:"保存中",succeeded:"已完成",partial:"部分完成",failed:"扫描未完成",cancelled:"扫描已取消",expired:"请求已过期",interrupted:"任务已中断"};
  let bridge,authorized=false,state={jobs:[]},route=readRoute(),lastJobs="",routeVersion=0,preview=null,previewModule=null,headController=null,lastPreview=null;
  let currentJob=null,totalPages=0,previewBusy=false,restoreFocus=null,previewKey=null;
  const scrollPositions=new Map(),jobCache=new Map();
  function element(tag,cls,text){const n=document.createElement(tag);if(cls)n.className=cls;if(text!==undefined)n.textContent=text;return n;}
  function icon(name){const n=element("span","icon icon-"+name);n.setAttribute("aria-hidden","true");return n;}
  function readRoute(){
    const q=new URLSearchParams(location.search),screen=q.get("screen")||"scan";
    if(!["scan","history","preview","download"].includes(screen))return{screen:"scan"};
    const file=Number(q.get("file")||0),page=Number(q.get("page")||1),job=q.get("job")||"";
    return{screen,file,page,job,invalid:["preview","download"].includes(screen)&&(!job||!Number.isSafeInteger(file)||file<0||!Number.isSafeInteger(page)||page<1)};
  }
  function routeKey(r=route){return[r.screen,r.job||"",r.file||0,r.page||1].join(":");}
  function go(screen,data={},replace=false){
    scrollPositions.set(routeKey(),window.scrollY);
    const q=new URLSearchParams();if(screen!=="scan")q.set("screen",screen);
    if(["preview","download"].includes(screen)){q.set("job",data.job||route.job||"");q.set("file",String(data.file??route.file??0));if(screen==="preview")q.set("page",String(data.page??1));}
    history[replace?"replaceState":"pushState"](null,"",location.pathname+(q.toString()?"?"+q.toString():""));
    route=readRoute();renderRoute();
  }
  function stopFile(){
    routeVersion++;headController?.abort();headController=null;preview?.destroy();preview=null;previewKey=null;currentJob=null;totalPages=0;previewBusy=false;
    for(const id of ["preview-download","download-link"]){$(id).removeAttribute("href");$(id).removeAttribute("download");$(id).setAttribute("aria-disabled","true");}
    $("pdf-canvas").hidden=true;$("pdf-canvas").width=0;$("pdf-canvas").height=0;$("jpeg-preview").hidden=true;$("jpeg-preview").removeAttribute("src");
  }
  function setAuthorized(value){
    $("boot-panel").hidden=true;
    if(authorized===value)return;authorized=value;
    if(!value){stopFile();jobCache.clear();lastJobs="";$("preview-name").textContent="";$("download-name").textContent="";$("history-list").replaceChildren();$("tasks").replaceChildren();if($("choice-sheet").open)$("choice-sheet").close();}
    else renderRoute();
  }
  function resetForTicket(){setAuthorized(false);jobCache.clear();go("scan",{},true);}
  function renderRoute(){
    const reuse=authorized&&!route.invalid&&route.screen==="preview"&&preview?.ready&&previewKey===route.job+":"+route.file&&kind(currentJob?.files?.[route.file])==="PDF";
    if(!reuse)stopFile();
    for(const screen of ["scan","history","preview","download"])$("page-"+screen).hidden=route.screen!==screen;
    document.title={scan:"扫描",history:"扫描记录",preview:"文件预览",download:"下载文件"}[route.screen];
    if(authorized){
      renderJobs();
      if(reuse){lastPreview={job:route.job,file:route.file,page:route.page};preview.showPage(route.page);}
      else if(["preview","download"].includes(route.screen))openFileRoute();
    }
    window.scrollTo(0,scrollPositions.get(routeKey())||0);
  }
  function deviceName(){return state.device?.name||"电脑";}
  function update(next){
    state=next;
    if(!authorized&&$("pair-panel").hidden){$("boot-panel").hidden=false;$("boot-message").textContent="连接暂时中断，正在重试…";}
    if(state.device){
      const message=state.device.ready?"已连接":state.device.busy?"扫描中":state.device.message||"未就绪";
      $("device-status").textContent=deviceName()+" · "+message;
      $("history-device").textContent=deviceName();
    }
    const signature=JSON.stringify({jobs:state.jobs,requestKey:state.requestKey,submitting:state.submitting,cancellingJob:state.cancellingJob});
    if(signature!==lastJobs){lastJobs=signature;if(authorized)renderJobs();}
    if(currentJob){
      const fresh=state.jobs.find(j=>j.id===currentJob.id);
      if(fresh){currentJob=fresh;jobCache.set(fresh.id,fresh);}
    }
  }
  function formatTime(value){const date=new Date(value);return Number.isNaN(date.getTime())?"":date.toLocaleTimeString("zh-CN",{hour:"2-digit",minute:"2-digit",hour12:false});}
  function dateGroup(value){
    const d=new Date(value),today=new Date(),yesterday=new Date(today);yesterday.setDate(today.getDate()-1);
    const same=(a,b)=>a.getFullYear()===b.getFullYear()&&a.getMonth()===b.getMonth()&&a.getDate()===b.getDate();
    if(same(d,today))return"今天";if(same(d,yesterday))return"昨天";
    return Number.isNaN(d.getTime())?"更早":d.toLocaleDateString("zh-CN",{year:"numeric",month:"numeric",day:"numeric"});
  }
  function kind(file){return /\.pdf$/i.test(file?.name||"")?"PDF":"JPEG";}
  function jobRow(job,genericDocument=false){
    const hasFile=!!job.files?.length,active=!terminal.has(job.status),failed=["failed","partial","expired","interrupted"].includes(job.status);
    const row=element("button","job-row"+(hasFile?"":" inactive")+(failed?" error":"")+(job.status==="cancelled"?" cancelled-row":""));row.type="button";
    if(job.status==="cancelled"&&!hasFile){
      const wrapper=element("span","cancelled-icon");wrapper.append(icon("flatbed"));const badge=element("span","cancelled-badge");badge.append(icon("x"));wrapper.append(badge);row.append(wrapper);
    }else row.append(icon(hasFile?(!genericDocument&&kind(job.files[0])==="PDF"?"pdf":"document"):failed?"warning":"flatbed"));
    const content=element("div","job-content");
    content.append(element("p","job-title",hasFile?job.files[0].name:labels[job.status]||"处理中"));
    const meta=[formatTime(job.createdAt)];if(job.pages>0)meta.push(job.pages+" 页");if(hasFile||active)meta.push(labels[job.status]||"处理中");
    content.append(element("p","job-meta",meta.filter(Boolean).join(" · ")));row.append(content);
    if(hasFile){row.append(icon("chevron-right"));row.lastChild.classList.add("row-chevron");row.addEventListener("click",()=>go("preview",{job:job.id,file:0,page:1}));}
    else if(active){row.addEventListener("click",()=>go("scan"));}
    else {row.addEventListener("click",()=>{const old=row.nextSibling;if(old?.classList?.contains("job-detail")){old.remove();return;}const detail=element("p","job-detail",job.message||labels[job.status]);row.after(detail);});}
    return row;
  }
  function renderJobs(){
    const jobs=[...(state.jobs||[])].sort((a,b)=>new Date(b.createdAt)-new Date(a.createdAt));
    for(const job of jobs)jobCache.set(job.id,job);
    $("empty-tasks").hidden=jobs.length>0;const home=$("tasks");home.replaceChildren();
    if(state.requestKey&&!state.submitting){const retry=element("button","secondary","核对提交结果");retry.id="retry-submit";retry.addEventListener("click",()=>bridge.retrySubmit());home.append(retry);}
    if(jobs.length){const group=element("div","group");group.append(jobRow(jobs[0]));home.append(group);}
    const list=$("history-list");list.replaceChildren();if(!jobs.length){list.append(element("p","empty-state","暂无记录"));return;}
    let date="",group;
    for(const [index,job] of jobs.entries()){const next=dateGroup(job.createdAt);if(next!==date){date=next;list.append(element("h2","history-date",date));group=element("div","group");list.append(group);}group.append(jobRow(job,index>0));}
  }
  function fileURL(job,file){return"/api/jobs/"+encodeURIComponent(job.id)+"/files/"+file;}
  function errorMessage(e){return e?.message||"连接暂时中断，请稍后重试。";}
  async function resolveJob(id){
    if(jobCache.has(id))return jobCache.get(id);
    const version=routeVersion,job=await bridge.api("/api/jobs/"+encodeURIComponent(id));if(version===routeVersion&&authorized)jobCache.set(id,job);return job;
  }
  function previewFeedback(message,error=false){$("preview-feedback").textContent=message;$("preview-feedback").hidden=!message;$("preview-retry").hidden=!error;$("document-frame").setAttribute("aria-busy",String(!error&&!!message));}
  async function openFileRoute(){
    const version=routeVersion,requested={...route};
    $("preview-name").textContent="";$("download-name").textContent="";$("download-meta").textContent="";$("download-error").hidden=true;$("download-state").textContent="正在检查文件…";$("page-indicator").textContent="— / —";stepper();previewFeedback("正在加载…");
    try{
      if(requested.invalid)throw new Error("文件参数无效。");
      const job=await resolveJob(requested.job);if(version!==routeVersion)return;
      const file=job.files?.[requested.file];if(!file)throw new Error("扫描文件不可用。");
      currentJob=job;
      const type=kind(file),url=fileURL(job,requested.file);
      $("preview-name").textContent=file.name;$("download-name").textContent=file.name;
      $("download-meta").textContent=type+" · "+(type==="PDF"?job.pages||1:1)+" 页";
      for(const id of ["download-hero-icon","download-file-icon"])$(id).className="icon icon-"+(type==="PDF"?"pdf":"document");
      if(requested.screen==="preview"){
        if(!previewModule)previewModule=import("/pdf-preview.mjs").catch(e=>{previewModule=null;throw e;});
        previewModule.then(module=>type==="PDF"?module.preload():undefined).catch(()=>{});
      }
      headController=new AbortController();const response=await fetch(url,{method:"HEAD",credentials:"same-origin",cache:"no-store",signal:headController.signal});
      if(version!==routeVersion)return;
      if(response.status===401){bridge.expireSession();return;}
      if(!response.ok)throw new Error(response.status===404?"文件在电脑上不可用。":"暂时无法读取文件。");
      for(const id of ["preview-download","download-link"]){$(id).href=url+"?download=1";$(id).download=file.name;$(id).setAttribute("aria-disabled","false");}
      $("download-state").textContent="文件已就绪";
      if(requested.screen!=="preview")return;
      lastPreview={job:job.id,file:requested.file,page:requested.page};
      const module=await previewModule;if(version!==routeVersion)return;
      previewKey=job.id+":"+requested.file;
      preview=module.createPreview({canvas:$("pdf-canvas"),image:$("jpeg-preview"),frame:$("document-frame"),onState:result=>{
        if(version!==routeVersion)return;
        previewBusy=result.busy;
        if(result.unauthorized){bridge.expireSession();return;}
        if(result.error){previewFeedback(result.error,true);stepper();return;}
        totalPages=type==="PDF"?result.pages:job.files.length;
        $("page-indicator").textContent=(type==="PDF"?result.page:requested.file+1)+" / "+totalPages;
        previewFeedback(result.busy?"正在加载…":"");stepper();
      }});
      await preview.open(url,type,requested.page);
    }catch(e){
      if(version!==routeVersion||e.name==="AbortError")return;
      if(e.status===401){bridge.expireSession();return;}
      previewBusy=false;previewFeedback(errorMessage(e),true);$("download-state").textContent="文件不可用";$("download-error").textContent=errorMessage(e);$("download-error").hidden=false;stepper();
    }
  }
  function stepper(){const isPdf=kind(currentJob?.files?.[route.file])==="PDF",page=isPdf?route.page:(route.file||0)+1;$("previous-page").disabled=previewBusy||page<=1||!totalPages;$("next-page").disabled=previewBusy||page>=totalPages||!totalPages;}
  function turnPage(offset){if(!currentJob||previewBusy)return;const pdf=kind(currentJob.files[route.file])==="PDF";go("preview",{job:route.job,file:pdf?route.file:route.file+offset,page:pdf?route.page+offset:1},true);}
  const choices={resolution:{title:"清晰度",values:[["150","150 dpi"],["300","300 dpi"],["600","600 dpi"]]},color:{title:"色彩",values:[["color","彩色"],["gray","灰度"]]},format:{title:"格式",values:[["pdf","PDF"],["jpeg","JPEG"]]}};
  function updateSettings(){
    const saved={};for(const [key,definition]of Object.entries(choices)){const value=$(key).value;saved[key]=value;$(key+"-label").textContent=definition.values.find(v=>v[0]===value)?.[1]||value;}
    try{sessionStorage.setItem("scanSettings",JSON.stringify(saved));}catch(_){}
  }
  function openChoice(key,button){
    if(!choices[key])return;restoreFocus=button;$("choice-title").textContent=choices[key].title;$("choice-options").replaceChildren();
    for(const [value,label]of choices[key].values){const b=element("button","choice-option",label);b.type="button";b.setAttribute("aria-pressed",String($(key).value===value));if($(key).value===value)b.append(icon("check"));b.addEventListener("click",()=>{$(key).value=value;updateSettings();$("choice-sheet").close();});$("choice-options").append(b);}
    $("choice-sheet").showModal();
  }
  function init(app){
    bridge=app;state=app.getState();
    document.querySelectorAll("[data-go]").forEach(button=>button.addEventListener("click",()=>go(button.dataset.go)));
    document.querySelectorAll("[data-choice]").forEach(button=>button.addEventListener("click",()=>openChoice(button.dataset.choice,button)));
    $("close-choice").addEventListener("click",()=>$("choice-sheet").close());$("choice-sheet").addEventListener("close",()=>restoreFocus?.focus());
    $("choice-sheet").addEventListener("click",event=>{if(event.target===$("choice-sheet")){const b=event.target.getBoundingClientRect();if(event.clientY<b.top||event.clientX<b.left||event.clientX>b.right)event.target.close();}});
    try{const saved=JSON.parse(sessionStorage.getItem("scanSettings")||"{}");for(const key of Object.keys(choices))if(choices[key].values.some(v=>v[0]===saved[key]))$(key).value=saved[key];}catch(_){}updateSettings();
    $("previous-page").addEventListener("click",()=>turnPage(-1));$("next-page").addEventListener("click",()=>turnPage(1));$("preview-retry").addEventListener("click",()=>renderRoute());
    $("preview-download").addEventListener("click",event=>{if(event.currentTarget.getAttribute("aria-disabled")==="true"){event.preventDefault();return;}const target={job:route.job,file:route.file};setTimeout(()=>{if(authorized)go("download",target);},0);});
    $("back-to-preview").addEventListener("click",()=>go("preview",lastPreview?.job===route.job?lastPreview:{job:route.job,file:route.file,page:1}));
    window.addEventListener("popstate",()=>{scrollPositions.set(routeKey(),window.scrollY);route=readRoute();renderRoute();});
    let resizeTimer;window.addEventListener("resize",()=>{clearTimeout(resizeTimer);resizeTimer=setTimeout(()=>{if(authorized&&route.screen==="preview")preview?.resize();},120);});
    renderRoute();
  }
  return{init,update,setAuthorized,resetForTicket};
})();
