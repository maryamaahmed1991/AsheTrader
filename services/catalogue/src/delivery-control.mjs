// Durable control and confirmed checkpoints outlive the live peer mailbox.
// They never execute gameplay, infer a stopped peer, or release active reservations.
const itemKey=x=>`${x.ItemId}:${x.HighQuality}`;
const emptyControl=orderId=>({order_id:orderId,revision:0,run_id:null,job_id:null,
 stop_requested_at:null,stop_requested_by:null,stop_payload:null,host_stopped_at:null,guest_stopped_at:null,
 progress_sequence:0,progress_at:null,progress_receipt:null,progress_uncertain:0,last_uncertain_progress:null,events:'[]'});
export function controlView(row,state) {
 return {orderId:row.order_id,state,runId:row.run_id,jobId:row.job_id,
  stopRequestedAt:row.stop_requested_at,stopRequestedBy:row.stop_requested_by,
  stop:row.stop_payload?JSON.parse(row.stop_payload):null,hostStoppedAt:row.host_stopped_at,guestStoppedAt:row.guest_stopped_at,
  progress:row.progress_receipt?{sequence:row.progress_sequence,updatedAt:row.progress_at,receipt:row.progress_receipt,hasUncertain:!!row.progress_uncertain}:null,
  lastUncertainProgress:row.last_uncertain_progress?JSON.parse(row.last_uncertain_progress):null,
  events:JSON.parse(row.events)};
}
export async function readControl(db,order) {
 return controlView(await db.prepare('SELECT * FROM transfer_control WHERE order_id=?').bind(order.id).first()??emptyControl(order.id),order.state);
}
export async function attachControls(db,rows,view) {
 if(!rows.length)return [];
 const controls=(await db.prepare('SELECT * FROM transfer_control WHERE order_id IN (SELECT value FROM json_each(?))').bind(JSON.stringify(rows.map(r=>r.id))).all()).results;
 const byId=new Map(controls.map(r=>[r.order_id,r]));
 return rows.map(r=>({...view(r),control:byId.has(r.id)?controlView(byId.get(r.id),r.state):null}));
}
function uuid(value,fail) {
 if(typeof value!=='string'||!/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/.test(value)||value==='00000000-0000-0000-0000-000000000000')fail(400,'Invalid delivery identity.');
 return value;
}
function identity(x,order,current,fail) {
 const run=uuid(x.runId,fail),job=uuid(x.jobId,fail);
 if(job!==order.id)fail(409,'The job does not belong to this delivery.');
 if(current.run_id&&(current.run_id!==run||current.job_id!==job))fail(409,'This delivery is already bound to a different run.');
 current.run_id=run;current.job_id=job;
}
function event(current,now,kind,side,detail) {
 const events=JSON.parse(current.events),sequence=(events.at(-1)?.sequence??0)+1;
 events.push({sequence,at:now,kind,side,detail});current.events=JSON.stringify(events.slice(-40));
}
function statusEvent(current,now,status,fail) {
 if(status==null)return;
 if(!status||!['working','waiting','recovering','attention'].includes(status.kind)||typeof status.detail!=='string'||!status.detail.trim()||status.detail.length>240||/[\x00-\x1f\x7f]/.test(status.detail))fail(400,'Invalid delivery status.');
 const detail=status.detail.trim();
 // Only compact, user-facing status belongs here, never raw diagnostics or credentials.
 if(/https?:\/\/|bearer\s|(?:token|secret|password|credential)\s*[:=]|[a-f0-9]{48,}/i.test(detail))fail(400,'Delivery status must not contain credentials or URLs.');
 const previous=JSON.parse(current.events).findLast(e=>['working','waiting','recovering','attention'].includes(e.kind));
 if(previous?.kind===status.kind&&(previous.detail===detail||Date.parse(now)-Date.parse(previous.at)<30000))return;
 event(current,now,status.kind,'host',detail);
}
function receipt(value,order,runId,fail) {
 if(typeof value!=='string'||!value||value.length>100000)fail(400,'Invalid delivery checkpoint.');
 let parsed;try{parsed=JSON.parse(value);}catch{fail(400,'Invalid delivery checkpoint.');}
 if(!parsed||parsed.Id!==runId||!Array.isArray(parsed.Items)||parsed.Items.length>50)fail(400,'The checkpoint must identify its run and confirmed item totals.');
 const requested=JSON.parse(order.items),seen=new Set();
 for(const i of parsed.Items) {
  const wanted=requested.find(w=>w.itemId===i?.ItemId&&w.highQuality===i?.HighQuality),key=itemKey(i??{});
  if(!wanted||seen.has(key)||!Number.isSafeInteger(i.Delivered)||i.Delivered<0||i.Delivered>wanted.quantity)fail(400,'Invalid confirmed delivery quantity.');
  seen.add(key);
 }
 return parsed;
}
function monotonic(previous,next,fail) {
 if(!previous)return;
 for(const before of JSON.parse(previous).Items) {
  const after=next.Items.find(i=>itemKey(i)===itemKey(before));
  if((after?.Delivered??0)<before.Delivered)fail(409,'Confirmed delivery quantities cannot decrease.');
 }
}
// Validated mutations create their own row. Invalid requests never leave an empty
// row that could prevent a legacy client from settling a real delivery.
const writeControl=(db,c,nonce,state)=>db.prepare(`INSERT INTO transfer_control
 (order_id,revision,mutation_id,run_id,job_id,stop_requested_at,stop_requested_by,stop_payload,host_stopped_at,guest_stopped_at,
 progress_sequence,progress_at,progress_receipt,progress_uncertain,last_uncertain_progress,events)
 SELECT ?,1,?,?,?,?,?,?,?,?,?,?,?,?,?,? WHERE EXISTS(SELECT 1 FROM transfer_orders WHERE id=? AND state=?)
 ON CONFLICT(order_id) DO UPDATE SET revision=transfer_control.revision+1,mutation_id=excluded.mutation_id,
 run_id=excluded.run_id,job_id=excluded.job_id,stop_requested_at=excluded.stop_requested_at,stop_requested_by=excluded.stop_requested_by,
 stop_payload=excluded.stop_payload,host_stopped_at=excluded.host_stopped_at,guest_stopped_at=excluded.guest_stopped_at,
 progress_sequence=excluded.progress_sequence,progress_at=excluded.progress_at,progress_receipt=excluded.progress_receipt,
 progress_uncertain=excluded.progress_uncertain,last_uncertain_progress=excluded.last_uncertain_progress,events=excluded.events
 WHERE transfer_control.revision=?`)
 .bind(c.order_id,nonce,c.run_id,c.job_id,c.stop_requested_at,c.stop_requested_by,c.stop_payload,c.host_stopped_at,c.guest_stopped_at,
  c.progress_sequence,c.progress_at,c.progress_receipt,c.progress_uncertain,c.last_uncertain_progress,c.events,c.order_id,state,c.revision);
const mutationGuard='EXISTS(SELECT 1 FROM transfer_control WHERE order_id=? AND mutation_id=?)';

export async function deliveryControl(request,db,order,action,host,h) {
 const {reply,fail,body}=h,now=new Date().toISOString(),side=host?'host':'guest';
 if(action==='control'&&request.method==='GET')return reply(await readControl(db,order));
 if(request.method!=='POST')fail(405,'Method not allowed.');
 if(!['progress','stop','stopped'].includes(action))fail(404,'Not found.');
 const x=await body(request);
 if(!x||typeof x!=='object'||Array.isArray(x))fail(400,'Invalid delivery control.');
 if(action==='progress'&&!host)fail(403,'Only the supplier can publish confirmed delivery progress.');
 // Compare-and-swap prevents overlapping checkpoints or stop/finish races from
 // overwriting an acknowledgment. Every side effect shares the successful nonce.
 for(let attempt=0;attempt<5;attempt++) {
  order=await db.prepare('SELECT * FROM transfer_orders WHERE id=?').bind(order.id).first();
  const current=await db.prepare('SELECT * FROM transfer_control WHERE order_id=?').bind(order.id).first()??emptyControl(order.id);
  if(!['queued','active'].includes(order.state)) {
   if(action==='stop'||action==='stopped')return reply(controlView(current,order.state));
   fail(409,'This delivery is already settled.');
  }
  const before=JSON.stringify(current);let cancel=false;
  if(action==='progress') {
   if(order.state!=='active')fail(409,'The delivery has not started.');
   identity(x,order,current,fail);
   if(!Number.isSafeInteger(x.sequence)||x.sequence<1||typeof x.hasUncertain!=='boolean')fail(400,'Invalid delivery checkpoint sequence.');
   const next=receipt(x.receipt,order,current.run_id,fail);
   if(x.sequence<current.progress_sequence)fail(409,'A newer delivery checkpoint is already saved.');
   if(x.sequence===current.progress_sequence) {
    if(x.receipt!==current.progress_receipt||Number(x.hasUncertain)!==current.progress_uncertain)fail(409,'Checkpoint sequence already used.');
    return reply(controlView(current,order.state));
   }
   monotonic(current.progress_receipt,next,fail);
   statusEvent(current,now,x.status,fail);
   if(!current.progress_receipt)event(current,now,'run-started','host','Supplier run recorded.');
   if(!(current.progress_receipt&&JSON.parse(current.progress_receipt).Items.some(i=>i.Delivered>0))&&next.Items.some(i=>i.Delivered>0))event(current,now,'delivery-confirmed','host','Confirmed delivered items saved.');
   if(x.hasUncertain&&!current.progress_uncertain)event(current,now,'movement-uncertain','host','Some movement is unconfirmed and is not included in billable quantities.');
   if(!x.hasUncertain&&current.progress_uncertain)event(current,now,'movement-reconciled','host','The supplier reconciled the previously uncertain movement.');
   current.progress_sequence=x.sequence;current.progress_at=now;current.progress_receipt=x.receipt;current.progress_uncertain=x.hasUncertain?1:0;
   if(x.hasUncertain)current.last_uncertain_progress=JSON.stringify({sequence:x.sequence,updatedAt:now,receipt:x.receipt,hasUncertain:true});
  } else if(action==='stop') {
   if(x.notStarted!==undefined&&typeof x.notStarted!=='boolean')fail(400,'Invalid stop intent.');
   if(!host&&(x.runId!=null||x.jobId!=null||x.peerId!=null||x.commands!=null||x.notStarted))fail(403,'Only the supplier can bind the ended run.');
   if(x.notStarted) {
    if(!host||current.run_id||current.progress_receipt||current.stop_payload)fail(409,'A recorded run must be stopped by both clients.');
    cancel=true;
   }
   if(!current.stop_requested_at) {
    current.stop_requested_at=now;current.stop_requested_by=side;
    event(current,now,'stop-requested',side,'Stop requested. Active stock remains reserved until both clients stop.');
   }
   if(order.state==='queued')cancel=true;
   if(x.runId!=null||x.jobId!=null||x.peerId!=null||x.commands!=null) {
    if(cancel)fail(409,'An unstarted delivery has no ended run to bind.');
    identity(x,order,current,fail);
    if(uuid(x.peerId,fail)!==order.guest_peer||!Array.isArray(x.commands)||x.commands.length>32)fail(400,'Invalid stop target or commands.');
    const commands=x.commands.map(c=>uuid(c,fail)).sort();
    if(new Set(commands).size!==commands.length)fail(400,'Duplicate stop command.');
    const payload=JSON.stringify({runId:current.run_id,jobId:current.job_id,peerId:order.guest_peer,commands});
    if(current.stop_payload&&current.stop_payload!==payload)fail(409,'This delivery already has a different stop record.');
    if(!current.stop_payload) {current.stop_payload=payload;event(current,now,'stop-bound','host','Ended run and its pending commands saved for the recipient.');}
   }
   if(cancel)event(current,now,'cancelled',side,'Delivery cancelled before any run started.');
  } else {
   if(!current.stop_requested_at||!current.stop_payload)fail(409,'Wait for the supplier to record the ended run before acknowledging it.');
   identity(x,order,current,fail);
   const field=host?'host_stopped_at':'guest_stopped_at';
   if(!current[field]) {current[field]=now;event(current,now,'client-stopped',side,host?'Supplier confirmed its local actions stopped.':'Recipient confirmed its local actions stopped.');}
  }
  if(JSON.stringify(current)===before)return reply(controlView(current,order.state));
  const nonce=crypto.randomUUID(),statements=[writeControl(db,current,nonce,order.state)];
  if(cancel)statements.push(db.prepare(`UPDATE transfer_orders SET state='cancelled',ended_at=? WHERE id=? AND state IN ('queued','active') AND ${mutationGuard}`).bind(now,order.id,order.id,nonce));
  if(action==='stop')statements.push(db.prepare(`DELETE FROM transfer_messages WHERE order_id=? AND ${mutationGuard} AND json_extract(payload,'$.kind') NOT IN ('end-job','job-ended','pause','heartbeat')`).bind(order.id,order.id,nonce));
  const result=await db.batch(statements);
  if(result[0].meta.changes)return reply(controlView(current,cancel?'cancelled':order.state));
 }
 fail(409,'Delivery control changed concurrently. Refresh and retry.');
}

// Legacy deliveries retain the old finish contract. Once a durable control
// exists, a terminal receipt must preserve all confirmed checkpoint quantities.
export async function finishControlledDelivery(db,order,value,now,fail) {
 for(let attempt=0;attempt<5;attempt++) {
  const current=await db.prepare('SELECT * FROM transfer_control WHERE order_id=?').bind(order.id).first();
  const latest=await db.prepare('SELECT * FROM transfer_orders WHERE id=?').bind(order.id).first();
  if(latest.state==='completed')return true;
  if(latest.state!=='active')fail(409,'Request is not active.');
  if(current?.stop_requested_at&&(!current.stop_payload||!current.host_stopped_at||!current.guest_stopped_at))fail(409,'Both clients must confirm the ended run has stopped before settlement.');
  if(current&&!current.run_id)fail(409,'Record this delivery run before settling it.');
  if(current) {
   const parsed=receipt(value,latest,current.run_id,fail);monotonic(current.progress_receipt,parsed,fail);
   event(current,now,'settled','host','Final receipt saved. Only confirmed delivered quantities can be invoiced.');
  }
  const nonce=crypto.randomUUID();
  // A concurrent first stop/checkpoint must win against a stale legacy finish.
  const guard=current?mutationGuard:"EXISTS(SELECT 1 FROM transfer_orders WHERE id=? AND state='active') AND NOT EXISTS(SELECT 1 FROM transfer_control WHERE order_id=?)";
  const args=current?[order.id,nonce]:[order.id,order.id],statements=current?[writeControl(db,current,nonce,'active')]:[];
  statements.push(
   db.prepare(`UPDATE transfer_offers SET revision=revision+1,items=(SELECT json_group_array(json_set(stock.value,'$.quantity',MAX(0,json_extract(stock.value,'$.quantity')-COALESCE((SELECT json_extract(w.value,'$.quantity') FROM json_each(?) w WHERE json_extract(w.value,'$.itemId')=json_extract(stock.value,'$.itemId') AND json_extract(w.value,'$.highQuality')=json_extract(stock.value,'$.highQuality')),0)))) FROM json_each(transfer_offers.items) stock) WHERE source_id=? AND ${guard}`).bind(order.items,order.source_id,...args),
   db.prepare(`DELETE FROM transfer_messages WHERE order_id=? AND ${guard}`).bind(order.id,...args),
   db.prepare(`UPDATE transfer_orders SET state='completed',receipt=?,ended_at=? WHERE id=? AND state='active' AND ${guard}`).bind(value,now,order.id,...args));
  const result=await db.batch(statements);
  if(result.at(-1).meta.changes)return true;
 }
 fail(409,'Delivery control changed concurrently. Refresh before settling.');
}
