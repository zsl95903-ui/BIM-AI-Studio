'use strict';
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const readline = require('node:readline');
const net = require('node:net');
const path = require('node:path');

async function main() {
  let reads=0; const received = []; let hostId=0, percent = 0, changed = false;
  const server = net.createServer(socket => {
    let incoming = '';
    socket.setEncoding('utf8');
    socket.on('data', chunk => {
      incoming += chunk;
      if (!incoming.includes('\n')) return;
      const request = JSON.parse(incoming);
      received.push(request);
      const response = request.action==='query_model'&&request.modelQuery.elementIds ? {ok:true,result:{items:request.modelQuery.elementIds.map(id=>({id,exists:true}))}}
        :request.reference?.arguments?.categoryName==='mockWalls'?{ok:true,result:{data:{count:134,elements:Array.from({length:50},(_,i)=>({elementId:i+1})),cache_id:'abc'}}}
        :request.reference?.arguments?.cacheId==='abc'?{ok:true,result:{data:{items:Array.from({length:84},(_,i)=>({elementId:51+i}))}}}
        :request.action === 'context'
        ? { ok: true, context: { document: { documentToken: 'doc-mock' } } }
        : request.action==='elements' && request.elementIds[0]===771 ? (++reads===1?{ok:false,code:'host_busy'}:{ok:true,result:{documentToken:'doc-mock',elements:[
            {id:771,exists:true,category:'结构柱',locationMm:{x:0,y:0,z:0}},
            {id:772,exists:true,category:'结构基础',locationMm:{x:0,y:0,z:-1600},type:'WKZ1'}
          ]}})
        : request.action === 'reference_catalog'
          ? { ok: true, result: { tools: [
              { name: 'create_roof_profile', description: 'roof', schema: { type: 'object' }, approvalRequired: true },
              { name: 'get_all_roofs', description: 'roof', schema: { type: 'object' }, approvalRequired: false },
              { name: 'temporary_view_control', description: 'isolate', schema: { type: 'object' }, approvalRequired: true }
            ] } }
          : request.reference?.tool==='inspect_window_cut'?{ok:true,result:{windowId:9,hostId,widthMm:900,heightMm:1200,hostBlockedPercent:0}}
          : request.reference?.tool==='estimate_window_opening'?{ok:true,result:{windowId:9,wallId:10,centerMm:changed && received.at(-2)?.reference?.tool==='find_aligned_walls'?50:0,widthMm:900,heightMm:1200,bottomMm:0,topMm:1200}}
          : request.reference?.tool==='find_aligned_walls'?{ok:true,result:{sourceWallId:10,rows:[{wallId:10,segment:{estimatedBlockedPercent:percent}}]}}
          : request.action === 'reference_read' ? { ok: true, result: { count: 2 } }
          : ['stage','stage_plan','reference_stage'].includes(request.action) ? { ok: true, jobId: 'job-mock', state: 'queued' }
          : { ok: false, code: 'job_not_found', error: 'no job' };
      socket.write(JSON.stringify(response) + '\n');
    });
  });
  await new Promise((resolve, reject) => {
    server.once('error', reject);
    server.listen('\\\\.\\pipe\\BimBatch2024.' + process.pid, resolve);
  });
  const child = spawn(process.execPath, [path.join(__dirname, 'Revit2024.Mcp.cjs'), '--pid', String(process.pid)],
    { stdio: ['pipe', 'pipe', 'inherit'], windowsHide: true, env: { ...process.env, BIMBATCH_REFERENCE_FILTER: 'roof' } });
  const replies = readline.createInterface({ input: child.stdout })[Symbol.asyncIterator]();
  let sequence = 0;
  const emit = message => child.stdin.write(JSON.stringify({ jsonrpc: '2.0', ...message }) + '\n');
  async function call(method, params) {
    const id = ++sequence;
    emit({ id, method, params });
    const reply = await replies.next();
    assert(!reply.done);
    const packet = JSON.parse(reply.value);
    assert.equal(packet.id, id);
    return packet;
  }
  try {
    assert.equal((await call('initialize', { protocolVersion: '2025-06-18' })).result.protocolVersion, '2025-06-18');
    emit({ method: 'notifications/initialized' });
    assert((await call('tools/list')).result.tools.some(tool => tool.name === 'revit2024_stage_batch'));
    assert.equal((await call('tools/call', { name: 'revit2024_context', arguments: {} }))
      .result.structuredContent.context.document.documentToken, 'doc-mock');
    const parameters = { documentToken: 'doc-mock', requestId: 'job-1', batch: {
      batchId: 'A', rows: [{ key: '1', level: '标高 1', family: '测试', x: 0, y: 0 }] } };
    assert.equal((await call('tools/call', { name: 'revit2024_stage_batch', arguments: parameters })).result.structuredContent.jobId, 'job-mock');
    assert.deepEqual(received.at(-1), { ...parameters, action: 'stage', protocol: '1.0' });
    const planArgs = { documentToken: 'doc-mock', requestId: 'plan-1', plan: { planId: 'P', steps: [{ key: 'L', op: 'create_level', name: '楼层', elevationM: 3 }] } };
    assert.equal((await call('tools/call', { name: 'revit2024_stage_native_plan', arguments: planArgs })).result.structuredContent.jobId, 'job-mock');
    assert.deepEqual(received.at(-1), { ...planArgs, action: 'stage_plan', protocol: '1.0' });
    assert.equal((await call('tools/call', { name: 'revit2024_job_status', arguments: { jobId: 'missing' } })).result.isError, true);
    const checkPairs=async pairs=>(await call('tools/call',{name:'revit2024_foundation_audit',arguments:{documentToken:'doc-mock',pairs}})).result;
    const pair={columnId:771,foundationId:772};
    assert.equal((await checkPairs([pair])).structuredContent.review,0);
    assert.equal(reads,2);
    assert.equal((await checkPairs([pair,pair])).isError,true);
    assert.equal((await checkPairs([{...pair,expectedType:'WKZ2'}])).structuredContent.review,1);
    const audit = async (windowId=9)=>(await call('tools/call',{name:'revit2024_window_audit',arguments:{documentToken:'doc-mock',windowId}})).result;
    const start=received.length;
    assert.equal((await audit()).structuredContent.status,'estimated_clear');
    percent=80;assert.deepEqual((await audit()).structuredContent.blocked,[10]);
    percent=null;assert.equal((await audit()).structuredContent.status,'incomplete');
    hostId=10;assert.equal((await audit()).structuredContent.status,'estimated_clear');percent=0;
    changed=true;assert.equal((await audit()).isError,true);
    assert.equal((await audit(-1)).isError,true);
    assert.equal(received.length-start,17);
    assert(received.slice(start).every(x=>x.action==='reference_read' && x.documentToken==='doc-mock'));
    const tools = (await call('tools/list')).result.tools;
    for(const action of ['agent_preview','agent_share','agent_ask','agent_poll','agent_stop'])assert(tools.some(tool=>tool.name==='revit2024_'+action));
    await call('tools/call',{name:'revit2024_agent_ask',arguments:{documentToken:'doc-mock',requestId:'diag',query:'只读检查'}});
    assert.equal(received.at(-1).action,'agent_ask');
    assert(tools.some(tool => tool.name === 'revit2024_reference_catalog'));
    assert(tools.some(tool => tool.name === 'revit2024_reference_stage'));
    assert(tools.some(tool => tool.name === 'revit2024_ref_create_roof_profile' && tool.inputSchema.required.includes('requestId')));
    assert(tools.some(tool => tool.name === 'revit2024_ref_get_all_roofs' && !tool.inputSchema.required.includes('requestId')));
    const roof = { documentToken: 'doc-mock', requestId: 'roof-1', arguments: { levelId: 5 } };
    assert.equal((await call('tools/call', { name: 'revit2024_ref_create_roof_profile', arguments: roof }))
      .result.structuredContent.jobId, 'job-mock');
    assert.deepEqual(received.at(-1), { action: 'reference_stage', protocol: '1.0', documentToken: 'doc-mock',
      requestId: 'roof-1', reference: { tool: 'create_roof_profile', arguments: { levelId: 5 } } });
    const query = { documentToken: 'doc-mock', arguments: {} };
    assert.equal((await call('tools/call', { name: 'revit2024_ref_get_all_roofs', arguments: query }))
      .result.structuredContent.result.count, 2);
    assert.deepEqual(received.at(-1), { action: 'reference_read', protocol: '1.0', documentToken: 'doc-mock',
      reference: { tool: 'get_all_roofs', arguments: {} } });
    const statusArgs = { documentToken: 'doc-mock', arguments: { action: 'QUERY_STATUS' } };
    assert.equal((await call('tools/call', { name: 'revit2024_ref_temporary_view_control', arguments: statusArgs })).result.isError, false);
    assert.equal(received.at(-1).action, 'reference_read');
    const writeArgs = { documentToken: 'doc-mock', arguments: { action: 'RESET' } };
    assert.equal((await call('tools/call', { name: 'revit2024_ref_temporary_view_control', arguments: writeArgs })).result.isError, true);
    assert.equal((await call('tools/call', { name: 'revit2024_ref_temporary_view_control', arguments: { ...writeArgs, requestId: 'reset' } })).result.isError, false);
    assert.equal(received.at(-1).action, 'reference_stage');
    const multi=await call('tools/call',{name:'revit2024_query_model',arguments:{documentToken:'doc-mock',modelQuery:{tool:'get_element_geometry',categoryName:'mockWalls'}}});
    assert.equal(multi.result.structuredContent.result.items[133].id,134);
    assert.equal(multi.result.structuredContent.result.requests,4);
    console.log('PASS: MCP stdio, discovery, native forwarding and reference read/write routing');
  } finally {
    child.stdin.end();
    server.close();
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
