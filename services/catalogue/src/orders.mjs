import {priceBook} from './billing.mjs';
import {attachControls,deliveryControl,finishControlledDelivery} from './delivery-control.mjs';
const requestGrant=`EXISTS(SELECT 1 FROM transfer_grants g LEFT JOIN grant_modes m ON m.reader_id=g.reader_id AND m.source_id=g.source_id
 WHERE g.reader_id=o.reader_id AND g.source_id=o.source_id AND COALESCE(m.can_request,1)=1)`;
const stockKey=item=>`${item.itemId}:${item.highQuality}`;
function offerStock(items,reservations) {
 const totals=new Map();
 for(const order of JSON.parse(reservations))for(const line of order) {
  const key=stockKey(line);
  totals.set(key,(totals.get(key)??0)+line.quantity);
 }
 return items.map(i=>({itemId:i.itemId,highQuality:i.highQuality,published:i.quantity,reserved:totals.get(stockKey(i))??0}));
}
// Explicit reader grants authorize bounded requests, never arbitrary control of the publisher.
export async function orders(request,env,path,credential,h) {
 const {reply,fail,body,label}=h, db=env.DB, now=new Date().toISOString();
 const uuid=x=>{if(typeof x!=='string'||!/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/.test(x)||x==='00000000-0000-0000-0000-000000000000')fail(400,'Invalid identity.');return x;};
 const lines=(value,empty=false)=>{
  if(!Array.isArray(value)||value.length<(empty?0:1)||value.length>50)fail(400,'Choose 1–50 items.');
  const seen=new Set();return value.map(x=>{if(!x||!Number.isInteger(x.itemId)||x.itemId<2||x.itemId>10000000||typeof x.highQuality!=='boolean'||!Number.isSafeInteger(x.quantity)||x.quantity<1||x.quantity>1000000000)fail(400,'Invalid item quantity.');
   const k=`${x.itemId}:${x.highQuality}`;if(seen.has(k))fail(400,'Duplicate item.');seen.add(k);return {itemId:x.itemId,highQuality:x.highQuality,quantity:x.quantity,name:label(x.name)};});
 };
 const owner=()=>{if(credential.role!=='owner')fail(403,'Owner access required.');};
 const publisher=()=>{if(credential.role!=='publisher')fail(403,'Publisher access required.');};
 const view=row=>({id:row.id,sourceId:row.source_id,readerId:row.reader_id,hostPeer:row.host_peer,guestPeer:row.guest_peer,recipient:JSON.parse(row.recipient),items:JSON.parse(row.items),state:row.state,createdAt:row.created_at,receipt:row.receipt,guestSeen:row.guest_seen,prices:JSON.parse(row.prices||'[]')});
 if(path==='/v1/transfers/grants') {
  owner();
  if(request.method==='GET')return reply((await db.prepare('SELECT g.reader_id AS readerId,g.source_id AS sourceId,i.items,COALESCE(m.can_request,1) AS canRequest FROM transfer_grants g LEFT JOIN grant_items i ON i.reader_id=g.reader_id AND i.source_id=g.source_id LEFT JOIN grant_modes m ON m.reader_id=g.reader_id AND m.source_id=g.source_id').all()).results.map(r=>({...r,canRequest:!!r.canRequest,items:r.items==null?null:JSON.parse(r.items)})));
  if(request.method==='PUT'||request.method==='DELETE') {
   const x=await body(request),reader=uuid(x.readerId),source=uuid(x.sourceId);
   if(request.method==='DELETE') {
    await db.batch([
     db.prepare("INSERT OR REPLACE INTO reader_visibility SELECT ?,1 WHERE EXISTS(SELECT 1 FROM credentials WHERE id=?)").bind(reader,reader),
     db.prepare('DELETE FROM grant_items WHERE reader_id=? AND source_id=?').bind(reader,source),
     db.prepare('DELETE FROM grant_modes WHERE reader_id=? AND source_id=?').bind(reader,source),
     db.prepare('DELETE FROM transfer_grants WHERE reader_id=? AND source_id=?').bind(reader,source),
     db.prepare("UPDATE transfer_orders SET state='cancelled',ended_at=? WHERE reader_id=? AND source_id=? AND state='queued'").bind(now,reader,source)]);
   } else {
    if(await db.prepare("SELECT 1 FROM transfer_orders WHERE reader_id=? AND source_id=? AND state='active'").bind(reader,source).first())fail(409,'Let this friend\'s active delivery finish before changing its item access.');
    if(x.canRequest!==undefined&&typeof x.canRequest!=='boolean')fail(400,'Invalid request permission.');
    // Older clients must not silently upgrade view-only grants when editing items.
    const previousMode=await db.prepare('SELECT can_request FROM grant_modes WHERE reader_id=? AND source_id=?').bind(reader,source).first();
    const canRequest=x.canRequest??(previousMode?.can_request!==0);
    let selected=null;
    if(x.items!=null) {
     if(!Array.isArray(x.items)||x.items.length>50)fail(400,'Choose at most 50 items.');
     const seen=new Set();selected=x.items.map(i=>{if(!i||!Number.isInteger(i.itemId)||i.itemId<2||i.itemId>10000000||typeof i.highQuality!=='boolean')fail(400,'Invalid allowed item.');
      const k=`${i.itemId}:${i.highQuality}`;if(seen.has(k))fail(400,'Duplicate allowed item.');seen.add(k);return {itemId:i.itemId,highQuality:i.highQuality};});
    }
    if(!await db.prepare("SELECT 1 FROM credentials WHERE id=? AND role='reader'").bind(reader).first()||!await db.prepare('SELECT 1 FROM sources WHERE id=?').bind(source).first())fail(400,'Choose a current friend and supplying PC.');
    // Permission edits never silently remove items from an active delivery.
    const changes=[
     // NOT NULL is also an atomic assertion inside the batch: a concurrent claim
     // cannot slip between the friendly precheck and the permission mutation.
     db.prepare("INSERT OR REPLACE INTO reader_visibility SELECT ?,CASE WHEN EXISTS(SELECT 1 FROM transfer_orders WHERE reader_id=? AND source_id=? AND state='active') THEN NULL ELSE 1 END").bind(reader,reader,source),
     db.prepare('INSERT OR IGNORE INTO transfer_grants VALUES(?,?)').bind(reader,source)];
    changes.push(selected==null?db.prepare('DELETE FROM grant_items WHERE reader_id=? AND source_id=?').bind(reader,source)
     :db.prepare('INSERT INTO grant_items VALUES(?,?,?) ON CONFLICT(reader_id,source_id) DO UPDATE SET items=excluded.items').bind(reader,source,JSON.stringify(selected)));
    changes.push(db.prepare('INSERT INTO grant_modes VALUES(?,?,?) ON CONFLICT(reader_id,source_id) DO UPDATE SET can_request=excluded.can_request').bind(reader,source,canRequest?1:0));
    if(!canRequest)changes.push(db.prepare("UPDATE transfer_orders SET state='cancelled',ended_at=? WHERE reader_id=? AND source_id=? AND state='queued'").bind(now,reader,source));
    // Releasing incompatible queued reservations allows the friend to review a new request.
    if(selected!=null)changes.push(db.prepare(`UPDATE transfer_orders SET state='cancelled',ended_at=? WHERE reader_id=? AND source_id=? AND state='queued'
     AND EXISTS(SELECT 1 FROM json_each(transfer_orders.items) wanted WHERE NOT EXISTS(SELECT 1 FROM json_each(?) allowed WHERE json_extract(allowed.value,'$.itemId')=json_extract(wanted.value,'$.itemId') AND json_extract(allowed.value,'$.highQuality')=json_extract(wanted.value,'$.highQuality')))`)
      .bind(now,reader,source,JSON.stringify(selected)));
    try {await db.batch(changes);}catch {fail(409,'Permission changed or a delivery started. Refresh and let active deliveries finish before editing access.');}
   }
   return reply({ok:true});
  }
 }
 if(path==='/v1/transfers/offer') {
  publisher();
  if(request.method==='GET') {
   // Read stock and every outstanding reservation together. The recent order list is capped
   // at 100 entries and must not be used to calculate the owner's available stock.
   const row=await db.prepare(`SELECT revision,enabled,label,peer_id AS peerId,items,updated_at AS updatedAt,
    (SELECT json_group_array(json(r.items)) FROM transfer_orders r WHERE r.source_id=transfer_offers.source_id AND r.state IN ('queued','active')) AS reservations
    FROM transfer_offers WHERE source_id=?`).bind(credential.source_id).first();
   if(!row)return reply({revision:0,enabled:0,label:'',peerId:'00000000-0000-0000-0000-000000000000',items:'[]',stock:[]});
   const {reservations,...offer}=row;
   return reply({...offer,stock:offerStock(JSON.parse(row.items),reservations)});
  }
  if(request.method==='PUT') {
   const x=await body(request),items=lines(x.items,true),peer=uuid(x.peerId),name=label(x.label);
   if(!Number.isInteger(x.revision)||x.revision<0||typeof x.enabled!=='boolean')fail(400,'Invalid offer.');
   // Updating stock while a reservation exists could count its cargo twice; refresh only after it finishes.
   const values=[x.enabled?1:0,name,peer,JSON.stringify(items),now];
   const statement=x.revision===0
    ? db.prepare(`INSERT INTO transfer_offers(source_id,revision,enabled,label,peer_id,items,updated_at)
      SELECT ?,1,?,?,?,?,? WHERE NOT EXISTS(SELECT 1 FROM transfer_orders WHERE source_id=? AND state IN ('queued','active'))
      ON CONFLICT(source_id) DO NOTHING`).bind(credential.source_id,...values,credential.source_id)
    : db.prepare(`UPDATE transfer_offers SET revision=revision+1,enabled=?,label=?,peer_id=?,items=?,updated_at=? WHERE source_id=? AND revision=?
      AND NOT EXISTS(SELECT 1 FROM transfer_orders WHERE source_id=? AND state IN ('queued','active'))`).bind(...values,credential.source_id,x.revision,credential.source_id);
   if(!(await statement.run()).meta.changes)fail(409,'Offer changed or has reserved stock. Finish or cancel queued requests first.');
   return reply({ok:true});
  }
 }
 if(path==='/v1/transfers/supplier-status'&&request.method==='PUT') {
  publisher();const x=await body(request);
  if(!['ready','busy','disabled'].includes(x.state))fail(400,'Invalid supplier status.');
  await db.prepare('INSERT INTO supplier_status(source_id,state,seen_at) VALUES(?,?,?) ON CONFLICT(source_id) DO UPDATE SET state=excluded.state,seen_at=excluded.seen_at')
   .bind(credential.source_id,x.state,now).run();
  return reply({ok:true});
 }
 if((path==='/v1/transfers/offers'||path==='/v1/transfers/shop')&&request.method==='GET') {
  const shop=path==='/v1/transfers/shop';
  const prices=await priceBook(db);
  // Keep stock, reservations, permissions and availability in one D1 snapshot.
  // A correlated aggregate avoids multiplying offers by the number of queued orders.
  const fields=`o.source_id,o.label,o.revision,o.items,o.updated_at,s.state AS supplier_state,s.seen_at,
   (SELECT json_group_array(json(r.items)) FROM transfer_orders r WHERE r.source_id=o.source_id AND r.state IN ('queued','active')) AS reservations`;
  const from=`FROM transfer_offers o LEFT JOIN supplier_status s ON s.source_id=o.source_id`;
  const rows=shop&&credential.role!=='reader'
   ? await db.prepare(`SELECT ${fields},NULL AS allowed_items,0 AS can_request ${from} WHERE o.enabled=1 AND (?='owner' OR o.source_id=?)`).bind(credential.role,credential.source_id).all()
   : await db.prepare(`SELECT ${fields},i.items AS allowed_items,COALESCE(m.can_request,1) AS can_request ${from}
      JOIN transfer_grants g ON g.source_id=o.source_id AND g.reader_id=?
      LEFT JOIN grant_items i ON i.reader_id=g.reader_id AND i.source_id=g.source_id
      LEFT JOIN grant_modes m ON m.reader_id=g.reader_id AND m.source_id=g.source_id
      WHERE o.enabled=1 AND (?=1 OR COALESCE(m.can_request,1)=1)`).bind(credential.id,shop?1:0).all();
  const result=[];
  for(const o of rows.results) {
   const allowed=o.allowed_items==null?null:new Set(JSON.parse(o.allowed_items).map(stockKey));
   const items=JSON.parse(o.items).filter(i=>allowed===null||allowed.has(stockKey(i)));
   const visible=new Set(items.map(stockKey));
   const delivery={state:!o.supplier_state?'unknown':Date.parse(now)-Date.parse(o.seen_at)>150000?'unreachable':o.supplier_state,seenAt:o.seen_at??null};
   const stock=offerStock(items,o.reservations);
   result.push({canRequest:!!o.can_request,sourceId:o.source_id,label:o.label,revision:o.revision,priceRevision:prices.revision,
    prices:prices.items.filter(p=>visible.has(stockKey(p))),updatedAt:o.updated_at,delivery,stock,
    items:items.map((i,index)=>({...i,quantity:Math.max(0,i.quantity-stock[index].reserved)}))});
  }
  return reply(result);
 }
 if(path==='/v1/transfers/orders') {
  if(request.method==='GET') {
   // Ten-second publisher polls need recent states for the timeline and open
   // requests for dispatch. Detailed receipts and event histories are loaded
   // by the activity view, and recovery always fetches a fresh control first.
   if(credential.role==='publisher'&&new URL(request.url).searchParams.get('poll')==='1') {
    const rows=await db.prepare(`SELECT id,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,NULL AS receipt
     FROM transfer_orders WHERE source_id=? ORDER BY created_at DESC LIMIT 100`).bind(credential.source_id).all();
    return reply(rows.results.map(view));
   }
   const rows=credential.role==='publisher'?await db.prepare('SELECT * FROM transfer_orders WHERE source_id=? ORDER BY created_at DESC LIMIT 100').bind(credential.source_id).all()
    :await db.prepare('SELECT * FROM transfer_orders WHERE reader_id=? ORDER BY created_at DESC LIMIT 100').bind(credential.id).all();
   return reply(await attachControls(db,rows.results,view));
  }
  if(request.method==='POST') {
   if(credential.role!=='reader')fail(403,'Use a reader invitation with transfer permission.');
   const x=await body(request),id=uuid(x.id),source=uuid(x.sourceId),guest=uuid(x.guestPeer),items=lines(x.items),r=x.recipient;
   if(!r||typeof r.contentId!=='string'||!/^[1-9][0-9]{0,19}$/.test(r.contentId)||BigInt(r.contentId)>18446744073709551615n)fail(400,'Invalid recipient.');
   const recipient={contentId:r.contentId,name:label(r.name),world:label(r.world)},json=JSON.stringify(items);
   const previous=await db.prepare('SELECT * FROM transfer_orders WHERE id=?').bind(id).first();
   if(previous){if(previous.reader_id!==credential.id||previous.source_id!==source||previous.guest_peer!==guest||previous.recipient!==JSON.stringify(recipient)||previous.items!==json)fail(409,'Request ID already used.');return reply(view(previous));}
   const book=await priceBook(db),prices=book.items.filter(p=>items.some(i=>i.itemId===p.itemId&&i.highQuality===p.highQuality));
   if(prices.length&&x.priceRevision!==book.revision)fail(412,'Item prices changed. Refresh and review the quote before requesting.');
   // One statement serializes stock validation and reservation, including simultaneous requests.
   const result=await db.prepare(`INSERT INTO transfer_orders(id,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,prices)
    SELECT ?,o.source_id,?,o.peer_id,?,?,?,'queued',?,?,? FROM transfer_offers o WHERE o.source_id=? AND o.enabled=1 AND o.peer_id!=?
    AND (SELECT revision FROM price_book WHERE id=1)=?
    AND EXISTS(SELECT 1 FROM transfer_grants g LEFT JOIN grant_modes m ON m.reader_id=g.reader_id AND m.source_id=g.source_id WHERE g.reader_id=? AND g.source_id=o.source_id AND COALESCE(m.can_request,1)=1)
    AND NOT EXISTS(SELECT 1 FROM grant_items gi,json_each(?) wanted WHERE gi.reader_id=? AND gi.source_id=o.source_id
      AND NOT EXISTS(SELECT 1 FROM json_each(gi.items) allowed WHERE json_extract(allowed.value,'$.itemId')=json_extract(wanted.value,'$.itemId') AND json_extract(allowed.value,'$.highQuality')=json_extract(wanted.value,'$.highQuality')))
    AND (SELECT count(*) FROM transfer_orders WHERE state IN ('queued','active'))<?
    AND (SELECT count(*) FROM transfer_orders WHERE source_id=o.source_id AND state IN ('queued','active'))<20
    AND NOT EXISTS(SELECT 1 FROM transfer_orders WHERE reader_id=? AND state IN ('queued','active'))
    AND NOT EXISTS(SELECT 1 FROM json_each(?) wanted WHERE
      COALESCE((SELECT json_extract(stock.value,'$.quantity') FROM json_each(o.items) stock
       WHERE json_extract(stock.value,'$.itemId')=json_extract(wanted.value,'$.itemId') AND json_extract(stock.value,'$.highQuality')=json_extract(wanted.value,'$.highQuality')),0)
      - COALESCE((SELECT SUM(json_extract(res.value,'$.quantity')) FROM transfer_orders reserved,json_each(reserved.items) res
       WHERE reserved.source_id=o.source_id AND reserved.state IN ('queued','active') AND json_extract(res.value,'$.itemId')=json_extract(wanted.value,'$.itemId') AND json_extract(res.value,'$.highQuality')=json_extract(wanted.value,'$.highQuality')),0)
      < json_extract(wanted.value,'$.quantity'))`)
    .bind(id,credential.id,guest,JSON.stringify(recipient),json,now,now,JSON.stringify(prices),source,guest,book.revision,credential.id,json,credential.id,env.HOSTED_STORE?.max_queued??160,credential.id,json).run();
   if(!result.meta.changes)fail(409,'Stock is reserved, unavailable, or request permission changed. Refresh before requesting.');
   return reply(view(await db.prepare('SELECT * FROM transfer_orders WHERE id=?').bind(id).first()),201);
  }
 }
 const match=path.match(/^\/v1\/transfers\/orders\/([a-f0-9-]{36})(?:\/(claim|exchange|finish|cancel|presence|control|progress|stop|stopped))?$/);
 if(match) {
  const action=match[2];
  const fields=action==='exchange'?'o.id,o.source_id,o.reader_id,o.state':'o.*';
  const row=await db.prepare(`SELECT ${fields},${requestGrant} AS granted FROM transfer_orders o WHERE o.id=?`).bind(match[1]).first();if(!row)fail(404,'Request not found.');
  const host=credential.role==='publisher'&&row.source_id===credential.source_id,guest=credential.role==='reader'&&row.reader_id===credential.id;
  if(!host&&!guest)fail(403,'Request access denied.');
  const granted=row.granted;
  if(!action&&request.method==='GET')return reply((await attachControls(db,[row],view))[0]);
  // Original participants can settle/stop after their offer grant was removed.
  // Authentication still rejects a credential that itself was revoked.
  if(['control','progress','stop','stopped'].includes(action))return deliveryControl(request,db,row,action,host,h);
  if(request.method!=='POST')fail(405,'Method not allowed.');
  if(action==='presence') {if(!guest||!granted)fail(403,'Request permission revoked.');await db.prepare('UPDATE transfer_orders SET guest_seen=? WHERE id=?').bind(now,row.id).run();return reply(view(row));}
  if(action==='cancel') {
   if(row.state!=='queued')fail(409,'An active delivery must be ended and reconciled on the supplying PC.');
   const cancelled=await db.prepare("UPDATE transfer_orders SET state='cancelled',ended_at=? WHERE id=? AND state='queued'").bind(now,row.id).run();
   if(!cancelled.meta.changes)fail(409,'The delivery started while cancellation was requested. Use its saved stop control.');return reply({ok:true});
  }
  if(action==='claim') {
   if(!host||!granted)fail(403,'Request permission revoked.');
   const result=await db.prepare(`UPDATE transfer_orders SET state='active' WHERE id=? AND state='queued' AND guest_seen>?
    AND NOT EXISTS(SELECT 1 FROM transfer_orders WHERE source_id=? AND state='active')
    AND NOT EXISTS(SELECT 1 FROM transfer_control WHERE order_id=transfer_orders.id AND stop_requested_at IS NOT NULL)`).bind(row.id,new Date(Date.now()-45000).toISOString(),row.source_id).run();
   const claimed=await db.prepare('SELECT * FROM transfer_orders WHERE id=?').bind(row.id).first();
   const stopped=await db.prepare('SELECT 1 FROM transfer_control WHERE order_id=? AND stop_requested_at IS NOT NULL').bind(row.id).first();
   if(claimed.state!=='active'||stopped)fail(409,'Recipient offline, delivery stopped, or another delivery is active.');return reply((await attachControls(db,[claimed],view))[0]);
  }
  if(action==='finish') {
   if(!host)fail(403,'Only the supplier can settle a delivery.');
   if(row.state==='completed')return reply({ok:true});
   if(row.state!=='active')fail(409,'Request is not active.');
   const x=await body(request);if(typeof x.receipt!=='string'||!x.receipt||x.receipt.length>100000)fail(400,'Invalid receipt.');
   await finishControlledDelivery(db,row,x.receipt,now,fail);
   return reply({ok:true});
  }
  if(action==='exchange') {
   if(!granted)fail(403,'Request permission revoked.');if(row.state!=='active')fail(409,'Delivery is not active.');
   const x=await body(request),side=host?'host':'guest',other=host?'guest':'host';
   if(!Number.isSafeInteger(x.after)||x.after<0||!Array.isArray(x.messages)||x.messages.length>32)fail(400,'Invalid delivery exchange.');
   const allowed=host?['heartbeat','device-ready','roster','roster-request','command','query','trade-tally','trade-settle','end-job','pause']:['heartbeat','device-ready','roster','roster-request','response','trade-tally-result','trade-settle-result','job-ended','pause'];
   // Acknowledgement, sends, verification and receive share one D1 transaction. A fast peer
   // can acknowledge a command as soon as this commits, without causing a false mailbox-full retry.
   const active=`EXISTS(SELECT 1 FROM transfer_orders o WHERE o.id=? AND o.state='active' AND ${requestGrant})`;
   const statements=[db.prepare(`DELETE FROM transfer_messages WHERE order_id=? AND sender=? AND sequence<=? AND ${active}`).bind(row.id,other,x.after,row.id)];
   for(const m of x.messages){uuid(m.id);if(!allowed.includes(m.kind)||typeof m.payload!=='string'||m.payload.length>100000)fail(400,'Message not allowed.');
    const message={id:m.id,kind:m.kind,correlationId:m.correlationId==null?null:uuid(m.correlationId),payload:m.payload};
    statements.push(db.prepare(`INSERT OR IGNORE INTO transfer_messages(order_id,sender,message_id,payload) SELECT ?,?,?,?
     WHERE (SELECT count(*) FROM transfer_messages WHERE order_id=?)<128 AND ${active}
     AND (? IN ('end-job','job-ended','pause','heartbeat') OR NOT EXISTS(SELECT 1 FROM transfer_control WHERE order_id=? AND stop_requested_at IS NOT NULL))`)
     .bind(row.id,side,m.id,JSON.stringify(message),row.id,row.id,m.kind,row.id));}
   statements.push(db.prepare(`SELECT o.state,${requestGrant} AS granted,
      EXISTS(SELECT 1 FROM transfer_control WHERE order_id=o.id AND stop_requested_at IS NOT NULL) AS stopping,
      EXISTS(SELECT 1 FROM json_each(?) sent WHERE NOT EXISTS(
       SELECT 1 FROM transfer_messages WHERE order_id=o.id AND sender=? AND message_id=sent.value)) AS missing
     FROM transfer_orders o WHERE o.id=?`).bind(JSON.stringify(x.messages.map(m=>m.id)),side,row.id),
    db.prepare(`SELECT sequence,payload FROM transfer_messages WHERE order_id=? AND sender=? AND sequence>?
     AND (json_extract(payload,'$.kind') IN ('end-job','job-ended','pause','heartbeat') OR NOT EXISTS(SELECT 1 FROM transfer_control WHERE order_id=? AND stop_requested_at IS NOT NULL))
     ORDER BY sequence LIMIT 32`).bind(row.id,other,x.after,row.id));
   const results=await db.batch(statements),status=results.at(-2).results[0],rows=results.at(-1);
   if(!status?.granted)fail(403,'Request permission revoked.');
   if(status.state!=='active')fail(409,'Delivery is not active.');
   if(status.stopping&&x.messages.some(m=>!['end-job','job-ended','pause','heartbeat'].includes(m.kind)))fail(409,'Delivery stop requested. Read its saved control state before continuing.');
   if(status.missing)fail(429,'Delivery mailbox full; retry after the peer catches up.');
   return reply({messages:rows.results.map(m=>({sequence:m.sequence,message:JSON.parse(m.payload)}))});
  }
 }
 fail(404,'Not found.');
}
