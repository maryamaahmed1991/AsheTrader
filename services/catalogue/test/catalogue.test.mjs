import {test} from 'node:test';
import assert from 'node:assert/strict';
import {DatabaseSync} from 'node:sqlite';
import {readFileSync} from 'node:fs';
import worker,{digest,token} from '../src/worker.mjs';

// Real SQLite executes the production SQL, including JSON overlap and revision predicates.
function d1(db) {
  function prepare(sql){let args=[];return {bind(...values){args=values;return this;},async first(){return db.prepare(sql).get(...args)||null;},async all(){return {results:db.prepare(sql).all(...args)};},async run(){
    const statement=db.prepare(sql);
    return statement.columns().length ? {results:statement.all(...args),meta:{changes:0}} : {meta:{changes:statement.run(...args).changes}};
  }};}
  return {prepare,async batch(statements){db.exec('BEGIN');try{const result=[];for(const s of statements)result.push(await s.run());db.exec('COMMIT');return result;}catch(e){db.exec('ROLLBACK');throw e;}}};
}
async function fixture(){
  const db=new DatabaseSync(':memory:');db.exec(readFileSync(new URL('../migrations/0001_catalogue.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0002_devices.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0003_friend_orders.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0004_invoices.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0005_shared_billing.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0006_hosting.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0007_friend_items.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0008_supplier_status.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0009_shop_permissions.sql',import.meta.url),'utf8'));
  db.exec(readFileSync(new URL('../migrations/0010_delivery_control.sql',import.meta.url),'utf8'));
  const owner=token();db.prepare('INSERT INTO store VALUES(1,?,?)').run("Ashe's store",token());
  db.prepare('INSERT INTO credentials VALUES(?,?,?,?,?,?)').run('owner',await digest(owner),'owner','Owner',null,new Date().toISOString());
  const env={DB:d1(db)};
  async function call(path,secret=owner,method='GET',data){const response=await worker.fetch(new Request(`https://catalogue.example${path}`,{method,headers:{authorization:`Bearer ${secret}`,'content-type':'application/json'},body:data===undefined?undefined:JSON.stringify(data)}),env);return {status:response.status,body:await response.json(),headers:response.headers};}
  async function key(role='reader'){return (await call('/v1/keys',owner,'POST',{role,label:'Test'})).body;}
  return {db,owner,call,key,env};
}
const stock=(key='a'.repeat(64),quantity=42,revision=0)=>({revision,owners:[{key,items:quantity?[{itemId:10155,name:'Ceruleum Tank',highQuality:false,quantity}]:[]}]});

test('authentication and role isolation; credentials never stored in plaintext',async()=>{
 const f=await fixture(), reader=await f.key(), publisher=await f.key('publisher');
 assert.equal((await f.call('/v1/catalogue','')).status,401);
 assert.equal((await f.call('/v1/manage',reader.token)).status,403);
 assert.equal((await f.call('/v1/keys',publisher.token,'POST',{role:'reader',label:'x'})).status,403);
 assert.equal((await f.call('/v1/source',reader.token,'PUT',stock())).status,403);
 assert.equal((await f.call('/v1/source',f.owner,'PUT',stock())).status,403);
 assert.ok(!JSON.stringify(f.db.prepare('SELECT * FROM credentials').all()).includes(reader.token));
 assert.equal((await f.call('/v1/catalogue',reader.token)).headers.get('cache-control'),'no-store');
});
test('offline catalogue aggregates separate PCs, with HQ separate and no owner identifiers',async()=>{
 const f=await fixture(), a=await f.key('publisher'),b=await f.key('publisher'),reader=await f.key();
 await f.call('/v1/transfers/grants',f.owner,'PUT',{readerId:reader.id,sourceId:a.id});
 await f.call('/v1/transfers/grants',f.owner,'PUT',{readerId:reader.id,sourceId:b.id});
 assert.equal((await f.call('/v1/source',a.token,'PUT',stock())).status,200);
 const second=stock('b'.repeat(64),8);second.owners[0].items.push({itemId:10155,name:'Ceruleum Tank',highQuality:true,quantity:3});
 assert.equal((await f.call('/v1/source',b.token,'PUT',second)).status,200);
 const view=await f.call('/v1/catalogue',reader.token);
 assert.deepEqual(view.body.items.map(x=>x.quantity),[50,3]);
 assert.ok(view.body.items.every(x=>x.oldestPublishedAt));
 assert.ok(!JSON.stringify(view.body).includes('a'.repeat(64)));
});
test('overlapping owners rejected atomically; independent source cannot erase other PC',async()=>{
 const f=await fixture(),a=await f.key('publisher'),b=await f.key('publisher');
 await f.call('/v1/source',a.token,'PUT',stock());
 assert.equal((await f.call('/v1/source',b.token,'PUT',stock())).status,409);
 assert.equal((await f.call('/v1/source',b.token)).body.revision,0);
 assert.equal((await f.call('/v1/catalogue')).body.items[0].quantity,42);
});
test('replacement removes old rows, stale revisions cannot replay and clear permits reassignment',async()=>{
 const f=await fixture(),a=await f.key('publisher'),b=await f.key('publisher');
 await f.call('/v1/source',a.token,'PUT',stock());
 assert.equal((await f.call('/v1/source',a.token,'PUT',stock('a'.repeat(64),9))).status,409);
 assert.equal((await f.call('/v1/source',a.token,'PUT',stock('a'.repeat(64),0,1))).status,200);
 assert.equal((await f.call('/v1/catalogue')).body.items.length,0);
 assert.equal((await f.call('/v1/source',b.token,'PUT',stock())).status,409);
 assert.equal((await f.call('/v1/source',a.token,'DELETE',{revision:2})).status,200);
 assert.equal((await f.call('/v1/source',b.token,'PUT',stock())).status,200);
});
test('revoking reader rejects later reads; removing PC deletes stock and write access',async()=>{
 const f=await fixture(),p=await f.key('publisher'),r=await f.key();
 await f.call('/v1/source',p.token,'PUT',stock());
 assert.equal((await f.call(`/v1/keys/${r.id}`,f.owner,'DELETE')).status,200);
 assert.equal((await f.call('/v1/catalogue',r.token)).status,401);
 await f.call(`/v1/keys/${p.id}`,f.owner,'DELETE');
 assert.equal((await f.call('/v1/catalogue')).body.items.length,0);
 assert.equal((await f.call('/v1/source',p.token,'PUT',stock())).status,401);
});
test('reject malformed and duplicate counts; strip unrequested identity fields',async()=>{
 const f=await fixture(),p=await f.key('publisher');
 for(const value of [-1,1.5,Number.MAX_SAFE_INTEGER]) assert.equal((await f.call('/v1/source',p.token,'PUT',stock('a'.repeat(64),value))).status,400);
 const duplicate=stock();duplicate.owners.push(duplicate.owners[0]);assert.equal((await f.call('/v1/source',p.token,'PUT',duplicate)).status,400);
 const input=stock();input.characterName='PRIVATE';input.owners[0].retainerName='PRIVATE';input.owners[0].items[0].location='PRIVATE';
 await f.call('/v1/source',p.token,'PUT',input);
 assert.ok(!f.db.prepare('SELECT snapshot FROM sources').get().snapshot.includes('PRIVATE'));
});
test('rate limit and unexpected service failures do not leak credentials or SQL',async()=>{
 const f=await fixture();f.env.RATE_LIMITER={async limit(){return {success:false};}};
 assert.equal((await f.call('/v1/catalogue')).status,429);
 delete f.env.RATE_LIMITER;f.db.close();const response=await f.call('/v1/catalogue');assert.equal(response.status,503);assert.ok(!response.body.error.includes('SELECT'));
});

test('trusted PCs have one-use invitations and cannot inherit catalogue permissions',async()=>{
 const f=await fixture(),reader=await f.key(),publisher=await f.key('publisher'),host=crypto.randomUUID(),guest=crypto.randomUUID();
 for(const access of [reader.token,publisher.token])assert.equal((await f.call('/v1/device-links',access,'POST',{peerId:host,name:'Main'})).status,403);
 const created=await f.call('/v1/device-links',f.owner,'POST',{peerId:host,name:'Main'});assert.equal(created.status,201);
 const {token:hostToken,invite}=created.body;
 assert.equal((await f.call('/v1/device-link',invite)).status,401);
 assert.equal((await f.call('/v1/device-link',reader.token)).status,401);
 assert.equal((await f.call('/v1/catalogue',hostToken)).status,401);
 const joined=await f.call('/v1/device-links/redeem',invite,'POST',{peerId:guest,name:'Second'});assert.equal(joined.status,201);
 assert.equal(joined.body.hostPeerId,host);
 assert.equal((await f.call('/v1/device-links/redeem',invite,'POST',{peerId:crypto.randomUUID(),name:'Third'})).status,401);
 const state=await f.call('/v1/device-link',hostToken);assert.equal(state.body.guestPeerId,guest);
 assert.ok(!JSON.stringify(state.body).includes(joined.body.token));
 const raw=JSON.stringify(f.db.prepare('SELECT * FROM device_links').all());
 for(const secret of [invite,hostToken,joined.body.token])assert.ok(!raw.includes(secret));
 assert.equal((await f.call('/v1/source',joined.body.token,'PUT',stock())).status,401);
});

test('device rendezvous restricts endpoint updates to coordinator and private IPv4; revocation disconnects both',async()=>{
 const f=await fixture(),host=crypto.randomUUID(),guest=crypto.randomUUID();
 const created=(await f.call('/v1/device-links',f.owner,'POST',{peerId:host,name:'Main'})).body;
 const joined=(await f.call('/v1/device-links/redeem',created.invite,'POST',{peerId:guest,name:'Second'})).body;
 for(const address of ['8.8.8.8','127.0.0.1','169.254.169.254','10.0.0.999','https://evil.example','192.168.1.01'])
   assert.equal((await f.call('/v1/device-link',created.token,'PUT',{address,port:45874})).status,400);
 assert.equal((await f.call('/v1/device-link',created.token,'PUT',{address:'192.168.1.20',port:45874})).status,200);
 const seen=await f.call('/v1/device-link',joined.token,'PUT',{address:'192.168.1.66',port:1});
 assert.equal(seen.body.address,'192.168.1.20');assert.equal(seen.body.port,45874);assert.ok(seen.body.hostSeen);assert.ok(seen.body.guestSeen);
 await f.call('/v1/device-link',created.token,'DELETE');
 for(const secret of [created.token,joined.token])assert.equal((await f.call('/v1/device-link',secret)).status,401);
});

test('expired device invitation and duplicated PC identity are rejected',async()=>{
 const f=await fixture(),host=crypto.randomUUID();
 const created=(await f.call('/v1/device-links',f.owner,'POST',{peerId:host,name:'Main'})).body;
 assert.equal((await f.call('/v1/device-links/redeem',created.invite,'POST',{peerId:host,name:'Clone'})).status,409);
 f.db.prepare('UPDATE device_links SET invite_expires=?').run('2000-01-01T00:00:00.000Z');
 assert.equal((await f.call('/v1/device-links/redeem',created.invite,'POST',{peerId:crypto.randomUUID(),name:'Late'})).status,401);
});

test('concurrent invite claims yield exactly one trusted worker',async()=>{
 const f=await fixture(),host=crypto.randomUUID();
 const created=(await f.call('/v1/device-links',f.owner,'POST',{peerId:host,name:'Main'})).body;
 const results=await Promise.all([1,2].map(i=>f.call('/v1/device-links/redeem',created.invite,'POST',{peerId:crypto.randomUUID(),name:`Guest ${i}`})));
 assert.equal(results.filter(x=>x.status===201).length,1);
 assert.equal(f.db.prepare('SELECT count(*) AS n FROM device_links WHERE guest_peer IS NOT NULL').get().n,1);
});

async function transferFixture(){
 const f=await fixture(),p=await f.key('publisher'),r=await f.key(),host=crypto.randomUUID(),guest=crypto.randomUUID();
 const items=[{itemId:10155,highQuality:false,name:'Ceruleum Tank',quantity:100}];
 const offer={revision:0,enabled:true,peerId:host,label:'Fuel stock',items};
 assert.equal((await f.call('/v1/transfers/offer',p.token,'PUT',offer)).status,200);
 const grant={readerId:r.id,sourceId:p.id};assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',grant)).status,200);
 const request={id:crypto.randomUUID(),sourceId:p.id,guestPeer:guest,recipient:{contentId:'18014498570037335',name:'Friend Alt',world:'Faerie'},items};
 return {...f,p,r,host,guest,items,offer,grant,request};
}
test('ordinary readers cannot request or control publishers; explicit grant exposes only allowed offers',async()=>{
 const f=await transferFixture(),outsider=await f.key();
 assert.deepEqual((await f.call('/v1/transfers/offers',outsider.token)).body,[]);
 assert.equal((await f.call('/v1/transfers/orders',outsider.token,'POST',f.request)).status,409);
 assert.equal((await f.call('/v1/transfers/grants',f.r.token,'PUT',f.grant)).status,403);
 assert.equal((await f.call('/v1/transfers/offer',f.r.token,'PUT',f.offer)).status,403);
 assert.equal((await f.call('/v1/transfers/orders',f.p.token,'POST',f.request)).status,403);
 const offers=(await f.call('/v1/transfers/offers',f.r.token)).body;
 assert.equal(offers.length,1);assert.equal(offers[0].items[0].quantity,100);assert.ok(!JSON.stringify(offers).includes(f.host));
});
test('requests reserve stock atomically, reject excess and keep retries idempotent',async()=>{
 const f=await transferFixture(),other=await f.key();
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,readerId:other.id});
 const a={...f.request,items:[{...f.items[0],quantity:60}]},b={...f.request,id:crypto.randomUUID(),guestPeer:crypto.randomUUID(),items:[{...f.items[0],quantity:60}]};
 const results=await Promise.all([f.call('/v1/transfers/orders',f.r.token,'POST',a),f.call('/v1/transfers/orders',other.token,'POST',b)]);
 assert.equal(results.filter(r=>r.status===201).length,1);assert.equal(results.filter(r=>r.status===409).length,1);
 const winner=results[0].status===201?{key:f.r.token,request:a}:{key:other.token,request:b};
 assert.equal((await f.call('/v1/transfers/orders',winner.key,'POST',winner.request)).status,200);
 assert.equal((await f.call('/v1/transfers/orders',winner.key,'POST',{...winner.request,items:f.items})).status,409);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,40);
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:1})).status,409);
});
test('unknown items, HQ substitution, invalid counts, duplicate lines and recipient precision are rejected',async()=>{
 const f=await transferFixture();
 for(const items of [[{...f.items[0],quantity:101}],[{...f.items[0],highQuality:true}],[{...f.items[0],itemId:99999}]])assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items})).status,409);
 for(const quantity of [0,-1,1.5,1000000001])assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[{...f.items[0],quantity}]})).status,400);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[...f.items,...f.items]})).status,400);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,recipient:{...f.request.recipient,contentId:18014498570037335}})).status,400);
 const good=await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);assert.equal(good.body.recipient.contentId,'18014498570037335');
});

test('background refresh cannot restore stock reserved after its preflight, and retries after cancellation',async()=>{
 const f=await transferFixture();
 const before=(await f.call('/v1/transfers/offer',f.p.token)).body;
 assert.deepEqual((await f.call('/v1/transfers/orders',f.p.token)).body,[]);
 const request={...f.request,items:[{...f.items[0],quantity:60}]};
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',request)).status,201);
 const refresh={...f.offer,revision:before.revision,items:[{...f.items[0],quantity:200}]};
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',refresh)).status,409);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,40);
 await f.call(`/v1/transfers/orders/${request.id}/cancel`,f.r.token,'POST',{});
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',refresh)).status,200);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,200);
 // A stale snapshot must not overwrite the successful refresh either.
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',refresh)).status,409);
 const active={...request,id:crypto.randomUUID()};
 await f.call('/v1/transfers/orders',f.r.token,'POST',active);
 await f.call(`/v1/transfers/orders/${active.id}/claim`,f.p.token,'POST',{});
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',{...refresh,revision:before.revision+1})).status,409);
});
test('queued cancellation releases reservation; active cancellation requires supplier reconciliation',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`;
 assert.equal((await f.call(path+'/cancel',f.r.token,'POST',{})).status,200);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,100);
 const request={...f.request,id:crypto.randomUUID()};await f.call('/v1/transfers/orders',f.r.token,'POST',request);
 const active=`/v1/transfers/orders/${request.id}`;
 assert.equal((await f.call(active+'/claim',f.r.token,'POST',{})).status,403);
 assert.equal((await f.call(active+'/claim',f.p.token,'POST',{})).status,200);
 assert.equal((await f.call(active+'/cancel',f.r.token,'POST',{})).status,409);
});
test('claim requires recipient presence and grants; per-source active jobs are serialized',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[{...f.items[0],quantity:50}]});
 const path=`/v1/transfers/orders/${f.request.id}`;
 f.db.prepare('UPDATE transfer_orders SET guest_seen=?').run('2000-01-01T00:00:00Z');
 assert.equal((await f.call(path+'/claim',f.p.token,'POST',{})).status,409);
 await f.call(path+'/presence',f.r.token,'POST',{});assert.equal((await f.call(path+'/claim',f.p.token,'POST',{})).status,200);
 const other=await f.key();await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,readerId:other.id});
 const second={...f.request,id:crypto.randomUUID(),guestPeer:crypto.randomUUID(),items:[{...f.items[0],quantity:50}]};
 await f.call('/v1/transfers/orders',other.token,'POST',second);
 assert.equal((await f.call(`/v1/transfers/orders/${second.id}/claim`,f.p.token,'POST',{})).status,409);
});
test('delivery exchange rejects unrelated readers, guest commands and private inventory sync; revocation stops messages',async()=>{
 const f=await transferFixture(),other=await f.key();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`;await f.call(path+'/claim',f.p.token,'POST',{});
 const msg={id:crypto.randomUUID(),kind:'command',payload:'{}'},input={after:0,messages:[msg]};
 assert.equal((await f.call(path+'/exchange',other.token,'POST',input)).status,403);
 assert.equal((await f.call(path+'/exchange',f.r.token,'POST',input)).status,400);
 assert.equal((await f.call(path+'/exchange',f.p.token,'POST',{...input,messages:[{...msg,kind:'inventory-sync'}]})).status,400);
 assert.equal((await f.call(path+'/exchange',f.p.token,'POST',input)).status,200);
 assert.equal((await f.call(path+'/exchange',f.p.token,'POST',input)).status,200);
 const received=await f.call(path+'/exchange',f.r.token,'POST',{after:0,messages:[]});assert.equal(received.body.messages.length,1);
 await f.call('/v1/transfers/grants',f.owner,'DELETE',f.grant);
 assert.equal((await f.call(path+'/exchange',f.r.token,'POST',{after:0,messages:[]})).status,403);
 assert.equal((await f.call(path+'/exchange',f.p.token,'POST',input)).status,403);
 assert.equal(f.db.prepare('SELECT state FROM transfer_orders').get().state,'active');
});
test('ended-job stop and acknowledgment are restricted to the correct delivery side',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`;await f.call(path+'/claim',f.p.token,'POST',{});
 const send=(key,kind)=>f.call(path+'/exchange',key,'POST',{after:0,messages:[{id:crypto.randomUUID(),kind,payload:'{}'}]});
 assert.equal((await send(f.p.token,'end-job')).status,200);
 assert.equal((await send(f.r.token,'job-ended')).status,200);
 assert.equal((await send(f.r.token,'end-job')).status,400);
 assert.equal((await send(f.p.token,'job-ended')).status,400);
 const outsider=await f.key();assert.equal((await send(outsider.token,'job-ended')).status,403);
});

test('settling consumes reservation once, persists receipt, and permits fresh stock after completion',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`;await f.call(path+'/claim',f.p.token,'POST',{});
 const receipt=JSON.stringify({items:[{itemId:10155,delivered:50,shortage:50}]});
 assert.equal((await f.call(path+'/finish',f.r.token,'POST',{receipt})).status,403);
 assert.equal((await f.call(path+'/finish',f.p.token,'POST',{receipt})).status,200);
 assert.equal((await f.call(path+'/finish',f.p.token,'POST',{receipt})).status,200);
 assert.equal(JSON.parse((await f.call(path,f.r.token)).body.receipt).items[0].delivered,50);
 const offer=(await f.call('/v1/transfers/offer',f.p.token)).body;assert.equal(offer.revision,2);assert.equal(JSON.parse(offer.items)[0].quantity,0);
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:2,items:[{...f.items[0],quantity:50}]})).status,200);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,50);
});

test('revoking a reader never releases active delivery stock for a second request',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`;await f.call(path+'/claim',f.p.token,'POST',{});
 assert.equal((await f.call(`/v1/keys/${f.r.id}`,f.owner,'DELETE')).status,200);
 assert.equal(f.db.prepare('SELECT state FROM transfer_orders WHERE id=?').get(f.request.id).state,'active');
 assert.equal((await f.call(path+'/exchange',f.r.token,'POST',{after:0,messages:[]})).status,401);
 const other=await f.key();await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,readerId:other.id});
 assert.equal((await f.call('/v1/transfers/offers',other.token)).body[0].items[0].quantity,0);
 assert.equal((await f.call(path+'/finish',f.p.token,'POST',{receipt:'{"outcome":"Ended"}'})).status,200);
});

test('an empty refresh removes requestable stock rather than retaining an obsolete positive count',async()=>{
 const f=await transferFixture();
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:1,items:[]})).status,200);
 assert.deepEqual((await f.call('/v1/transfers/offers',f.r.token)).body[0].items,[]);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',f.request)).status,409);
});
async function deliveredFixture(price=25,quantity=60){
 const f=await transferFixture();
 if(price!=null){const saved=await f.call('/v1/billing/prices',f.owner,'PUT',{revision:0,items:[{itemId:10155,highQuality:false,unitPrice:price}]});assert.equal(saved.status,200);f.request.priceRevision=saved.body.revision;}
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',f.request)).status,201);
 const path=`/v1/transfers/orders/${f.request.id}`;
 assert.equal((await f.call(path+'/claim',f.p.token,'POST',{})).status,200);
 const receipt=JSON.stringify({Items:[{ItemId:10155,HighQuality:false,Delivered:quantity}]});
 assert.equal((await f.call(path+'/finish',f.p.token,'POST',{receipt})).status,200);
 f.invoice={id:crypto.randomUUID(),requestIds:[f.request.id],prices:[]};return f;
}
test('prices are owner-only, revision guarded, separated by quality and quoted before requests',async()=>{
 const f=await transferFixture(),prices={revision:0,items:[{itemId:10155,highQuality:false,unitPrice:25},{itemId:10155,highQuality:true,unitPrice:50}]};
 assert.equal((await f.call('/v1/billing/prices',f.p.token,'PUT',prices)).status,403);
 assert.equal((await f.call('/v1/billing/prices',f.owner,'PUT',prices)).status,200);
 assert.equal((await f.call('/v1/billing/prices',f.owner,'PUT',prices)).status,409);
 const offers=(await f.call('/v1/transfers/offers',f.r.token)).body;assert.equal(offers[0].prices.length,1);assert.equal(offers[0].prices[0].unitPrice,25);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',f.request)).status,412);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,priceRevision:1})).status,201);
});
test('invoices charge delivered amounts at frozen prices, retain receipts and cannot invoice twice',async()=>{
 const f=await deliveredFixture();
 await f.call('/v1/billing/prices',f.owner,'PUT',{revision:1,items:[{itemId:10155,highQuality:false,unitPrice:99}]});
 const created=await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);assert.equal(created.status,201);assert.equal(created.body.total,1500);assert.equal(created.body.lines[0].unitPrice,25);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice)).status,200);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',{...f.invoice,id:crypto.randomUUID()})).status,409);
 const requests=(await f.call('/v1/billing/requests',f.owner)).body.items;assert.equal(requests[0].invoiceId,f.invoice.id);
 assert.equal(f.db.prepare('SELECT count(*) AS n FROM invoices').get().n,1);
});
test('unpriced deliveries require an explicit price, including free, without rewriting the request',async()=>{
 const f=await deliveredFixture(null);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice)).status,409);
 f.invoice.prices=[{itemId:10155,highQuality:false,unitPrice:0}];
 const created=await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);assert.equal(created.status,201);assert.equal(created.body.total,0);assert.equal(created.body.lines[0].manualPrice,true);
 assert.equal(f.db.prepare('SELECT prices FROM transfer_orders').get().prices,'[]');
});
test('invoices isolate friends and publishers, survive publisher removal, and payment is explicit',async()=>{
 const f=await deliveredFixture(),other=await f.key(),otherPc=await f.key('publisher');
 await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 assert.equal((await f.call('/v1/billing/invoices',f.r.token)).body.items.length,1);
 assert.equal((await f.call('/v1/billing/invoices',other.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/invoices',otherPc.token)).body.items.length,0);
 const path=`/v1/billing/invoices/${f.invoice.id}/payment`;
 assert.equal((await f.call(path,f.r.token,'PUT',{paid:true,note:'',revision:1})).status,403);
 assert.equal((await f.call(path,f.owner,'PUT',{paid:true,note:'Paid manually',revision:1})).status,200);
 assert.equal((await f.call(path,f.owner,'PUT',{paid:false,note:'',revision:1})).status,409);
 await f.call(`/v1/keys/${f.p.id}`,f.owner,'DELETE');
 assert.equal((await f.call('/v1/billing/invoices',otherPc.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/invoices',f.owner)).body.items[0].paid,true);
});
test('invalid quantities, duplicate receipt lines and unsafe integer totals never create invoices',async()=>{
 for(const delivered of [-1,101,1.5]){const f=await deliveredFixture(25,delivered);assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice)).status,409);assert.equal(f.db.prepare('SELECT count(*) n FROM invoices').get().n,0);}
 const f=await deliveredFixture(); const item={ItemId:10155,HighQuality:false,Delivered:2};f.db.prepare('UPDATE transfer_orders SET receipt=?').run(JSON.stringify({Items:[item,item]}));
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice)).status,409);
});
test('multi-request aggregation rejects mixed friends and makes one invoice for one friend',async()=>{
 const f=await deliveredFixture(),r2=await f.key(),second=crypto.randomUUID();
 f.db.prepare(`INSERT INTO transfer_orders(id,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,receipt,prices) SELECT ?,source_id,?,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,receipt,prices FROM transfer_orders WHERE id=?`).run(second,r2.id,f.request.id);
 f.invoice.requestIds.push(second);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice)).status,400);
 f.db.prepare('UPDATE transfer_orders SET reader_id=? WHERE id=?').run(f.r.id,second);
 const response=await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);assert.equal(response.status,201);assert.equal(response.body.total,3000);assert.equal(response.body.requestIds.length,2);
});
test('a full 100-delivery invoice uses one order query and one atomic set of request links',async()=>{
 const f=await deliveredFixture();
 const clone=f.db.prepare(`INSERT INTO transfer_orders(id,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,receipt,prices)
  SELECT ?,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at,guest_seen,receipt,prices FROM transfer_orders WHERE id=?`);
 for(let i=1;i<100;i++){const id=crypto.randomUUID();clone.run(id,f.request.id);f.invoice.requestIds.push(id);}
 const sql=[],prepare=f.env.DB.prepare;
 f.env.DB.prepare=query=>{sql.push(query);return prepare(query);};
 const result=await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 assert.equal(result.status,201);assert.equal(result.body.total,150000);
 assert.deepEqual(result.body.lines.map(line=>line.requestId),[...f.invoice.requestIds].sort());
 assert.equal(sql.filter(query=>query.includes('FROM transfer_orders')).length,1);
 assert.equal(sql.filter(query=>query.includes('INSERT INTO invoice_requests')).length,1);
 assert.equal(f.db.prepare('SELECT count(*) n FROM invoice_requests WHERE invoice_id=? AND source_id=?').get(f.invoice.id,f.p.id).n,100);
 const fresh=crypto.randomUUID();clone.run(fresh,f.request.id);
 const conflict={...f.invoice,id:crypto.randomUUID(),requestIds:[fresh,f.request.id]};
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',conflict)).status,409);
 assert.equal(f.db.prepare('SELECT count(*) n FROM invoices').get().n,1);
 assert.equal(f.db.prepare('SELECT count(*) n FROM invoice_requests WHERE request_id=?').get(fresh).n,0);
});
test('automatic payment patterns are validated, shared and snapshotted into queued tasks',async()=>{
 const f=await deliveredFixture(),id=crypto.randomUUID();
 const profile={id,peerId:f.host,label:'Automatic mannequin',characterId:'18014498570037335',characterName:'Seller',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:0,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249,paymentPatterns:' copper, brass ring '};
 for(const paymentPatterns of ['',', ,','a'.repeat(201),Array.from({length:17},(_,i)=>`item${i}`).join(','),42])
  assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',{...profile,paymentPatterns})).status,400);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',{...profile,itemId:4422})).status,400);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',{...profile,paymentPatterns:null})).status,400);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',profile)).status,200);
 assert.equal((await f.call('/v1/billing/profiles',f.owner)).body[0].paymentPatterns,'copper, brass ring');
 await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 const intent={id:crypto.randomUUID(),invoiceId:f.invoice.id,profileId:id};
 const queued=await f.call('/v1/billing/listings',f.owner,'POST',intent);
 assert.equal(queued.status,201); assert.equal(queued.body.profile.paymentPatterns,'copper, brass ring');
 await f.call('/v1/billing/profiles',f.p.token,'PUT',{...profile,paymentPatterns:'bronze'});
 assert.equal((await f.call('/v1/billing/listings',f.owner)).body[0].profile.paymentPatterns,'copper, brass ring');
 assert.equal((await f.call('/v1/billing/invoices',f.owner)).body.items[0].paid,false);
});

test('mannequin tasks use assigned publisher profiles, exclusive claims and never mark payment',async()=>{
 const f=await deliveredFixture(),other=await f.key('publisher'),id=crypto.randomUUID();
 const profile={id,peerId:f.host,label:'FC mannequin',characterId:'18014498570037335',characterName:'Seller',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:5001,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249};
 assert.equal((await f.call('/v1/billing/profiles',f.r.token,'PUT',profile)).status,403);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',profile)).status,200);
 assert.equal((await f.call('/v1/billing/profiles',other.token,'PUT',profile)).status,403);
 assert.equal((await f.call('/v1/billing/profiles',f.owner)).body.length,1);
 await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 const intent={id:crypto.randomUUID(),invoiceId:f.invoice.id,profileId:id};
 assert.equal((await f.call('/v1/billing/listings',other.token,'POST',intent)).status,403);
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',intent)).status,201);
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',intent)).status,200);
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',{...intent,id:crypto.randomUUID()})).status,409);
 const path=`/v1/billing/listings/${intent.id}`,claimId=crypto.randomUUID();
 assert.equal((await f.call(path,other.token,'PUT',{state:'active',detail:'',claimId})).status,403);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'created',detail:'',claimId})).status,409);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'active',detail:'',claimId})).status,200);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'active',detail:'',claimId:crypto.randomUUID()})).status,409);
 assert.equal((await f.call(path+'/cancel',f.owner,'POST',{})).status,409);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'created',detail:'Verified item and price',claimId})).status,200);
 assert.equal((await f.call('/v1/billing/invoices',f.owner)).body.items[0].paid,false);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'active',detail:'',claimId})).status,409);
});
test('mannequin attention requires inspection and cancellation before a new task; invalid profiles rejected',async()=>{
 const f=await deliveredFixture(),id=crypto.randomUUID();
 const profile={id,peerId:f.host,label:'FC mannequin',characterId:'18014498570037335',characterName:'Seller',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:5001,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249};
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',{...profile,houseAddress:'/danger'})).status,400);
 await f.call('/v1/billing/profiles',f.p.token,'PUT',profile);await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 const intent={id:crypto.randomUUID(),invoiceId:f.invoice.id,profileId:id};await f.call('/v1/billing/listings',f.owner,'POST',intent);
 const path=`/v1/billing/listings/${intent.id}`,claimId=crypto.randomUUID();
 await f.call(path,f.p.token,'PUT',{state:'active',detail:'',claimId});
 await f.call(path,f.p.token,'PUT',{state:'attention',detail:'Interrupted',claimId});
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'active',detail:'',claimId})).status,409);
 assert.equal((await f.call(path+'/cancel',f.owner,'POST',{})).status,200);
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',{...intent,id:crypto.randomUUID()})).status,201);
});
test('high UUIDs are not omitted from billing pagination',async()=>{
 const f=await deliveredFixture();f.invoice.id='ffffffff-ffff-4fff-afff-ffffffffffff';await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 assert.equal((await f.call('/v1/billing/invoices',f.owner)).body.items[0].id,f.invoice.id);
});

async function removableMannequinFixture() {
 const f=await deliveredFixture();
 const profile={id:crypto.randomUUID(),peerId:f.host,label:'Removable mannequin',characterId:'18014498570037335',characterName:'Seller',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:5001,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249};
 await f.call('/v1/billing/profiles',f.p.token,'PUT',profile);
 await f.call('/v1/billing/invoices',f.owner,'POST',f.invoice);
 return {...f,profile,removePath:`/v1/billing/profiles/${profile.id}`,intent:{id:crypto.randomUUID(),invoiceId:f.invoice.id,profileId:profile.id}};
}

test('registering the same mannequin updates its stable profile and preserves queued snapshots',async()=>{
 const f=await removableMannequinFixture();
 await f.call('/v1/billing/listings',f.owner,'POST',f.intent);
 const before=(await f.call('/v1/billing/listings',f.owner)).body;
 const changed={...f.profile,id:crypto.randomUUID(),label:'Updated mannequin',itemId:0,paymentPatterns:'emperor',highQuality:true,dataId:456};
 const saved=await f.call('/v1/billing/profiles',f.p.token,'PUT',changed);
 assert.equal(saved.status,200);assert.equal(saved.body.updated,true);assert.equal(saved.body.id,f.profile.id);
 const profiles=(await f.call('/v1/billing/profiles',f.owner)).body;
 assert.equal(profiles.length,1);assert.equal(profiles[0].id,f.profile.id);
 assert.equal(profiles[0].label,changed.label);assert.equal(profiles[0].paymentPatterns,'emperor');assert.equal(profiles[0].highQuality,true);assert.equal(profiles[0].dataId,456);
 assert.deepEqual((await f.call('/v1/billing/listings',f.owner)).body,before);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',changed)).body.id,f.profile.id);
});

test('simultaneous registrations of one mannequin produce one row and one canonical identity',async()=>{
 const f=await removableMannequinFixture();
 await f.call(f.removePath,f.owner,'DELETE');
 const saves=await Promise.all(Array.from({length:12},(_,i)=>f.call('/v1/billing/profiles',f.p.token,'PUT',{...f.profile,id:crypto.randomUUID(),label:`Registration ${i}`})));
 assert.ok(saves.every(r=>r.status===200));
 assert.equal(new Set(saves.map(r=>r.body.id)).size,1);
 assert.equal(saves.filter(r=>!r.body.updated).length,1);
 assert.equal((await f.call('/v1/billing/profiles',f.owner)).body.length,1);
});

test('registration identity distinguishes houses, sellers, retainers, positions and publishers',async()=>{
 const f=await removableMannequinFixture(),other=await f.key('publisher');
 for(const changes of [{houseAddress:'ls-house:54:9:9:34'},{characterId:'18014498570037336'},{retainerName:'Another retainer'},{position:[1.05,0,2]},{position:[1,1,2]},{position:[1,0,3]}]) {
  const profile={...f.profile,...changes,id:crypto.randomUUID()};
  const saved=await f.call('/v1/billing/profiles',f.p.token,'PUT',profile);
  assert.equal(saved.status,200);assert.equal(saved.body.updated,false);assert.equal(saved.body.id,profile.id);
 }
 assert.equal((await f.call('/v1/billing/profiles',other.token,'PUT',f.profile)).status,403);
 const otherProfile={...f.profile,id:crypto.randomUUID(),peerId:crypto.randomUUID()};
 assert.equal((await f.call('/v1/billing/profiles',other.token,'PUT',otherProfile)).body.id,otherProfile.id);
 assert.equal((await f.call('/v1/billing/profiles',f.owner)).body.length,8);
});

test('registration removal enforces ownership and preserves invoices and completed listing snapshots',async()=>{
 const f=await removableMannequinFixture(),outsider=await f.key('publisher');
 assert.equal((await f.call(f.removePath,f.r.token,'DELETE')).status,403);
 assert.equal((await f.call(f.removePath,outsider.token,'DELETE')).status,403);
 await f.call('/v1/billing/listings',f.owner,'POST',f.intent);
 const task=`/v1/billing/listings/${f.intent.id}`,claimId=crypto.randomUUID();
 for(const state of ['queued','active','attention']) {
  if(state!=='queued')assert.equal((await f.call(task,f.p.token,'PUT',{state,detail:'Testing',claimId})).status,200);
  assert.equal((await f.call(f.removePath,f.owner,'DELETE')).status,409);
 }
 await f.call(task,f.p.token,'PUT',{state:'created',detail:'Verified',claimId});
 const before=(await f.call('/v1/billing/listings',f.owner)).body;
 assert.equal((await f.call(f.removePath,f.p.token,'DELETE')).status,200);
 assert.equal((await f.call('/v1/billing/profiles',f.owner)).body.length,0);
 assert.deepEqual((await f.call('/v1/billing/listings',f.owner)).body,before);
 assert.equal((await f.call('/v1/billing/invoices',f.owner)).body.items[0].id,f.invoice.id);
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',{...f.intent,id:crypto.randomUUID()})).status,403);
});

test('owner can remove unused registrations and cancelled tasks do not block removal',async()=>{
 const f=await removableMannequinFixture();
 await f.call('/v1/billing/listings',f.owner,'POST',f.intent);
 await f.call(`/v1/billing/listings/${f.intent.id}/cancel`,f.owner,'POST',{});
 assert.equal((await f.call(f.removePath,f.owner,'DELETE')).status,200);
 assert.equal((await f.call('/v1/billing/listings',f.owner)).body[0].state,'cancelled');
 const g=await removableMannequinFixture();
 assert.equal((await g.call(g.removePath,g.owner,'DELETE')).status,200);
});

test('background publisher polls omit receipts and only dispatch local queued listings',async()=>{
 const f=await removableMannequinFixture(),other=await f.key('publisher');
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',f.intent)).status,201);
 const path='/v1/billing/listings?poll=1';
 assert.deepEqual((await f.call(path,f.p.token)).body.map(t=>t.id),[f.intent.id]);
 assert.deepEqual((await f.call(path+'&shared=true',other.token)).body,[]);
 assert.equal((await f.call(path,f.r.token)).status,403);
 await f.call(`/v1/billing/listings/${f.intent.id}/cancel`,f.owner,'POST',{});
 assert.deepEqual((await f.call(path,f.p.token)).body,[]);
 assert.equal((await f.call('/v1/billing/listings',f.p.token)).body[0].state,'cancelled');
 const orders='/v1/transfers/orders';
 const summary=(await f.call(orders+'?poll=1',f.p.token)).body;
 assert.equal(summary.length,1);assert.equal(summary[0].id,f.request.id);
 assert.equal(summary[0].state,'completed');assert.equal(summary[0].receipt,null);
 assert.equal(summary[0].control,undefined);
 assert.deepEqual((await f.call(orders+'?poll=1',other.token)).body,[]);
 assert.ok((await f.call(orders,f.p.token)).body[0].receipt);
 assert.ok((await f.call(orders+'?poll=1',f.r.token)).body[0].receipt);
 assert.equal((await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:2})).status,200);
 const queued={...f.request,id:crypto.randomUUID(),priceRevision:1,items:[{...f.items[0],quantity:1}]};
 assert.equal((await f.call(orders,f.r.token,'POST',queued)).status,201);
 const open=(await f.call(orders+'?poll=1',f.p.token)).body.find(o=>o.state==='queued');
 assert.equal(open.id,queued.id);assert.equal(open.hostPeer,f.host);assert.ok(open.guestSeen);
});

test('concurrent queue and registration removal cannot create an orphaned pending task',async()=>{
 const f=await removableMannequinFixture(),prepare=f.env.DB.prepare;
 f.env.DB.prepare=sql=>{
  const statement=prepare(sql),run=statement.run;
  if(sql.startsWith('INSERT INTO invoice_listings'))statement.run=async()=>{
   f.db.prepare('DELETE FROM listing_profiles WHERE id=?').run(f.profile.id);
   return run();
  };
  return statement;
 };
 assert.equal((await f.call('/v1/billing/listings',f.owner,'POST',f.intent)).status,409);
 assert.equal(f.db.prepare('SELECT COUNT(*) AS n FROM invoice_listings').get().n,0);
 const g=await removableMannequinFixture();
 await g.call('/v1/billing/listings',g.owner,'POST',g.intent);
 await g.call(`/v1/billing/listings/${g.intent.id}/cancel`,g.owner,'POST',{});
 const original=g.env.DB.prepare;
 g.env.DB.prepare=sql=>{
  const statement=original(sql),run=statement.run;
  if(sql.startsWith('DELETE FROM listing_profiles'))statement.run=async()=>{
   g.db.prepare("UPDATE invoice_listings SET state='queued' WHERE id=?").run(g.intent.id);
   return run();
  };
  return statement;
 };
 assert.equal((await g.call(g.removePath,g.owner,'DELETE')).status,409);
 assert.equal(g.db.prepare('SELECT COUNT(*) AS n FROM listing_profiles').get().n,1);
});

test('trusted publisher PCs share receipts, invoices and profiles without sharing execution rights',async()=>{
 const f=await deliveredFixture(),second=await f.key('publisher'),outsider=await f.key('publisher'),peer=crypto.randomUUID();
 const link=(await f.call('/v1/device-links',f.owner,'POST',{peerId:f.host,name:'Main'})).body;
 const joined=(await f.call('/v1/device-links/redeem',link.invite,'POST',{peerId:peer,name:'Second'})).body;
 assert.equal((await f.call('/v1/billing/device',f.r.token,'POST',{deviceToken:joined.token})).status,403);
 assert.equal((await f.call('/v1/billing/device',second.token,'POST',{deviceToken:token(),peerId:f.host})).status,403);
 assert.equal((await f.call('/v1/billing/device',f.p.token,'POST',{deviceToken:link.token})).status,200);
 assert.equal((await f.call('/v1/billing/device',second.token,'POST',{deviceToken:joined.token})).status,200);
 assert.equal((await f.call('/v1/billing/device',second.token,'POST',{deviceToken:joined.token})).status,200);
 assert.equal((await f.call('/v1/billing/device',outsider.token,'POST',{deviceToken:joined.token})).status,409);
 assert.equal((await f.call('/v1/billing/activity',second.token)).body.items[0].id,f.request.id);
 assert.equal((await f.call('/v1/billing/requests',second.token)).body.items[0].id,f.request.id);
 assert.equal((await f.call('/v1/billing/activity',outsider.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/activity',f.r.token)).status,403);
 assert.equal((await f.call('/v1/billing/invoices',second.token,'POST',f.invoice)).status,201);
 assert.equal((await f.call('/v1/billing/invoices',f.p.token)).body.items[0].id,f.invoice.id);
 assert.equal((await f.call('/v1/billing/invoices',outsider.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/invoices',f.p.token,'POST',{...f.invoice,id:crypto.randomUUID()})).status,409);
 const profile={id:crypto.randomUUID(),peerId:peer,label:'Second PC mannequin',characterId:'18014498570037335',characterName:'Seller',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:5001,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249};
 assert.equal((await f.call('/v1/billing/profiles',second.token,'PUT',profile)).status,200);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token)).body[0].id,profile.id);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token,'PUT',profile)).status,403);
 const intent={id:crypto.randomUUID(),invoiceId:f.invoice.id,profileId:profile.id};
 assert.equal((await f.call('/v1/billing/listings',f.p.token,'POST',intent)).status,201);
 assert.equal((await f.call('/v1/billing/listings',f.p.token)).body.length,0);
 assert.equal((await f.call('/v1/billing/listings?shared=true',f.p.token)).body[0].id,intent.id);
 assert.equal((await f.call('/v1/billing/listings',second.token)).body[0].id,intent.id);
 assert.equal((await f.call(`/v1/billing/listings/${intent.id}`,f.p.token,'PUT',{state:'active',detail:'',claimId:crypto.randomUUID()})).status,403);
 assert.equal((await f.call(`/v1/billing/listings/${intent.id}/cancel`,f.p.token,'POST',{})).status,200);
 // Either trusted publisher can remove the other PC's registration, keeping its task history.
 assert.equal((await f.call(`/v1/billing/profiles/${profile.id}`,outsider.token,'DELETE')).status,403);
 assert.equal((await f.call(`/v1/billing/profiles/${profile.id}`,f.p.token,'DELETE')).status,200);
 assert.equal((await f.call('/v1/billing/profiles',second.token)).body.length,0);
 assert.equal((await f.call('/v1/billing/listings',second.token)).body[0].state,'cancelled');
 await f.call('/v1/billing/profiles',second.token,'PUT',profile);
 // Revoking trust immediately removes cross-PC visibility and mutation authority.
 await f.call('/v1/device-link',link.token,'DELETE');
 assert.equal((await f.call('/v1/billing/requests',second.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/invoices',second.token)).body.items.length,0);
 assert.equal((await f.call('/v1/billing/profiles',f.p.token)).body.length,0);
 assert.equal((await f.call(`/v1/billing/profiles/${profile.id}`,f.p.token,'DELETE')).status,403);
 assert.equal((await f.call(`/v1/billing/invoices/${f.invoice.id}/payment`,second.token,'PUT',{paid:true,note:'',revision:1})).status,403);
 assert.equal((await f.call('/v1/billing/invoices',f.p.token)).body.items.length,1);
});

async function hostedStore(f, options={}) {
 const invite=await f.call('/v1/hosting/invitations',f.owner,'POST',{label:'Approved owner',...options});
 assert.equal(invite.status,201,JSON.stringify(invite.body));
 const owner=token(),publisher=token(),identity={name:'Friend store',ownerHash:await digest(owner),publisherHash:await digest(publisher)};
 const redeemed=await f.call('/v1/hosting/redeem',invite.body.token,'POST',identity);
 assert.equal(redeemed.status,200,JSON.stringify(redeemed.body));
 const base=new URL(redeemed.body.url).pathname.slice(0,-1);
 const call=(path,secret=owner,method='GET',body)=>f.call(base+path,secret,method,body);
 const management=(await call('/v1/manage')).body;
 return {invite:invite.body,identity,owner,publisher,base,call,source:management.sources[0].id};
}

test('hosted store onboarding is owner-authorized, one use, recoverable and isolated from legacy stock',async()=>{
 const f=await fixture(),reader=await f.key(),p=await f.key('publisher');
 await f.call('/v1/source',p.token,'PUT',stock());
 assert.equal((await f.call('/v1/hosting',reader.token)).status,403);
 assert.equal((await f.call('/v1/hosting/invitations',p.token,'POST',{label:'bad'})).status,403);
 const a=await hostedStore(f),b=await hostedStore(f);
 assert.equal((await a.call('/v1/manage')).body.hostingAdmin,false);
 assert.equal((await a.call('/v1/hosting')).status,403);
 assert.equal((await f.call('/v1/hosting',a.owner)).status,403);
 assert.equal((await a.call('/v1/catalogue')).body.items.length,0);
 assert.equal((await a.call('/v1/source',a.publisher,'PUT',stock('a'.repeat(64),13))).status,200);
 assert.equal((await b.call('/v1/source',b.publisher,'PUT',stock('a'.repeat(64),7))).status,200);
 assert.equal((await f.call('/v1/catalogue')).body.items[0].quantity,42);
 assert.equal((await a.call('/v1/catalogue')).body.items[0].quantity,13);
 assert.equal((await b.call('/v1/catalogue')).body.items[0].quantity,7);
 assert.equal((await b.call('/v1/catalogue',a.owner)).status,401);
 assert.equal((await a.call('/v1/catalogue',f.owner)).status,401);
 assert.equal((await f.call('/v1/hosting/redeem',a.invite.token,'POST',a.identity)).status,200);
 assert.equal((await f.call('/v1/hosting/redeem',a.invite.token,'POST',{...a.identity,ownerHash:await digest(token())})).status,409);
 assert.equal((await a.call('/v1/keys/'+b.source,a.owner,'DELETE')).status,404);
 const overview=(await f.call('/v1/hosting')).body;
 assert.equal(overview.stores.length,2);assert.ok(overview.stores.every(s=>s.requests>0));
 assert.ok(!JSON.stringify(overview).includes(a.invite.token));assert.ok(!JSON.stringify(overview).includes(a.identity.ownerHash));
});

test('expired and revoked invitations cannot provision; simultaneous redemptions choose only one identity',async()=>{
 const f=await fixture();
 const invitation=(await f.call('/v1/hosting/invitations',f.owner,'POST',{label:'Expiry'})).body;
 const body={name:'New store',ownerHash:await digest(token()),publisherHash:await digest(token())};
 f.db.prepare('UPDATE hosted_stores SET expires_at=? WHERE id=?').run('2000-01-01',invitation.id);
 assert.equal((await f.call('/v1/hosting/redeem',invitation.token,'POST',body)).status,403);
 await f.call('/v1/hosting/stores/'+invitation.id,f.owner,'PUT',{state:'revoked'});
 assert.equal((await f.call('/v1/hosting/redeem',invitation.token,'POST',body)).status,403);
 const race=(await f.call('/v1/hosting/invitations',f.owner,'POST',{label:'Race'})).body;
 const results=await Promise.all([f.call('/v1/hosting/redeem',race.token,'POST',body),f.call('/v1/hosting/redeem',race.token,'POST',{...body,ownerHash:await digest(token())})]);
 assert.equal(results.filter(r=>r.status===200).length,1);assert.equal(results.filter(r=>r.status===409).length,1);
});

test('hosted quotas, suspension and per-store usage cannot be bypassed using old clients',async()=>{
 const f=await fixture(),a=await hostedStore(f,{maxPublishers:1,maxReaders:1,dailyRequests:1000});
 assert.equal((await a.call('/v1/keys',a.owner,'POST',{role:'publisher',label:'extra'})).status,409);
 assert.equal((await a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'friend'})).status,201);
 assert.equal((await a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'extra'})).status,409);
 assert.equal((await f.call('/v1/hosting/stores/'+a.invite.id,f.owner,'PUT',{state:'suspended'})).status,200);
 assert.equal((await a.call('/v1/source',a.publisher,'PUT',stock())).status,403);
 assert.equal((await a.call('/v1/catalogue')).status,200);
 assert.equal((await f.call('/v1/hosting/stores/'+a.invite.id,f.owner,'PUT',{state:'active',dailyRequests:1000})).status,200);
 f.db.prepare('UPDATE hosting_usage SET requests=1000 WHERE store_id=?').run(a.invite.id);
 assert.equal((await a.call('/v1/catalogue')).status,429);
 assert.equal((await f.call('/v1/catalogue')).status,200);
 // Invalid credentials cannot exhaust another store's allowance.
 const before=f.db.prepare('SELECT requests FROM hosting_usage WHERE store_id=?').get(a.invite.id).requests;
 await a.call('/v1/catalogue',token());await a.call('/v1/device-link',token());
 assert.equal(f.db.prepare('SELECT requests FROM hosting_usage WHERE store_id=?').get(a.invite.id).requests,before);
});

test('store namespace covers the full migrated schema and does not rewrite data literals',async()=>{
 const {storeSchema}=await import('../src/store-schema.mjs'),{tables,scopedSql}=await import('../src/store-scope.mjs');
 const migrated=['0001_catalogue.sql','0002_devices.sql','0003_friend_orders.sql','0004_invoices.sql','0005_shared_billing.sql','0007_friend_items.sql','0008_supplier_status.sql','0009_shop_permissions.sql','0010_delivery_control.sql'].map(p=>readFileSync(new URL('../migrations/'+p,import.meta.url),'utf8')).join('\n');
 assert.equal(storeSchema.replace(/\r/g,''),migrated.replace(/\r/g,''));
 const names=[...storeSchema.matchAll(/CREATE TABLE (?:IF NOT EXISTS )?(\w+)/g)].map(m=>m[1]);
 assert.deepEqual([...tables].sort(),names.sort());
 const id='a'.repeat(32),query="SELECT sources.id,'sources',json_extract(snapshot,'$.store') FROM sources -- sources\n";
 assert.equal(scopedSql(query,id),`SELECT s_${id}_sources.id,'sources',json_extract(snapshot,'$.store') FROM s_${id}_sources -- sources\n`);
 assert.throws(()=>scopedSql(query,'../bad'));
});

test('each friend sees and can request only their items from the same supplier, including catalogue and HQ',async()=>{
 const f=await transferFixture(),b=await f.key();
 const items=[{itemId:2,highQuality:false,name:'Coke',quantity:50},{itemId:3,highQuality:false,name:'Sap',quantity:30},{itemId:4,highQuality:false,name:'Aqueous',quantity:20},{itemId:2,highQuality:true,name:'Coke',quantity:5}];
 await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:1,items});
 await f.call('/v1/source',f.p.token,'PUT',{revision:0,owners:[{key:'a'.repeat(64),items}]});
 const allowed=items.slice(0,2).map(({itemId,highQuality})=>({itemId,highQuality}));
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,items:allowed})).status,200);
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,readerId:b.id,items:items.slice(0,3).map(({itemId,highQuality})=>({itemId,highQuality}))});
 assert.deepEqual((await f.call('/v1/transfers/offers',f.r.token)).body[0].items.map(i=>i.name),['Coke','Sap']);
 assert.deepEqual((await f.call('/v1/transfers/offers',b.token)).body[0].items.map(i=>i.name),['Coke','Sap','Aqueous']);
 assert.equal((await f.call('/v1/catalogue',f.r.token)).body.items.length,2);
 assert.equal((await f.call('/v1/catalogue',b.token)).body.items.length,3);
 for(const item of [items[2],items[3]])assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,id:crypto.randomUUID(),items:[item]})).status,409);
 assert.equal((await f.call('/v1/transfers/orders',b.token,'POST',{...f.request,id:crypto.randomUUID(),items:[items[2]]})).status,201);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[items[0]]})).status,201);
});

test('narrowing items cancels incompatible queued requests but never changes an active delivery',async()=>{
 const f=await transferFixture();
 await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,items:[]})).status,200);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token)).body[0].state,'cancelled');
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items.length,0);
 await f.call('/v1/transfers/grants',f.owner,'PUT',f.grant);
 const next={...f.request,id:crypto.randomUUID()};await f.call('/v1/transfers/orders',f.r.token,'POST',next);
 await f.call('/v1/transfers/orders/'+next.id+'/claim',f.p.token,'POST',{});
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,items:[]})).status,409);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items.length,1);
});

test('new friends see nothing before item access is granted; legacy readers retain previous visibility',async()=>{
 const f=await fixture(),p=await f.key('publisher'),r=await f.key();
 await f.call('/v1/source',p.token,'PUT',stock());
 assert.equal((await f.call('/v1/catalogue',r.token)).body.items.length,0);
 f.db.prepare('DELETE FROM reader_visibility WHERE reader_id=?').run(r.id); // pre-migration reader
 assert.equal((await f.call('/v1/catalogue',r.token)).body.items.length,1);
 await f.call('/v1/transfers/grants',f.owner,'PUT',{readerId:r.id,sourceId:p.id,items:[]});
 assert.equal((await f.call('/v1/catalogue',r.token)).body.items.length,0);
});

test('hosted delivery, billing and device links work end to end without cross-store visibility',async()=>{
 const f=await fixture(),a=await hostedStore(f),b=await hostedStore(f);
 const reader=(await a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'Alice'})).body;
 const grant={readerId:reader.id,sourceId:a.source,items:[{itemId:10155,highQuality:false}]};
 assert.equal((await a.call('/v1/transfers/grants',a.owner,'PUT',grant)).status,200);
 const items=[{itemId:10155,highQuality:false,name:'Fuel',quantity:20}];
 const peer=crypto.randomUUID(),guest=crypto.randomUUID();
 assert.equal((await a.call('/v1/transfers/offer',a.publisher,'PUT',{revision:0,enabled:true,peerId:peer,label:'Main PC',items})).status,200);
 assert.equal((await a.call('/v1/billing/prices',a.owner,'PUT',{revision:0,items:[{itemId:10155,highQuality:false,unitPrice:5}]})).status,200);
 const request={id:crypto.randomUUID(),sourceId:a.source,guestPeer:guest,recipient:{contentId:'123',name:'Recipient',world:'Faerie'},items,priceRevision:1};
 assert.equal((await a.call('/v1/transfers/orders',reader.token,'POST',request)).status,201);
 assert.equal((await a.call('/v1/transfers/orders/'+request.id+'/claim',a.publisher,'POST',{})).status,200);
 assert.equal((await b.call('/v1/transfers/orders/'+request.id,b.publisher)).status,404);
 assert.equal((await a.call('/v1/transfers/orders/'+request.id+'/finish',a.publisher,'POST',{receipt:JSON.stringify({Items:[{ItemId:10155,HighQuality:false,Delivered:20}]})})).status,200);
 const invoice={id:crypto.randomUUID(),requestIds:[request.id],prices:[]};
 assert.equal((await a.call('/v1/billing/invoices',a.owner,'POST',invoice)).status,201);
 assert.equal((await a.call('/v1/billing/invoices',a.owner)).body.items[0].total,100);
 assert.equal((await a.call('/v1/billing/owed',reader.token)).body.items[0].total,100);
 assert.equal((await b.call('/v1/billing/owed',reader.token)).status,401);
 const otherReader=(await b.call('/v1/keys',b.owner,'POST',{role:'reader',label:'Other friend'})).body;
 assert.equal((await b.call('/v1/billing/owed',otherReader.token)).body.items.length,0);
 assert.equal((await b.call('/v1/billing/invoices',b.owner)).body.items.length,0);
 assert.equal((await b.call('/v1/billing/invoices',b.owner,'POST',invoice)).status,403);
 const profile={id:crypto.randomUUID(),peerId:peer,label:'Mannequin',characterId:'123',characterName:'Supplier',world:'Faerie',houseAddress:'ls-house:54:9:9:33',retainerName:'Retainer',itemId:5001,highQuality:false,position:[1,0,2],dataId:123,territoryId:1249};
 assert.equal((await a.call('/v1/billing/profiles',a.publisher,'PUT',profile)).status,200);
 assert.equal((await a.call('/v1/billing/listings',a.owner,'POST',{id:crypto.randomUUID(),invoiceId:invoice.id,profileId:profile.id})).status,201);
 assert.equal((await b.call('/v1/billing/profiles',b.owner)).body.length,0);
 const link=(await a.call('/v1/device-links',a.owner,'POST',{peerId:peer,name:'Host'})).body;
 assert.equal((await b.call('/v1/device-links/redeem',link.invite,'POST',{peerId:guest,name:'Other PC'})).status,401);
 assert.equal((await a.call('/v1/device-links/redeem',link.invite,'POST',{peerId:guest,name:'Other PC'})).status,201);
 assert.equal((await a.call('/v1/billing/device',a.publisher,'POST',{deviceToken:link.token})).status,200);
});

test('store cap and concurrent reader quota are atomic, selected access excludes future items',async()=>{
 const f=await fixture(),a=await hostedStore(f,{maxReaders:1});
 const created=await Promise.all(Array.from({length:5},()=>a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'Test'})));
 assert.equal(created.filter(r=>r.status===201).length,1);
 assert.ok(created.filter(r=>r.status!==201).every(r=>r.status===409));
 for(let i=1;i<20;i++)assert.equal((await f.call('/v1/hosting/invitations',f.owner,'POST',{label:'Invite '+i})).status,201);
 assert.equal((await f.call('/v1/hosting/invitations',f.owner,'POST',{label:'Overflow'})).status,409);
 const g=await transferFixture();
 await g.call('/v1/transfers/grants',g.owner,'PUT',{...g.grant,items:[{itemId:10155,highQuality:false}]});
 await g.call('/v1/transfers/offer',g.p.token,'PUT',{...g.offer,revision:1,items:[...g.items,{itemId:2,highQuality:false,name:'New item',quantity:50}]});
 assert.equal((await g.call('/v1/transfers/offers',g.r.token)).body[0].items.length,1);
});

test('owed invoices are reader-isolated and track listing readiness and owner-recorded payment',async()=>{
 const f=await removableMannequinFixture(),other=await f.key();
 for(const secret of [f.owner,f.p.token])assert.equal((await f.call('/v1/billing/owed',secret)).status,403);
 assert.equal((await f.call('/v1/billing/owed',other.token)).body.items.length,0);
 let item=(await f.call('/v1/billing/owed',f.r.token)).body.items[0];
 assert.equal(item.id,f.invoice.id);assert.equal(item.payment,null);assert.equal(item.total,1500);
 await f.call('/v1/billing/listings',f.owner,'POST',f.intent);
 assert.equal((await f.call('/v1/billing/owed',f.r.token)).body.items[0].payment.state,'queued');
 const path=`/v1/billing/listings/${f.intent.id}`,claimId=crypto.randomUUID();
 const gear={itemId:f.profile.itemId,highQuality:f.profile.highQuality,name:'Copper Ring'};
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'active',claimId,detail:'',paymentItem:gear})).status,400);
 await f.call(path,f.p.token,'PUT',{state:'active',claimId,detail:'Private internal diagnostic'});
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'created',claimId,detail:'',paymentItem:{...gear,itemId:gear.itemId+1}})).status,400);
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'created',claimId,detail:'Listed',paymentItem:gear})).status,200);
 item=(await f.call('/v1/billing/owed',f.r.token)).body.items[0];
 assert.equal(item.payment.state,'created');assert.deepEqual(item.payment.item,gear);
 assert.equal(item.payment.houseAddress,f.profile.houseAddress);assert.equal(item.payment.retainer,f.profile.retainerName);
 for(const key of ['readerId','note','sourceId','profile','peerId','characterId','position','detail','paymentPatterns'])assert.ok(!JSON.stringify(item).includes('"'+key+'":'));
 const paid=`/v1/billing/invoices/${f.invoice.id}/payment`;
 assert.equal((await f.call(paid,f.r.token,'PUT',{paid:true,note:'',revision:1})).status,403);
 await f.call(paid,f.owner,'PUT',{paid:true,note:'Internal note',revision:1});
 item=(await f.call('/v1/billing/owed',f.r.token)).body.items[0];assert.equal(item.paid,true);assert.ok(item.paidAt);
 await f.call(`/v1/keys/${f.r.id}`,f.owner,'DELETE');
 assert.equal((await f.call('/v1/billing/owed',f.r.token)).status,401);
});

test('owed invoices paginate beyond 100 with per-invoice listing selection and cancelled attempts excluded',async()=>{
 const f=await removableMannequinFixture();
 await f.call('/v1/billing/listings',f.owner,'POST',f.intent);
 await f.call(`/v1/billing/listings/${f.intent.id}/cancel`,f.owner,'POST',{});
 assert.equal((await f.call('/v1/billing/owed',f.r.token)).body.items[0].payment,null);
 for(let n=0;n<105;n++){
  const id=crypto.randomUUID();
  f.db.prepare('INSERT INTO invoices(id,reader_id,friend_label,created_at,lines,total,request_ids,fingerprint) SELECT ?,reader_id,friend_label,created_at,lines,total,request_ids,? FROM invoices WHERE id=?').run(id,id,f.invoice.id);
 }
 const first=(await f.call('/v1/billing/owed',f.r.token)).body;
 assert.equal(first.items.length,100);assert.ok(first.next);
 const second=(await f.call('/v1/billing/owed?before='+first.next,f.r.token)).body;
 assert.equal(second.items.length,6);assert.equal(second.next,null);
 assert.equal(new Set([...first.items,...second.items].map(x=>x.id)).size,106);
 assert.ok([...first.items,...second.items].every(x=>x.payment===null));
 const intent={...f.intent,id:crypto.randomUUID()};await f.call('/v1/billing/listings',f.owner,'POST',intent);
 const path=`/v1/billing/listings/${intent.id}`,claimId=crypto.randomUUID();
 await f.call(path,f.p.token,'PUT',{state:'active',claimId,detail:''});
 assert.equal((await f.call(path,f.p.token,'PUT',{state:'created',claimId,detail:''})).status,200);
 const all=[...(await f.call('/v1/billing/owed',f.r.token)).body.items,...(await f.call('/v1/billing/owed?before='+first.next,f.r.token)).body.items];
 assert.equal(all.filter(i=>i.payment!==null).length,1);
 assert.equal(all.find(i=>i.id===f.invoice.id).payment.item.itemId,f.profile.itemId);
});

test('owner stock includes reservations older than the recent-order limit and remains publisher scoped',async()=>{
 const f=await transferFixture(), other=await f.key('publisher');
 const requested={...f.request,items:[{...f.items[0],quantity:40}]};
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',requested)).status,201);
 f.db.prepare('UPDATE transfer_orders SET created_at=? WHERE id=?').run('2000-01-01T00:00:00Z',requested.id);
 // Fill history with cancelled requests newer than the outstanding reservation.
 for(let n=0;n<101;n++) {
  f.db.prepare(`INSERT INTO transfer_orders(id,source_id,reader_id,host_peer,guest_peer,recipient,items,state,created_at)
   SELECT ?,source_id,reader_id,host_peer,guest_peer,recipient,items,'cancelled',? FROM transfer_orders WHERE id=?`)
   .run(crypto.randomUUID(),new Date().toISOString(),requested.id);
 }
 assert.equal((await f.call('/v1/transfers/orders',f.p.token)).body.length,100);
 const own=(await f.call('/v1/transfers/offer',f.p.token)).body;
 assert.deepEqual(own.stock,[{itemId:10155,highQuality:false,published:100,reserved:40}]);
 assert.equal(Object.hasOwn(own,'reservations'),false);
 assert.deepEqual((await f.call('/v1/transfers/offer',other.token)).body.stock,[]);
 assert.equal((await f.call('/v1/transfers/offer',f.r.token)).status,403);
 await f.call(`/v1/transfers/orders/${requested.id}/claim`,f.p.token,'POST',{});
 assert.deepEqual((await f.call('/v1/transfers/offer',f.p.token)).body.stock,own.stock);
});

test('supplier readiness is advisory, scoped and expires; stock breakdown excludes hidden items',async()=>{
 const f=await transferFixture(), outsider=await f.key(), other=await f.key('publisher');
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].delivery.state,'unknown');
 assert.equal((await f.call('/v1/transfers/supplier-status',f.r.token,'PUT',{state:'ready'})).status,403);
 assert.equal((await f.call('/v1/transfers/supplier-status',f.p.token,'PUT',{state:'fake'})).status,400);
 assert.equal((await f.call('/v1/transfers/supplier-status',f.p.token,'PUT',{state:'ready'})).status,200);
 let offer=(await f.call('/v1/transfers/offers',f.r.token)).body[0];
 assert.equal(offer.delivery.state,'ready'); assert.ok(offer.delivery.seenAt);
 assert.deepEqual(offer.stock,[{itemId:10155,highQuality:false,published:100,reserved:0}]);
 await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[{...f.items[0],quantity:40}]});
 offer=(await f.call('/v1/transfers/offers',f.r.token)).body[0];
 assert.equal(offer.items[0].quantity,60); assert.equal(offer.stock[0].reserved,40);
 await f.call('/v1/transfers/supplier-status',other.token,'PUT',{state:'disabled'});
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].delivery.state,'ready');
 assert.deepEqual((await f.call('/v1/transfers/offers',outsider.token)).body,[]);
 f.db.prepare('UPDATE supplier_status SET seen_at=? WHERE source_id=?').run(new Date(Date.now()-151000).toISOString(),f.p.id);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].delivery.state,'unreachable');
 await f.call('/v1/transfers/supplier-status',f.p.token,'PUT',{state:'disabled'});
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].delivery.state,'disabled');
 // Availability reports never release reservations or alter an order.
 assert.equal((await f.call('/v1/transfers/orders',f.r.token)).body[0].state,'queued');
 await f.call('/v1/transfers/orders/'+f.request.id+'/cancel',f.r.token,'POST',{});
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,items:[]});
 assert.deepEqual((await f.call('/v1/transfers/offers',f.r.token)).body[0].stock,[]);
});

test('existing hosted stores upgrade readiness additively and isolate supplier reports',async()=>{
 const f=await fixture(),a=await hostedStore(f),b=await hostedStore(f);
 const id=a.base.split('/')[2];
 f.db.exec(`DROP TABLE s_${id}_supplier_status`);
 f.db.prepare('UPDATE hosted_stores SET schema_version=7 WHERE id=?').run(id);
 const before=(await a.call('/v1/manage')).body;
 assert.equal(f.db.prepare('SELECT schema_version FROM hosted_stores WHERE id=?').get(id).schema_version,10);
 assert.equal((await a.call('/v1/transfers/supplier-status',a.publisher,'PUT',{state:'busy'})).status,200);
 assert.equal((await b.call('/v1/transfers/supplier-status',a.publisher,'PUT',{state:'ready'})).status,401);
 assert.equal(f.db.prepare(`SELECT state FROM s_${id}_supplier_status`).get().state,'busy');
 assert.equal((await a.call('/v1/manage')).body.sources[0].id,before.sources[0].id);
 assert.equal((await b.call('/v1/manage')).status,200);
});

test('unified shop uses My Stock only and view-only permission never permits requests',async()=>{
 const f=await transferFixture(),viewer=await f.key(),outsider=await f.key();
 const allowed=[{itemId:10155,highQuality:false}];
 await f.call('/v1/source',f.p.token,'PUT',stock('a'.repeat(64),999)); // Legacy catalogue disagrees.
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,readerId:viewer.id,items:allowed,canRequest:false})).status,200);
 const shop=(await f.call('/v1/transfers/shop',viewer.token)).body;
 assert.equal(shop[0].items[0].quantity,100);assert.equal(shop[0].canRequest,false);
 assert.deepEqual((await f.call('/v1/transfers/offers',viewer.token)).body,[]); // Old clients cannot request it either.
 assert.deepEqual((await f.call('/v1/transfers/shop',outsider.token)).body,[]);
 assert.equal((await f.call('/v1/transfers/orders',viewer.token,'POST',f.request)).status,409);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',{...f.request,items:[{...f.items[0],quantity:40}]})).status,201);
 assert.equal((await f.call('/v1/transfers/shop',viewer.token)).body[0].items[0].quantity,60);
 assert.equal((await f.call('/v1/transfers/shop',f.r.token)).body[0].items[0].quantity,60);
 assert.equal((await f.call('/v1/transfers/shop',f.r.token)).body[0].canRequest,true);
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'DELETE',{...f.grant,readerId:viewer.id})).status,200);
 assert.deepEqual((await f.call('/v1/transfers/shop',viewer.token)).body,[]);
});

test('view-only narrows queued work, preserves active delivery, and survives old permission editors',async()=>{
 const f=await transferFixture();
 await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,canRequest:false})).status,200);
 assert.equal((await f.call('/v1/transfers/orders',f.r.token)).body[0].state,'cancelled');
 assert.equal((await f.call('/v1/transfers/orders/'+f.request.id+'/claim',f.p.token,'POST',{})).status,403);
 await f.call('/v1/transfers/grants',f.owner,'PUT',f.grant); // Old client omits canRequest.
 assert.equal((await f.call('/v1/transfers/grants')).body[0].canRequest,false);
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,canRequest:'true'})).status,400);
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,canRequest:true});
 const req={...f.request,id:crypto.randomUUID()};
 assert.equal((await f.call('/v1/transfers/orders',f.r.token,'POST',req)).status,201);
 assert.equal((await f.call('/v1/transfers/orders/'+req.id+'/claim',f.p.token,'POST',{})).status,200);
 assert.equal((await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,canRequest:false})).status,409);
 assert.equal((await f.call('/v1/transfers/grants')).body[0].canRequest,true);
});

test('shop previews respect owner and publisher scope; view-only filters items, prices and quality',async()=>{
 const f=await transferFixture(),other=await f.key('publisher');
 const hidden={itemId:2,highQuality:false,name:'Hidden',quantity:50};
 await f.call('/v1/billing/prices',f.owner,'PUT',{revision:0,items:[{itemId:10155,highQuality:false,unitPrice:20},{itemId:2,highQuality:false,unitPrice:99},{itemId:10155,highQuality:true,unitPrice:30}]});
 await f.call('/v1/transfers/offer',f.p.token,'PUT',{...f.offer,revision:1,items:[...f.items,hidden,{...f.items[0],highQuality:true}]});
 await f.call('/v1/transfers/offer',other.token,'PUT',{...f.offer,peerId:crypto.randomUUID()});
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,canRequest:false,items:[{itemId:10155,highQuality:false}]});
 const visible=(await f.call('/v1/transfers/shop',f.r.token)).body[0];
 assert.deepEqual(visible.items.map(i=>[i.itemId,i.highQuality]),[[10155,false]]);
 assert.equal(visible.stock.length,1);assert.deepEqual(visible.prices,[{itemId:10155,highQuality:false,unitPrice:20}]);
 const owner=(await f.call('/v1/transfers/shop')).body, publisher=(await f.call('/v1/transfers/shop',f.p.token)).body;
 assert.equal(owner.length,2);assert.ok(owner.every(o=>o.canRequest===false));
 assert.equal(publisher.length,1);assert.equal(publisher[0].sourceId,f.p.id);assert.equal(publisher[0].canRequest,false);
});
test('shop reads all permitted supplier statuses and per-quality reservations in one stock statement',async()=>{
 const f=await transferFixture(),second=await f.key('publisher');
 const hq={...f.items[0],highQuality:true,quantity:200};
 await f.call('/v1/transfers/offer',second.token,'PUT',{...f.offer,peerId:crypto.randomUUID(),items:[...f.items,hq]});
 await f.call('/v1/transfers/grants',f.owner,'PUT',{...f.grant,sourceId:second.id});
 await f.call('/v1/transfers/supplier-status',second.token,'PUT',{state:'busy'});
 for(const [sourceId,item,quantity] of [[f.p.id,f.items[0],31],[second.id,hq,44],[second.id,hq,12]]) {
  const reader=await f.key();
  await f.call('/v1/transfers/grants',f.owner,'PUT',{readerId:reader.id,sourceId});
  const request={...f.request,id:crypto.randomUUID(),sourceId,items:[{...item,quantity}]};
  assert.equal((await f.call('/v1/transfers/orders',reader.token,'POST',request)).status,201);
 }
 const sql=[],prepare=f.env.DB.prepare;
 f.env.DB.prepare=query=>{sql.push(query);return prepare(query);};
 const {body,status}=await f.call('/v1/transfers/shop',f.r.token);
 assert.equal(status,200);assert.equal(body.length,2);
 assert.equal(sql.filter(query=>/transfer_offers|transfer_orders|supplier_status/.test(query)).length,1);
 const a=body.find(o=>o.sourceId===f.p.id),b=body.find(o=>o.sourceId===second.id);
 assert.equal(a.delivery.state,'unknown');assert.equal(a.items[0].quantity,69);
 assert.equal(b.delivery.state,'busy');assert.deepEqual(b.items.map(i=>i.quantity),[100,144]);
 assert.deepEqual(b.stock.map(i=>i.reserved),[0,56]);
});

test('existing hosted stores upgrade shop permissions without changing grants or crossing tenants',async()=>{
 const f=await fixture(),a=await hostedStore(f),b=await hostedStore(f);
 const id=a.base.split('/')[2],reader=(await a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'Viewer'})).body;
 const source=(await a.call('/v1/manage')).body.sources[0].id;
 await a.call('/v1/transfers/offer',a.publisher,'PUT',{revision:0,enabled:true,peerId:crypto.randomUUID(),label:'Stock',items:[{itemId:10155,highQuality:false,name:'Fuel',quantity:12}]});
 await a.call('/v1/transfers/grants',a.owner,'PUT',{readerId:reader.id,sourceId:source});
 f.db.exec(`DROP TABLE s_${id}_grant_modes`);f.db.prepare('UPDATE hosted_stores SET schema_version=8 WHERE id=?').run(id);
 assert.equal((await a.call('/v1/transfers/shop',reader.token)).body[0].canRequest,true);
 assert.equal(f.db.prepare('SELECT schema_version FROM hosted_stores WHERE id=?').get(id).schema_version,10);
 await a.call('/v1/transfers/grants',a.owner,'PUT',{readerId:reader.id,sourceId:source,canRequest:false});
 assert.equal((await a.call('/v1/transfers/shop',reader.token)).body[0].canRequest,false);
 assert.equal((await b.call('/v1/transfers/shop',reader.token)).status,401);
 assert.deepEqual((await b.call('/v1/transfers/shop')).body,[]);
});

async function controlledFixture() {
 const f=await transferFixture();
 await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`,runId=crypto.randomUUID(),jobId=f.request.id;
 await f.call(path+'/claim',f.p.token,'POST',{});
 const receipt=delivered=>JSON.stringify({Id:runId,Outcome:'Ended',Items:[{ItemId:10155,HighQuality:false,Delivered:delivered}]});
 const progress=(sequence,delivered,hasUncertain=false)=>({runId,jobId,sequence,receipt:receipt(delivered),hasUncertain});
 const stop={runId,jobId,peerId:f.guest,commands:[crypto.randomUUID()]};
 return {...f,path,runId,jobId,receipt,progress,stop};
}

test('fast peer can receive and acknowledge a whole exchange before the sender sees its HTTP response',async()=>{
 const f=await controlledFixture(),original=f.env.DB.batch;
 const send=(key,messages=[],after=0)=>f.call(f.path+'/exchange',key,'POST',{after,messages});
 const commands=['command','query','heartbeat'].map(kind=>({id:crypto.randomUUID(),kind,payload:'{}'}));
 let received;
 f.env.DB.batch=async statements=>{
  const result=await original(statements);
  f.env.DB.batch=original;
  received=(await send(f.r.token)).body.messages;
  await send(f.r.token,[],received.at(-1).sequence);
  return result;
 };
 assert.equal((await send(f.p.token,commands)).status,200);
 assert.deepEqual(received.map(x=>x.message.id),commands.map(c=>c.id));
 assert.equal(f.db.prepare('SELECT count(*) n FROM transfer_messages').get().n,0);
});

test('full mailbox accepts duplicate IDs and rejects new messages until the recipient catches up',async()=>{
 const f=await controlledFixture(),send=messages=>f.call(f.path+'/exchange',f.p.token,'POST',{after:0,messages});
 const command=()=>({id:crypto.randomUUID(),kind:'command',payload:'{}'});
 const commands=Array.from({length:128},command);
 for(let i=0;i<128;i+=32)assert.equal((await send(commands.slice(i,i+32))).status,200);
 assert.equal((await send(commands.slice(-2))).status,200);
 const pending=command();
 assert.equal((await send([pending])).status,429);
 const receive=after=>f.call(f.path+'/exchange',f.r.token,'POST',{after,messages:[]});
 const first=(await receive(0)).body.messages;
 assert.deepEqual(first.map(x=>x.message.id),commands.slice(0,32).map(x=>x.id));
 assert.equal((await receive(first.at(-1).sequence)).body.messages.length,32);
 assert.equal((await send([pending])).status,200);
});

test('permission revoked between mailbox preflight and commit cannot send or acknowledge',async()=>{
 const f=await controlledFixture(),original=f.env.DB.batch;
 const send=(key,kind,after=0)=>f.call(f.path+'/exchange',key,'POST',{after,messages:[{id:crypto.randomUUID(),kind,payload:'{}'}]});
 assert.equal((await send(f.p.token,'command')).status,200);
 f.env.DB.batch=async statements=>{f.db.exec('DELETE FROM transfer_grants');return original(statements);};
 assert.equal((await send(f.r.token,'response',100)).status,403);
 assert.deepEqual(f.db.prepare('SELECT sender FROM transfer_messages').all().map(x=>x.sender),['host']);
});

test('durable stop survives offline supplier and only real per-side acknowledgments allow partial settlement',async()=>{
 const f=await controlledFixture();
 let c=(await f.call(f.path+'/control',f.r.token)).body;
 assert.equal(c.state,'active');assert.equal(c.runId,null);assert.deepEqual(c.events,[]);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',f.progress(1,30,true))).status,200);
 c=(await f.call(f.path+'/stop',f.r.token,'POST',{})).body;
 assert.equal(c.stopRequestedBy,'guest');assert.equal(c.stop,null);assert.equal(c.guestStoppedAt,null);
 assert.equal((await f.call(f.path+'/stopped',f.r.token,'POST',{runId:f.runId,jobId:f.jobId})).status,409);
 assert.equal((await f.call(f.path+'/finish',f.p.token,'POST',{receipt:f.receipt(30)})).status,409);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,0);
 assert.equal((await f.call(f.path+'/stop',f.p.token,'POST',f.stop)).status,200);
 assert.equal((await f.call(f.path+'/stopped',f.p.token,'POST',{runId:f.runId,jobId:f.jobId})).status,200);
 assert.equal((await f.call(f.path+'/finish',f.p.token,'POST',{receipt:f.receipt(30)})).status,409);
 c=(await f.call(f.path+'/control',f.r.token)).body;assert.ok(c.hostStoppedAt);assert.equal(c.guestStoppedAt,null);
 const ack=await f.call(f.path+'/stopped',f.r.token,'POST',{runId:f.runId,jobId:f.jobId});assert.equal(ack.status,200);
 const duplicate=await f.call(f.path+'/stopped',f.r.token,'POST',{runId:f.runId,jobId:f.jobId});
 assert.equal(duplicate.body.guestStoppedAt,ack.body.guestStoppedAt);assert.equal(duplicate.body.events.length,ack.body.events.length);
 assert.equal((await f.call(f.path+'/finish',f.p.token,'POST',{receipt:f.receipt(29)})).status,409);
 assert.equal((await f.call(f.path+'/finish',f.p.token,'POST',{receipt:f.receipt(30)})).status,200);
 const final=(await f.call(f.path+'/control',f.r.token)).body;assert.equal(final.state,'completed');assert.equal(final.events.at(-1).kind,'settled');
 const invoice={id:crypto.randomUUID(),requestIds:[f.jobId],prices:[{itemId:10155,highQuality:false,unitPrice:10}]};
 const made=await f.call('/v1/billing/invoices',f.owner,'POST',invoice);assert.equal(made.status,201);assert.equal(made.body.total,300);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',{...invoice,id:crypto.randomUUID()})).status,409);
});

test('checkpoint validation is monotonic, run-bound, idempotent and malformed writes leave legacy settlement usable',async()=>{
 const f=await controlledFixture();
 for(const x of [{...f.progress(1,0),jobId:crypto.randomUUID()},f.progress(0,0),f.progress(1,101),{...f.progress(1,0),receipt:'bad'}])
  assert.ok([400,409].includes((await f.call(f.path+'/progress',f.p.token,'POST',x)).status));
 assert.equal(f.db.prepare('SELECT count(*) n FROM transfer_control').get().n,0);
 const x=f.progress(1,12),first=await f.call(f.path+'/progress',f.p.token,'POST',x);assert.equal(first.status,200);
 assert.deepEqual((await f.call(f.path+'/progress',f.p.token,'POST',x)).body,first.body);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',f.progress(1,13))).status,409);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',f.progress(2,11))).status,409);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',{...f.progress(2,12),runId:crypto.randomUUID()})).status,409);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',{...f.progress(2,12),receipt:JSON.stringify({Id:f.runId,Items:[]})})).status,409);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',f.progress(2,15))).status,200);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',x)).status,409);
 const legacy=await controlledFixture();
 assert.equal((await legacy.call(legacy.path+'/progress',legacy.p.token,'POST',{bad:true})).status,400);
 assert.equal((await legacy.call(legacy.path+'/finish',legacy.p.token,'POST',{receipt:legacy.receipt(0)})).status,200);
});

test('active partial checkpoints appear in both order views but cannot be invoiced; history is bounded and status coalesced',async()=>{
 const f=await controlledFixture();
 const x={...f.progress(1,20,true),status:{kind:'attention',detail:'Waiting for inventory to finish loading.'}};
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',x)).status,200);
 const first=(await f.call(f.path+'/control',f.r.token)).body;
 assert.ok(first.lastUncertainProgress);assert.equal(first.progress.receipt,x.receipt);
 const second={...f.progress(2,20,true),status:x.status};await f.call(f.path+'/progress',f.p.token,'POST',second);
 const repeated=(await f.call(f.path+'/control',f.r.token)).body;assert.equal(repeated.events.length,first.events.length);
 const requester=(await f.call('/v1/transfers/orders',f.r.token)).body[0];
 const owner=(await f.call('/v1/billing/activity')).body.items[0];
 assert.deepEqual(requester.control,owner.control);assert.equal(requester.control.progress.sequence,2);
 assert.equal((await f.call('/v1/billing/invoices',f.owner,'POST',{id:crypto.randomUUID(),requestIds:[f.jobId],prices:[]})).status,403);
 for(let sequence=3;sequence<=50;sequence++)assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',{
  ...f.progress(sequence,20,false),status:{kind:sequence%2?'recovering':'working',detail:'Waiting for the next game update.'}})).status,200);
 const latest=(await f.call(f.path+'/control',f.r.token)).body;
 assert.equal(latest.events.length,40);assert.ok(latest.events[0].sequence>1);assert.ok(latest.lastUncertainProgress.hasUncertain);assert.equal(latest.progress.hasUncertain,false);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',{...f.progress(51,20),status:{kind:'attention',detail:'token=private'}})).status,400);
});

test('removed grants preserve participant cleanup, while revoked and unrelated credentials cannot inspect or mutate delivery control',async()=>{
 const f=await controlledFixture(),outsider=await f.key(),other=await f.key('publisher');
 for(const access of [outsider.token,other.token,f.owner])for(const action of ['control','progress','stop','stopped'])
  assert.equal((await f.call(f.path+'/'+action,access,action==='control'?'GET':'POST',action==='control'?undefined:{})).status,403);
 assert.equal((await f.call(f.path+'/progress',f.r.token,'POST',f.progress(1,0))).status,403);
 assert.equal((await f.call(f.path+'/stop',f.r.token,'POST',f.stop)).status,403);
 await f.call('/v1/transfers/grants',f.owner,'DELETE',f.grant);
 assert.equal((await f.call(f.path+'/stop',f.r.token,'POST',{})).status,200);
 assert.equal((await f.call(f.path+'/progress',f.p.token,'POST',f.progress(1,0))).status,200);
 assert.equal((await f.call(f.path+'/stop',f.p.token,'POST',f.stop)).status,200);
 assert.equal((await f.call(f.path+'/stopped',f.r.token,'POST',{runId:f.runId,jobId:f.jobId})).status,200);
 await f.call(`/v1/keys/${f.r.id}`,f.owner,'DELETE');
 assert.equal((await f.call(f.path+'/control',f.r.token)).status,401);
 assert.equal((await f.call(f.path+'/stop',f.r.token,'POST',{})).status,401);
});

test('queued stop racing a claim becomes durable active stop and cannot release its reservation',async()=>{
 const f=await transferFixture();await f.call('/v1/transfers/orders',f.r.token,'POST',f.request);
 const path=`/v1/transfers/orders/${f.request.id}`,original=f.env.DB.batch;
 let raced=false;f.env.DB.batch=async statements=>{if(!raced){raced=true;f.db.prepare("UPDATE transfer_orders SET state='active' WHERE id=?").run(f.request.id);}return original(statements);};
 const result=await f.call(path+'/stop',f.r.token,'POST',{});
 assert.equal(result.status,200);assert.equal(result.body.state,'active');assert.ok(result.body.stopRequestedAt);
 assert.equal(f.db.prepare('SELECT state FROM transfer_orders').get().state,'active');
 assert.equal((await f.call(path+'/claim',f.p.token,'POST',{})).status,409);
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,0);
});

test('first stop racing legacy finish wins atomically and no stock or receipt is consumed',async()=>{
 const f=await controlledFixture(),original=f.env.DB.batch;let raced=false;
 f.env.DB.batch=async statements=>{if(!raced){raced=true;assert.equal((await f.call(f.path+'/stop',f.r.token,'POST',{})).status,200);}return original(statements);};
 assert.equal((await f.call(f.path+'/finish',f.p.token,'POST',{receipt:f.receipt(10)})).status,409);
 const order=f.db.prepare('SELECT state,receipt FROM transfer_orders').get();assert.equal(order.state,'active');assert.equal(order.receipt,null);
 assert.equal(JSON.parse(f.db.prepare('SELECT items FROM transfer_offers').get().items)[0].quantity,100);
});

test('stop drops queued gameplay, blocks racing mailbox insert and keeps teardown messages available',async()=>{
 const f=await controlledFixture();await f.call(f.path+'/progress',f.p.token,'POST',f.progress(1,0));
 const send=(kind,id=crypto.randomUUID())=>f.call(f.path+'/exchange',f.p.token,'POST',{after:0,messages:[{id,kind,payload:'{}'}]});
 assert.equal((await send('command')).status,200);
 const original=f.env.DB.batch;let raced=false;
 f.env.DB.batch=async statements=>{if(!raced){raced=true;assert.equal((await f.call(f.path+'/stop',f.r.token,'POST',{})).status,200);}return original(statements);};
 assert.equal((await send('command')).status,409);
 assert.equal(f.db.prepare('SELECT count(*) n FROM transfer_messages').get().n,0);
 assert.equal((await send('end-job')).status,200);
 const received=await f.call(f.path+'/exchange',f.r.token,'POST',{after:0,messages:[]});
 assert.deepEqual(received.body.messages.map(m=>m.message.kind),['end-job']);
});

test('progress racing stop preserves its intent and acknowledgments instead of overwriting control',async()=>{
 const f=await controlledFixture();await f.call(f.path+'/progress',f.p.token,'POST',f.progress(1,0));
 const original=f.env.DB.batch;let raced=false;
 f.env.DB.batch=async statements=>{if(!raced){raced=true;assert.equal((await f.call(f.path+'/stop',f.p.token,'POST',f.stop)).status,200);
  assert.equal((await f.call(f.path+'/stopped',f.r.token,'POST',{runId:f.runId,jobId:f.jobId})).status,200);}return original(statements);};
 const result=await f.call(f.path+'/progress',f.p.token,'POST',f.progress(2,5));
 assert.equal(result.status,200);assert.ok(result.body.stopRequestedAt);assert.ok(result.body.guestStoppedAt);assert.equal(result.body.progress.sequence,2);
});

test('unstarted cancellation is idempotent and cannot discard a recorded run or partial deliveries',async()=>{
 const f=await controlledFixture();
 assert.equal((await f.call(f.path+'/stop',f.p.token,'POST',{notStarted:true})).body.state,'cancelled');
 assert.equal((await f.call(f.path+'/stop',f.p.token,'POST',{notStarted:true})).body.state,'cancelled');
 assert.equal((await f.call('/v1/transfers/offers',f.r.token)).body[0].items[0].quantity,100);
 const started=await controlledFixture();await started.call(started.path+'/progress',started.p.token,'POST',started.progress(1,0));
 assert.equal((await started.call(started.path+'/stop',started.p.token,'POST',{notStarted:true})).status,409);
 assert.equal((await started.call(started.path+'/stop',started.p.token,'POST',{...started.stop,peerId:crypto.randomUUID()})).status,400);
 assert.equal((await started.call(started.path+'/stop',started.p.token,'POST',{...started.stop,commands:Array.from({length:33},()=>crypto.randomUUID())})).status,400);
 assert.equal((await started.call(started.path+'/stop',started.p.token,'POST',started.stop)).status,200);
 assert.equal((await started.call(started.path+'/stop',started.p.token,'POST',{...started.stop,commands:[]})).status,409);
 assert.equal((await started.call(started.path+'/stopped',started.r.token,'POST',{runId:crypto.randomUUID(),jobId:started.jobId})).status,409);
});

test('hosted control upgrade is isolated and durable cleanup remains available at the daily quota',async()=>{
 const f=await fixture(),a=await hostedStore(f,{dailyRequests:1000}),b=await hostedStore(f);
 const r=(await a.call('/v1/keys',a.owner,'POST',{role:'reader',label:'Friend'})).body;
 const host=crypto.randomUUID(),guest=crypto.randomUUID(),id=crypto.randomUUID(),runId=crypto.randomUUID();
 const items=[{itemId:10155,highQuality:false,name:'Fuel',quantity:100}],path=`/v1/transfers/orders/${id}`;
 await a.call('/v1/transfers/offer',a.publisher,'PUT',{revision:0,enabled:true,peerId:host,label:'Stock',items});
 await a.call('/v1/transfers/grants',a.owner,'PUT',{readerId:r.id,sourceId:a.source});
 await a.call('/v1/transfers/orders',r.token,'POST',{id,sourceId:a.source,guestPeer:guest,recipient:{contentId:'123',name:'Friend',world:'Faerie'},items});
 await a.call(path+'/claim',a.publisher,'POST',{});
 const prefix=`s_${a.invite.id}_`;
 f.db.exec(`DROP TABLE ${prefix}transfer_control`);f.db.prepare('UPDATE hosted_stores SET schema_version=9 WHERE id=?').run(a.invite.id);
 assert.equal((await a.call(path+'/control',r.token)).body.state,'active');
 assert.equal(f.db.prepare('SELECT schema_version FROM hosted_stores WHERE id=?').get(a.invite.id).schema_version,10);
 assert.equal((await b.call(path+'/control',b.publisher)).status,404);
 assert.equal((await b.call(path+'/stop',a.publisher,'POST',{})).status,401);
 f.db.prepare('UPDATE hosting_usage SET requests=1000 WHERE store_id=?').run(a.invite.id);
 assert.equal((await a.call('/v1/catalogue')).status,429);
 const receipt=JSON.stringify({Id:runId,Items:[{ItemId:10155,HighQuality:false,Delivered:12}]});
 assert.equal((await a.call(path+'/progress',a.publisher,'POST',{runId,jobId:id,sequence:1,receipt,hasUncertain:false})).status,200);
 assert.equal((await a.call(path+'/stop',r.token,'POST',{})).status,200);
 assert.equal((await a.call(path+'/control',a.publisher)).body.stopRequestedBy,'guest');
 assert.equal((await a.call(path+'/stop',a.publisher,'POST',{runId,jobId:id,peerId:guest,commands:[]})).status,200);
 assert.equal((await a.call(path+'/stopped',a.publisher,'POST',{runId,jobId:id})).status,200);
 assert.equal((await a.call(path+'/stopped',r.token,'POST',{runId,jobId:id})).status,200);
 assert.equal((await a.call(path+'/finish',a.publisher,'POST',{receipt})).status,200);
 const terminal=await a.call(path,r.token);assert.equal(terminal.status,200);assert.equal(terminal.body.receipt,receipt);
 assert.equal(f.db.prepare(`SELECT state FROM ${prefix}transfer_orders WHERE id=?`).get(id).state,'completed');
 assert.equal(f.db.prepare('SELECT count(*) n FROM transfer_control').get().n,0);
});
