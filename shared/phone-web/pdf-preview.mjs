let libraryPromise;
async function library(){
  if(!libraryPromise)libraryPromise=import("/vendor/pdfjs/pdf.min.mjs?v=522ad2c83bc8a001").then(pdf=>{pdf.GlobalWorkerOptions.workerSrc="/vendor/pdfjs/pdf.worker.min.mjs?v=b4c8353ded0d88d2";return pdf;}).catch(e=>{libraryPromise=null;throw e;});
  return libraryPromise;
}
export function preload(){return library();}
export function createPreview({canvas,image,frame,onState}){
  let destroyed=false,generation=0,loadingTask=null,document=null,renderTask=null,abort=new AbortController(),objectURL=null,currentPage=1,type=null,url=null;
  const state=(data)=>{if(!destroyed)onState(data);};
  async function render(page){
    const version=++generation;state({busy:true,page,pages:document?.numPages||1});
    try{
      if(!Number.isSafeInteger(page)||page<1||page>document.numPages)throw new Error("页码超出文档范围。");
      const previous=renderTask;previous?.cancel();if(previous)try{await previous.promise;}catch(_){}
      if(destroyed||version!==generation)return;
      const pdfPage=await document.getPage(page);if(destroyed||version!==generation)return;
      const original=pdfPage.getViewport({scale:1});
      const scale=Math.min(frame.clientWidth/original.width,frame.clientHeight/original.height),viewport=pdfPage.getViewport({scale});
      const density=Math.min(window.devicePixelRatio||1,2,Math.sqrt(4000000/(viewport.width*viewport.height)));
      canvas.width=Math.max(1,Math.floor(viewport.width*density));canvas.height=Math.max(1,Math.floor(viewport.height*density));canvas.style.width=viewport.width+"px";canvas.style.height=viewport.height+"px";
      const task=pdfPage.render({canvasContext:canvas.getContext("2d"),viewport,transform:density!==1?[density,0,0,density,0,0]:null});renderTask=task;await task.promise;
      if(destroyed||version!==generation)return;canvas.hidden=false;image.hidden=true;currentPage=page;state({busy:false,page,pages:document.numPages});
    }catch(e){if(!destroyed&&version===generation&&e.name!=="RenderingCancelledException")state({busy:false,unauthorized:e.status===401,error:e.message?.includes("页码")?e.message:"文档预览失败，可下载原文件查看。"});}
  }
  async function open(nextURL,nextType,page=1){
    url=nextURL;type=nextType;currentPage=page;state({busy:true,page,pages:1});
    try{
      if(type==="PDF"){
        const pdf=await library();if(destroyed)return;
        loadingTask=pdf.getDocument({url,withCredentials:true,isEvalSupported:false,useWasm:false,disableFontFace:true,cMapUrl:"/vendor/pdfjs/cmaps/",cMapPacked:true,standardFontDataUrl:"/vendor/pdfjs/standard_fonts/",wasmUrl:"/vendor/pdfjs/wasm/",isOffscreenCanvasSupported:false});
        document=await loadingTask.promise;if(destroyed)return;
        if(page>document.numPages)throw new Error("页码超出文档范围。");await render(page);
      }else{
        const response=await fetch(url,{credentials:"same-origin",signal:abort.signal});if(destroyed)return;
        if(response.status===401){state({busy:false,unauthorized:true});return;}
        if(!response.ok)throw new Error("图片在电脑上不可用。");
        const blob=await response.blob();if(destroyed)return;objectURL=URL.createObjectURL(blob);
        image.src=objectURL;await image.decode();if(destroyed)return;image.hidden=false;canvas.hidden=true;state({busy:false,page:1,pages:1});
      }
    }catch(e){
      if(!destroyed&&e.name!=="AbortError")state({busy:false,unauthorized:e.status===401,error:e.message?.includes("页码")?e.message:"文档预览失败，可下载原文件查看。"});
    }
  }
  function destroy(){destroyed=true;generation++;abort.abort();renderTask?.cancel();loadingTask?.destroy()?.catch(()=>{});if(objectURL)URL.revokeObjectURL(objectURL);canvas.hidden=true;image.hidden=true;image.removeAttribute("src");}
  return{open,destroy,showPage:render,get ready(){return !destroyed&&!!document;},resize:()=>{if(!destroyed&&document)render(currentPage);}};
}
