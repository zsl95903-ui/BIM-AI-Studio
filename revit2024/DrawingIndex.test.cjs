const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os');
const {calibrate,inspect,readIndex}=require('./DrawingIndex.cjs');
test('explicit span and non-authorizing result',()=>{
 const row={gapsPt:[50,100]};
 assert.throws(()=>calibrate(row,0));
 assert.deepEqual(calibrate(row,300).stationsMm,[0,100,300]);
 assert.equal(calibrate(row,300).readyForWrite,false);
});
test('bounded offline drawing reads',t=>{
 const dir=fs.mkdtempSync(path.join(os.tmpdir(),'bim31-'));
 const key='a'.repeat(64)+'-1',raw=path.join(dir,key+'.jsonl');
 const manifest=path.join(dir,'manifest.json');
 t.after(()=>{fs.unlinkSync(raw);fs.unlinkSync(manifest);fs.rmdirSync(dir)});
 fs.writeFileSync(manifest,JSON.stringify([{key}]));
 const summary=path.join(dir,key+'.json');
 fs.writeFileSync(summary,JSON.stringify({axisCandidates:[{gapsPt:[10,20]}]}));
 try{
   const request={key,axisRow:0,confirmedSpanMm:9000};
   assert.deepEqual(readIndex(dir,request).stationsMm,[0,3000,9000]);
   for(const extra of [{axisRow:-1},{axisRow:5},{confirmedSpanMm:null},{region:[0,0,1,1]}])assert.throws(()=>readIndex(dir,{...request,...extra}));
 }finally{fs.unlinkSync(summary)}
 fs.writeFileSync(raw,'{"kind":"page"}');
 assert.throws(()=>inspect(raw),/Incomplete/);
 const rows=[{kind:'page',height:1000},...Array.from({length:2},(_,i)=>({kind:'text',text:String(i),box:[1,1,3,3]})),{kind:'end',angles:[]}];
 fs.writeFileSync(raw,rows.map(x=>JSON.stringify(x)).join('\n'));
 for(const args of [{key:'../x'},{key,region:[2,2,1,1]},{limit:201},{offset:-1},{region:[]}] )assert.throws(()=>readIndex(dir,args));
 const opts={key,region:[0,0,5,5],limit:1};
 assert.equal(readIndex(dir,opts).next,1);
 assert.equal(readIndex(dir,{...opts,offset:1}).items[0].text,'1');
 assert.equal(readIndex(dir,{key,region:[6,6,7,7]}).total,0);
});
