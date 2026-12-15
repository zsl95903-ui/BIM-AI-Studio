#!/usr/bin/env node
'use strict';
// Offline. No network, no Revit calls. Input is one worker page per file.
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),cp=require('node:child_process');
const round=n=>Math.round(n*1000)/1000;
function inspect(file,box){
 const rows=fs.readFileSync(file,'utf8').trim().split(/\r?\n/).map(line=>JSON.parse(line));
 const page=rows[0],stats=rows.at(-1);
 if(page.kind!=='page'||stats.kind!=='end')throw Error('Incomplete worker stream');
 const groups=new Map(),regions=[],hits=[];
 for(const p of rows){
   if(p.kind==='text'){if(box&&intersects(p.box,box))hits.push(p);continue}
   if(p.kind!=='path')continue;
   const pts=p.cmds.flatMap(c=>c.slice(1));if(!pts.length)continue;
   let left=Infinity,right=-Infinity,bottom=Infinity,top=-Infinity;
   for(const [x,y] of pts){left=Math.min(x,left);right=Math.max(x,right);bottom=Math.min(y,bottom);top=Math.max(y,top)}
   if(box&&intersects([left,bottom,right,top],box))hits.push(p);
   const size=right-left;
   if(size<page.height*.004||size>page.height*.05||Math.abs(top-bottom-size)>size*.03||!/^MCCCCZ?$/.test(p.cmds.map(c=>c[0]).join('')))continue;
   let x=(left+right)/2,y=(bottom+top)/2;
   if(p.cmds.slice(0,5).some(c=>Math.abs(Math.hypot(c.at(-1)[0]-x,c.at(-1)[1]-y)-size/2)>size*.025))continue;
   const key=Math.round(size);if(!groups.has(key))groups.set(key,[]);
   groups.get(key).push({sub:p.sub,x:round(x),y:round(y)});
 }
 if(box)return {page,box,count:hits.length,hits};
 const candidates=[];
 for(const [diameter,cs] of groups){
   if(cs.length<6)continue;
   for(const deg of [...new Set(stats.angles.flatMap(a=>[a,(a+90)%180]))]){
     const t=deg*Math.PI/180,u=Math.cos(t),v=Math.sin(t);
     const sorted=cs.map(p=>({...p,s:round(p.x*u+p.y*v),n:p.y*u-p.x*v})).sort((a,b)=>a.n-b.n);
     for(let i=0;i<sorted.length;){
       let j=i+1;while(j<sorted.length&&sorted[j].n-sorted[i].n<Math.max(1,diameter*.045))j++;
       const markers=sorted.slice(i,j).sort((a,b)=>a.s-b.s).filter((p,k,a)=>!k||p.s-a[k-1].s>diameter*.55);i=j;
       if(markers.length<3)continue;
       const gaps=markers.slice(1).map((p,k)=>round(p.s-markers[k].s));
       candidates.push({diameter,rowAngle:deg,axisAngle:(deg+90)%180,gapsPt:gaps,markers:markers.map(({sub,x,y})=>({sub,x,y}))});
     }
   }
 }
 return {page,stats,requiresCalibration:true,axisCandidates:candidates.sort((a,b)=>b.markers.length-a.markers.length)};
}
function intersects(a,b){return a[0]<=b[2]&&a[2]>=b[0]&&a[1]<=b[3]&&a[3]>=b[1]}
function index(dir,dest,exe){
 fs.mkdirSync(dest,{recursive:true});
 const entries=[];
 for(const name of fs.readdirSync(dir).filter(n=>/\.pdf$/i.test(n)).sort()){
   const pdf=path.resolve(dir,name),hash=crypto.createHash('sha256').update(fs.readFileSync(pdf)).update(fs.readFileSync(exe)).digest('hex');
   let pages=1;
   for(let n=1;n<=pages;n++){
     const key=hash+'-'+n,raw=path.join(dest,key+'.jsonl'),summary=path.join(dest,key+'.json');
     if(!fs.existsSync(summary)||!fs.existsSync(raw)){
       const tmp=raw+'.'+process.pid+'.tmp';const fd=fs.openSync(tmp,'w');
       let proc;try{proc=cp.spawnSync(exe,[pdf,'--vectors',String(n)],{stdio:['ignore',fd,'pipe'],windowsHide:true,timeout:90000})}finally{fs.closeSync(fd)}
       if(proc.status!==0)throw Error(name+' '+(proc.error||proc.stderr.toString()));
       const data=inspect(tmp);fs.renameSync(tmp,raw);fs.writeFileSync(summary,JSON.stringify(data));
     }
     const d=JSON.parse(fs.readFileSync(summary,'utf8'));pages=d.page.pages||1;
     entries.push({name,key,page:n,lines:d.stats.lineCount,curves:d.stats.curves,words:d.stats.words,images:d.page.images,angles:d.stats.angles,rows:d.axisCandidates.length});
   }
 }
 fs.writeFileSync(path.join(dest,'manifest.json'),JSON.stringify(entries,null,2));return entries;
}
function calibrate(row,spanMm){
 if(!(spanMm>0&&Number.isFinite(spanMm)))throw Error('Supply a confirmed full span in mm.');
 const mmPerPt=spanMm/row.gapsPt.reduce((a,b)=>a+b,0);let sum=0;
 return {...row,mmPerPt,stationsMm:[0,...row.gapsPt.map(g=>round(sum+=g*mmPerPt))],confirmedSpanMm:spanMm,readyForWrite:false};
}
if(require.main===module){
 const [cmd,file,...a]=process.argv.slice(2);
 let result;
 if(cmd==='index')result=index(file,a[0],path.resolve(__dirname,'AttachmentWorker/BimBatch2024.Attachments.exe'));
 else if(cmd==='region'){const box=a.map(Number);if(box.length!==4||!box.every(Number.isFinite)||box[0]>=box[2]||box[1]>=box[3])throw Error('invalid bounds');result=inspect(file,box)}
 else if(cmd==='calibrate')result=calibrate(JSON.parse(fs.readFileSync(file)).axisCandidates[Number(a[0])],Number(a[1]));
 else if(cmd==='inspect')result=inspect(file);
 else throw Error('index <pdfdir> <outdir> | inspect <jsonl> | region <jsonl> left bottom right top | calibrate <summary.json> rowIndex spanMm');
 console.log(JSON.stringify(result));
}
module.exports={inspect,index,calibrate};

function readIndex(dir,{key,region,axisRow,confirmedSpanMm,offset=0,limit=50}){
 const scale=axisRow!==undefined||confirmedSpanMm!==undefined;
 if(scale&&(!key||region!==undefined||!Number.isSafeInteger(axisRow)||axisRow<0||!Number.isFinite(confirmedSpanMm)||confirmedSpanMm<=0))throw Error('Supply page key, zero-based axisRow and confirmedSpanMm without region');
 if(!Number.isInteger(offset)||offset<0||!Number.isInteger(limit)||limit<1||limit>200)throw Error('Invalid page range');
 const manifest=JSON.parse(fs.readFileSync(path.join(dir,'manifest.json'),'utf8'));
 let items=manifest,meta={kind:'pages'};
 if(key!==undefined){
   if(typeof key!=='string'||!(/^[a-f0-9]{64}-[1-9][0-9]*$/).test(key)||!manifest.some(p=>p.key===key))throw Error('Unknown page');
   const base=path.join(dir,key);
   if(region!==undefined){
     if(!Array.isArray(region)||region.length!==4||!region.every(Number.isFinite)||region[0]>=region[2]||region[1]>=region[3])throw Error('Invalid region');
     const data=inspect(base+'.jsonl',region);
     items=data.hits;meta={kind:'pathsAndText',page:data.page,region};
   }else{
     const data=JSON.parse(fs.readFileSync(base+'.json','utf8'));
     if(scale){
       const row=data.axisCandidates[axisRow];
       if(!row||!row.gapsPt?.length||!row.gapsPt.every(g=>Number.isFinite(g)&&g>0))throw Error('Invalid axis row');
       return {ok:true,kind:'calibratedRow',key,axisRow,...calibrate(row,confirmedSpanMm),requiresIndependentCheck:true};
     }
     items=data.axisCandidates;meta={kind:'axisCandidates',page:data.page,stats:data.stats};
   }
 }else if(region!==undefined)throw Error('Page key required');
 return {ok:true,...meta,key,readyForWrite:false,total:items.length,offset,next:offset+limit<items.length?offset+limit:null,items:items.slice(offset,offset+limit)};
}
module.exports.readIndex=readIndex;
