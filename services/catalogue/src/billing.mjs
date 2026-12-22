import {attachControls} from './delivery-control.mjs';
// Integer gil only. Delivery, invoice inclusion, listing creation and payment are independent facts.
export const maximumGil=999999999;
const key=x=>`${x.itemId}:${x.highQuality}`;
export function validPrices(value,fail) {
 if(!Array.isArray(value)||value.length>500)fail(400,'Choose at most 500 prices.');
 const seen=new Set();return value.map(x=>{
  if(!x||!Number.isInteger(x.itemId)||x.itemId<2||x.itemId>10000000||typeof x.highQuality!=='boolean'||!Number.isSafeInteger(x.unitPrice)||x.unitPrice<0||x.unitPrice>maximumGil||seen.has(key(x)))fail(400,'Invalid or duplicate item price.');
  seen.add(key(x));return {itemId:x.itemId,highQuality:x.highQuality,unitPrice:x.unitPrice};
 });
}
export async function priceBook(db) {const r=await db.prepare('SELECT revision,items FROM price_book WHERE id=1').first();return {revision:r.revision,items:JSON.parse(r.items)};}
export function invoiceLines(rows,overrides,fail) {
 const result=[];
 for(const row of rows) {
  let receipt;try{receipt=JSON.parse(row.receipt);}catch{fail(409,'A delivery receipt is unreadable.');}
  if(!receipt||!Array.isArray(receipt.Items)||receipt.Items.length>50)fail(409,'A delivery receipt has no valid item totals.');
  const requested=JSON.parse(row.items),prices=JSON.parse(row.prices),seen=new Set();
  for(const item of receipt.Items) {
   const k=`${item.ItemId}:${item.HighQuality}`,wanted=requested.find(x=>key(x)===k);
   if(!wanted||seen.has(k)||!Number.isSafeInteger(item.Delivered)||item.Delivered<0||item.Delivered>wanted.quantity)fail(409,'A delivery receipt contains invalid quantities.');
   seen.add(k);if(!item.Delivered)continue;
   const saved=prices.find(x=>key(x)===k),fallback=overrides.find(x=>key(x)===k);
   const price=saved?.unitPrice??fallback?.unitPrice;
   if(price==null)fail(409,'Enter prices for older or unpriced deliveries before invoicing.');
   const amount=item.Delivered*price;if(!Number.isSafeInteger(amount))fail(400,'Invoice amount is too large.');
   result.push({requestId:row.id,itemId:item.ItemId,highQuality:item.HighQuality,name:wanted.name,quantity:item.Delivered,unitPrice:price,amount,manualPrice:saved==null});
  }
 }
 return result;
}
export async function billing(request,env,path,credential,h) {
 const {reply,fail,body,label,digest}=h,db=env.DB,now=new Date().toISOString();
 const uuid=x=>{if(typeof x!=='string'||!/^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/.test(x)||/^0{8}-0{4}-0{4}-0{4}-0{12}$/.test(x))fail(400,'Invalid identity.');return x;};
 const owner=()=>{if(credential.role!=='owner')fail(403,'Owner access required.');};
 const publisher=()=>{if(credential.role!=='publisher')fail(403,'Publisher access required.');};
 const admin=()=>{if(!['owner','publisher'].includes(credential.role))fail(403,'Store management access required.');};
 if(path==='/v1/billing/device'&&request.method==='POST') {
  publisher();const x=await body(request);
  if(typeof x.deviceToken!=='string'||!/^[a-f0-9]{64}$/.test(x.deviceToken))fail(403,'A trusted device link is required.');
  const hash=await digest(x.deviceToken),link=await db.prepare('SELECT * FROM device_links WHERE host_hash=? OR guest_hash=?').bind(hash,hash).first();
  if(!link||!link.guest_peer)fail(403,'Complete trusted PC pairing first.');
  const peer=link.host_hash===hash?link.host_peer:link.guest_peer;
  try {
   const result=await db.prepare(`INSERT INTO billing_devices(source_id,link_id,peer_id) VALUES(?,?,?) ON CONFLICT(source_id) DO UPDATE SET link_id=excluded.link_id,peer_id=excluded.peer_id WHERE billing_devices.peer_id=excluded.peer_id OR NOT EXISTS(SELECT 1 FROM device_links WHERE id=billing_devices.link_id)`).bind(credential.source_id,link.id,peer).run();
   if(!result.meta.changes)fail(409,'This publisher is already registered to another PC. Use a separate publisher credential.');
  } catch {fail(409,'This trusted PC is already registered to a publisher. Use its existing publisher credential.');}
  return reply({ok:true});
 }
 const listingView=r=>({id:r.id,invoiceId:r.invoice_id,profileId:r.profile_id,sourceId:r.source_id,profile:JSON.parse(r.profile),amount:r.amount,state:r.state,createdAt:r.created_at,updatedAt:r.updated_at,detail:r.detail});
 if(path==='/v1/billing/listings'&&request.method==='GET'&&new URL(request.url).searchParams.get('poll')==='1') {
  // A listing can be claimed only by its own publisher. The background queue
  // doesn't need paired-device discovery or the last 100 finished listings.
  publisher();
  const rows=await db.prepare("SELECT * FROM invoice_listings WHERE source_id=? AND state='queued' ORDER BY created_at,id LIMIT 100").bind(credential.source_id).all();
  return reply(rows.results.map(listingView));
 }
 const sources=[credential.source_id||''];
 if(credential.role==='publisher') {
  const paired=(await db.prepare(`SELECT other.source_id FROM billing_devices own JOIN device_links link ON link.id=own.link_id JOIN billing_devices other ON other.link_id=link.id WHERE own.source_id=? AND link.guest_peer IS NOT NULL AND own.peer_id IN (link.host_peer,link.guest_peer) AND other.peer_id IN (link.host_peer,link.guest_peer)`).bind(credential.source_id).all()).results;
  sources.push(...paired.map(r=>r.source_id));
 }
 const scope=JSON.stringify([...new Set(sources)]);
 const canManageSource=id=>credential.role==='owner'||credential.role==='publisher'&&sources.includes(id);
 const permittedInvoice=async r=>credential.role==='owner'||credential.role==='reader'&&r.reader_id===credential.id||credential.role==='publisher'&&!(await db.prepare(`SELECT 1 FROM invoice_requests i WHERE i.invoice_id=? AND i.source_id NOT IN (SELECT value FROM json_each(?)) LIMIT 1`).bind(r.id,scope).first());
 const invoiceView=r=>({id:r.id,readerId:r.reader_id,friendLabel:r.friend_label,createdAt:r.created_at,lines:JSON.parse(r.lines),total:r.total,requestIds:JSON.parse(r.request_ids),paid:!!r.paid,paidAt:r.paid_at,revision:r.revision,note:r.note});
 // A reader-facing projection: no publisher/peer IDs, furnishing coordinates,
 // payment selection rules, internal progress errors or owner notes.
 if(path==='/v1/billing/owed'&&request.method==='GET') {
  if(credential.role!=='reader')fail(403,'Use a friend invitation to view invoices owed.');
  const cursor=new URL(request.url).searchParams.get('before')||'~';
  const rows=(await db.prepare(`SELECT i.*,l.state AS listing_state,l.profile AS listing_profile,l.updated_at AS listing_updated
   FROM invoices i LEFT JOIN invoice_listings l ON l.id=(SELECT id FROM invoice_listings WHERE invoice_id=i.id AND state!='cancelled' ORDER BY created_at DESC,id DESC LIMIT 1)
   WHERE i.reader_id=? AND i.id<? ORDER BY i.id DESC LIMIT 100`).bind(credential.id,cursor).all()).results;
  const store=await db.prepare('SELECT name FROM store WHERE id=1').first();
  return reply({storeName:store?.name||'Private store',items:rows.map(r=>{
   const p=r.listing_profile?JSON.parse(r.listing_profile):null;
   return {id:r.id,createdAt:r.created_at,lines:JSON.parse(r.lines),total:r.total,requestIds:JSON.parse(r.request_ids),paid:!!r.paid,paidAt:r.paid_at,
    payment:p?{state:r.listing_state,updatedAt:r.listing_updated,seller:p.characterName,world:p.world,houseAddress:p.houseAddress,mannequin:p.label,retainer:p.retainerName,
     item:p.paymentItem??(p.itemId>0?{itemId:p.itemId,highQuality:p.highQuality,name:null}:null)}:null};
  }),next:rows.length===100?rows.at(-1).id:null});
 }
 if(path==='/v1/billing/activity'&&request.method==='GET') {
  admin();const cursor=new URL(request.url).searchParams.get('before')||'~';
  const rows=(await db.prepare(`SELECT * FROM transfer_orders WHERE id<? AND (?='owner' OR source_id IN (SELECT value FROM json_each(?))) ORDER BY id DESC LIMIT 100`).bind(cursor,credential.role,scope).all()).results;
  return reply({items:await attachControls(db,rows,r=>({id:r.id,sourceId:r.source_id,readerId:r.reader_id,hostPeer:r.host_peer,guestPeer:r.guest_peer,recipient:JSON.parse(r.recipient),items:JSON.parse(r.items),state:r.state,createdAt:r.created_at,receipt:r.receipt,guestSeen:r.guest_seen})),next:rows.length===100?rows.at(-1).id:null});
 }
 if(path==='/v1/billing/prices') {
  if(request.method==='GET'){admin();return reply(await priceBook(db));}
  if(request.method==='PUT') {owner();const x=await body(request),items=validPrices(x.items,fail);
   const r=await db.prepare('UPDATE price_book SET revision=revision+1,items=? WHERE id=1 AND revision=?').bind(JSON.stringify(items),x.revision).run();
   if(!r.meta.changes)fail(409,'Prices changed on another PC. Refresh before saving.');return reply(await priceBook(db));}
 }
 if(path==='/v1/billing/requests'&&request.method==='GET') {
  admin();const cursor=new URL(request.url).searchParams.get('before')||'~';
  const rows=(await db.prepare(`SELECT o.*,c.label AS friend_label,i.invoice_id FROM transfer_orders o LEFT JOIN credentials c ON c.id=o.reader_id LEFT JOIN invoice_requests i ON i.request_id=o.id WHERE o.state='completed' AND o.id<? AND (?='owner' OR o.source_id IN (SELECT value FROM json_each(?))) ORDER BY o.id DESC LIMIT 100`).bind(cursor,credential.role,scope).all()).results;
  return reply({items:rows.map(r=>({id:r.id,readerId:r.reader_id,friendLabel:r.friend_label||JSON.parse(r.recipient).name,sourceId:r.source_id,recipient:JSON.parse(r.recipient),createdAt:r.created_at,endedAt:r.ended_at,items:JSON.parse(r.items),prices:JSON.parse(r.prices),receipt:r.receipt,invoiceId:r.invoice_id})),next:rows.length===100?rows.at(-1).id:null});
 }
 if(path==='/v1/billing/invoices') {
  if(request.method==='GET') {
   const cursor=new URL(request.url).searchParams.get('before')||'~';
   const rows=(await db.prepare(`SELECT * FROM invoices WHERE id<? AND (?!='reader' OR reader_id=?) AND (?!='publisher' OR NOT EXISTS(SELECT 1 FROM invoice_requests i WHERE i.invoice_id=invoices.id AND i.source_id NOT IN (SELECT value FROM json_each(?)))) ORDER BY id DESC LIMIT 100`).bind(cursor,credential.role,credential.id,credential.role,scope).all()).results;
   return reply({items:rows.map(invoiceView),next:rows.length===100?rows.at(-1).id:null});
  }
  if(request.method==='POST') {
   admin();const x=await body(request),id=uuid(x.id);
   if(!Array.isArray(x.requestIds)||x.requestIds.length<1||x.requestIds.length>100)fail(400,'Choose 1–100 deliveries.');
   const ids=x.requestIds.map(uuid).sort();if(new Set(ids).size!==ids.length)fail(400,'Duplicate delivery.');
   const overrides=validPrices(x.prices||[],fail).sort((a,b)=>key(a).localeCompare(key(b)));
   const fingerprint=JSON.stringify({ids,overrides});const previous=await db.prepare('SELECT * FROM invoices WHERE id=?').bind(id).first();
   if(previous){if(!await permittedInvoice(previous)||previous.fingerprint!==fingerprint)fail(409,'Invoice identity already used.');return reply(invoiceView(previous));}
   // The same ordered set supplies the receipt totals and the unique request links.
   // Bind one JSON array so a 100-delivery invoice has the same query count as a single delivery.
   const requestIds=JSON.stringify(ids);
   const rows=(await db.prepare(`SELECT id,source_id,reader_id,items,receipt,prices,recipient FROM transfer_orders
    WHERE id IN (SELECT value FROM json_each(?)) AND state='completed' ORDER BY id`).bind(requestIds).all()).results;
   if(rows.length!==ids.length||rows.some(row=>!canManageSource(row.source_id)))fail(403,'Choose completed deliveries from this store.');
   const reader=rows[0].reader_id;if(rows.some(r=>r.reader_id!==reader))fail(400,'An invoice can contain only one friend.');
   const lines=invoiceLines(rows,overrides,fail),total=lines.reduce((sum,l)=>sum+l.amount,0);
   if(!lines.length||!Number.isSafeInteger(total)||total<0)fail(400,'Choose deliveries with confirmed items and a valid total.');
   const friend=(await db.prepare('SELECT label FROM credentials WHERE id=?').bind(reader).first())?.label||JSON.parse(rows[0].recipient).name;
   try{await db.batch([
    db.prepare('INSERT INTO invoices(id,reader_id,friend_label,created_at,lines,total,request_ids,fingerprint) VALUES(?,?,?,?,?,?,?,?)').bind(id,reader,friend,now,JSON.stringify(lines),total,requestIds,fingerprint),
    db.prepare(`INSERT INTO invoice_requests(request_id,source_id,invoice_id)
     SELECT json_extract(value,'$[0]'),json_extract(value,'$[1]'),? FROM json_each(?)`).bind(id,JSON.stringify(rows.map(r=>[r.id,r.source_id])))
   ]);}
   catch{fail(409,'A selected delivery was already invoiced. Refresh the list.');}
   return reply(invoiceView(await db.prepare('SELECT * FROM invoices WHERE id=?').bind(id).first()),201);
  }
 }
 const payment=path.match(/^\/v1\/billing\/invoices\/([a-f0-9-]{36})\/payment$/);
 if(payment&&request.method==='PUT') {
  admin();const row=await db.prepare('SELECT * FROM invoices WHERE id=?').bind(payment[1]).first();if(!row||!await permittedInvoice(row))fail(403,'Invoice access denied.');
  const x=await body(request);if(typeof x.paid!=='boolean'||typeof x.note!=='string'||x.note.length>500)fail(400,'Invalid payment note.');
  if(x.paid&&await db.prepare("SELECT 1 FROM invoice_listings WHERE invoice_id=? AND state IN ('queued','active')").bind(row.id).first())fail(409,'Finish or cancel the pending mannequin listing before marking this invoice paid.');
  const r=await db.prepare('UPDATE invoices SET paid=?,paid_at=?,note=?,revision=revision+1 WHERE id=? AND revision=?').bind(x.paid?1:0,x.paid?now:null,x.note,row.id,x.revision).run();if(!r.meta.changes)fail(409,'Invoice changed. Refresh before updating.');return reply({ok:true});
 }
 if(path==='/v1/billing/profiles') {
  admin();if(request.method==='GET')return reply((await db.prepare(`SELECT id,source_id AS sourceId,profile FROM listing_profiles WHERE ?='owner' OR source_id IN (SELECT value FROM json_each(?))`).bind(credential.role,scope).all()).results.map(r=>({...JSON.parse(r.profile),sourceId:r.sourceId})));
  if(request.method==='PUT') {
   publisher();const x=await body(request),id=uuid(x.id),peer=uuid(x.peerId),name=label(x.label);
   let paymentPatterns=null;
   if(x.paymentPatterns!=null){
    if(typeof x.paymentPatterns!=='string'||x.paymentPatterns.length>200)fail(400,'Payment names must be at most 200 characters.');
    const terms=x.paymentPatterns.split(/[,\r\n]/).map(t=>t.trim()).filter(Boolean);
    if(!terms.length||terms.length>16||x.itemId!==0)fail(400,'Use 1-16 payment names and itemId 0 for automatic selection.');
    paymentPatterns=terms.join(', ');
    if(paymentPatterns.length>200)fail(400,'Payment names must be at most 200 characters.');
   }
   if(typeof x.characterId!=='string'||!/^[1-9][0-9]{0,19}$/.test(x.characterId)||typeof x.houseAddress!=='string'||!/^ls-house:[1-9][0-9]*:[1-9][0-9]*:[1-9][0-9]*:[1-9][0-9]*$/.test(x.houseAddress)||typeof x.retainerName!=='string'||!x.retainerName.trim()||x.retainerName.length>40||!Number.isInteger(x.itemId)||(!paymentPatterns&&x.itemId<2)||x.itemId>10000000||typeof x.highQuality!=='boolean'||!Array.isArray(x.position)||x.position.length!==3||x.position.some(p=>!Number.isFinite(p)||Math.abs(p)>10000)||!Number.isInteger(x.dataId)||x.dataId<1||!Number.isInteger(x.territoryId)||x.territoryId<1)fail(400,'Invalid mannequin profile.');
   const profile={id,peerId:peer,label:name,characterId:x.characterId,characterName:label(x.characterName),world:label(x.world),houseAddress:x.houseAddress,retainerName:x.retainerName,itemId:x.itemId,highQuality:x.highQuality,position:x.position,dataId:x.dataId,territoryId:x.territoryId,paymentPatterns};
   // Resolve physical identity inside the write statement, so simultaneous registrations
   // cannot both observe a missing row and insert separate IDs. Names and payment rules
   // are editable settings; the verified seller, house, retainer and furnishing position
   // identify the selected mannequin. Do not match an unrelated publisher's registrations.
   const existingId=await db.prepare('SELECT source_id FROM listing_profiles WHERE id=?').bind(id).first();
   if(existingId&&existingId.source_id!==credential.source_id)fail(403,'Profile belongs to another PC.');
   const saved=await db.prepare(`WITH identity AS (
    SELECT COALESCE((SELECT id FROM listing_profiles WHERE source_id=? AND character_id=?
     AND json_extract(profile,'$.houseAddress')=? AND json_extract(profile,'$.retainerName')=?
     AND json_extract(profile,'$.position[0]')=? AND json_extract(profile,'$.position[1]')=? AND json_extract(profile,'$.position[2]')=?
     ORDER BY CASE WHEN id=? THEN 0 ELSE 1 END,id LIMIT 1),?) AS id
   ) INSERT INTO listing_profiles(id,source_id,peer_id,character_id,label,profile,updated_at)
    SELECT id,?,?,?,?,json_set(?,'$.id',id),? FROM identity WHERE true
    ON CONFLICT(id) DO UPDATE SET peer_id=excluded.peer_id,character_id=excluded.character_id,label=excluded.label,profile=excluded.profile,updated_at=excluded.updated_at
    WHERE listing_profiles.source_id=excluded.source_id RETURNING id`).bind(
     credential.source_id,x.characterId,x.houseAddress,x.retainerName,...x.position,id,id,
     credential.source_id,peer,x.characterId,name,JSON.stringify(profile),now).first();
   if(!saved)fail(403,'Profile belongs to another PC.');return reply({ok:true,id:saved.id,updated:existingId!=null||saved.id!==id});
  }
 }
 const removeProfile=path.match(/^\/v1\/billing\/profiles\/([a-f0-9-]{36})$/);
 if(removeProfile&&request.method==='DELETE') {
  admin();const id=uuid(removeProfile[1]),profile=await db.prepare('SELECT * FROM listing_profiles WHERE id=?').bind(id).first();
  if(!profile||!canManageSource(profile.source_id))fail(403,'Mannequin registration access denied.');
  const removed=await db.prepare(`DELETE FROM listing_profiles WHERE id=? AND source_id=? AND NOT EXISTS(SELECT 1 FROM invoice_listings WHERE profile_id=? AND state IN ('queued','active','attention'))`).bind(id,profile.source_id,id).run();
  if(!removed.meta.changes)fail(409,'Finish or cancel this mannequin\'s pending listing tasks before removing its registration. Refresh to see the latest status.');
  return reply({ok:true});
 }
 if(path==='/v1/billing/listings') {
  if(request.method==='GET') {
   const listingScope=new URL(request.url).searchParams.get('shared')==='true'?scope:JSON.stringify([credential.source_id||'']);
   const rows=(await db.prepare(`SELECT l.* FROM invoice_listings l JOIN invoices i ON i.id=l.invoice_id WHERE ?='owner' OR (?='publisher' AND l.source_id IN (SELECT value FROM json_each(?))) OR (?='reader' AND i.reader_id=?) ORDER BY CASE WHEN l.state IN ('queued','active','attention') THEN 0 ELSE 1 END,l.created_at DESC LIMIT 100`).bind(credential.role,credential.role,listingScope,credential.role,credential.id).all()).results;return reply(rows.map(listingView));
  }
  if(request.method==='POST') {
   admin();const x=await body(request),id=uuid(x.id),invoice=await db.prepare('SELECT * FROM invoices WHERE id=?').bind(uuid(x.invoiceId)).first(),p=await db.prepare('SELECT * FROM listing_profiles WHERE id=?').bind(uuid(x.profileId)).first();
   if(!invoice||!await permittedInvoice(invoice)||!p||!canManageSource(p.source_id))fail(403,'Invoice or listing profile access denied.');
   if(invoice.paid||invoice.total<1||invoice.total>maximumGil)fail(400,'A mannequin listing requires an unpaid invoice between 1 and 999,999,999 gil.');
   const existing=await db.prepare("SELECT * FROM invoice_listings WHERE invoice_id=? AND state!='cancelled'").bind(invoice.id).first();
   if(existing){if(existing.id!==id||existing.profile_id!==p.id)fail(409,'This invoice already has a listing task.');return reply(listingView(existing));}
   let inserted;
   try{inserted=await db.prepare(`INSERT INTO invoice_listings(id,invoice_id,profile_id,source_id,profile,amount,state,created_at,updated_at,detail) SELECT ?,?,id,source_id,profile,?,'queued',?,? ,'' FROM listing_profiles WHERE id=? AND source_id=?`).bind(id,invoice.id,invoice.total,now,now,p.id,p.source_id).run();}catch{fail(409,'This invoice already has a listing task.');}
   if(!inserted.meta.changes)fail(409,'This mannequin registration was removed. Refresh and choose another mannequin.');
   return reply(listingView(await db.prepare('SELECT * FROM invoice_listings WHERE id=?').bind(id).first()),201);
  }
 }
 const cancel=path.match(/^\/v1\/billing\/listings\/([a-f0-9-]{36})\/cancel$/);
 if(cancel&&request.method==='POST') {
  admin();const row=await db.prepare('SELECT * FROM invoice_listings WHERE id=?').bind(cancel[1]).first();
  if(!row||!canManageSource(row.source_id))fail(403,'Listing task access denied.');
  const r=await db.prepare("UPDATE invoice_listings SET state='cancelled',updated_at=?,detail='Cancelled after manual inspection.' WHERE id=? AND state IN ('queued','attention')").bind(now,row.id).run();
  if(!r.meta.changes)fail(409,'Only queued tasks or inspected tasks needing attention can be cancelled.');return reply({ok:true});
 }
 const task=path.match(/^\/v1\/billing\/listings\/([a-f0-9-]{36})$/);
 if(task&&request.method==='PUT') {
  publisher();const row=await db.prepare('SELECT * FROM invoice_listings WHERE id=? AND source_id=?').bind(task[1],credential.source_id).first();if(!row)fail(403,'Listing task belongs to another PC.');
  const x=await body(request);uuid(x.claimId);if(!['active','created','attention','cancelled'].includes(x.state)||typeof x.detail!=='string'||x.detail.length>500)fail(400,'Invalid listing progress.');
  if(row.claim_id&&row.claim_id!==x.claimId)fail(409,'Another process owns this listing task.');
  if(row.state==='created'||row.state==='cancelled'){if(x.state!==row.state)fail(409,'Listing task is already terminal.');return reply({ok:true});}
  if(row.state==='queued'&&x.state==='created')fail(409,'Claim the listing task before completing it.');
  if(row.state==='attention'&&x.state==='active')fail(409,'Inspect the existing listing before attempting another task.');
  const profile=JSON.parse(row.profile);
  if(x.paymentItem!=null){
   const item=x.paymentItem;
   if(x.state!=='created'||!Number.isInteger(item.itemId)||item.itemId<2||item.itemId>10000000||typeof item.highQuality!=='boolean')fail(400,'Invalid listed payment item.');
   if(profile.itemId>0&&(profile.itemId!==item.itemId||profile.highQuality!==item.highQuality))fail(400,'Listed item does not match the payment profile.');
   profile.paymentItem={itemId:item.itemId,highQuality:item.highQuality,name:label(item.name)};
  }
  const updated=await db.prepare('UPDATE invoice_listings SET state=?,detail=?,updated_at=?,claim_id=?,profile=? WHERE id=? AND state=? AND (claim_id IS NULL OR claim_id=?)').bind(x.state,x.detail,now,x.claimId,JSON.stringify(profile),row.id,row.state,x.claimId).run();if(!updated.meta.changes)fail(409,'Listing task changed. Refresh before continuing.');return reply({ok:true});
 }
 fail(404,'Not found.');
}
