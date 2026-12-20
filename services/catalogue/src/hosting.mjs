import {scopedDatabase,scopedSql} from './store-scope.mjs';
import {storeSchema} from './store-schema.mjs';

const limits = input => ({maxPublishers:input.maxPublishers??2,maxReaders:input.maxReaders??10,
 maxQueued:input.maxQueued??5,dailyRequests:input.dailyRequests??100000});
function validateLimits(input,fail) {
 const x=limits(input);
 for(const [key,min,max] of [['maxPublishers',1,8],['maxReaders',1,100],['maxQueued',1,20],['dailyRequests',1000,1000000]])
  if(!Number.isInteger(x[key])||x[key]<min||x[key]>max)fail(400,'Invalid hosting limits.');
 return x;
}
const storeView=r=>({id:r.id,label:r.label,name:r.name,state:r.state,createdAt:r.created_at,
 expiresAt:r.expires_at,redeemedAt:r.redeemed_at,maxPublishers:r.max_publishers,
 maxReaders:r.max_readers,maxQueued:r.max_queued,dailyRequests:r.daily_requests,
 requests:r.requests||0,rowsRead:r.rows_read||0,rowsWritten:r.rows_written||0});

// Called only at the root service URL. An invited store's owner is never a host administrator.
export async function hosting(request,env,path,secret,h) {
 const {reply,fail,digest,token,body,label}=h,db=env.DB,now=new Date().toISOString(),hash=await digest(secret);
 if(path==='/v1/hosting/redeem'&&request.method==='POST') {
  const x=await body(request),name=label(x.name);
  if(!/^[a-f0-9]{64}$/.test(x.ownerHash)||!/^[a-f0-9]{64}$/.test(x.publisherHash)||x.ownerHash===x.publisherHash)fail(400,'Invalid setup identity.');
  const row=await db.prepare('SELECT * FROM hosted_stores WHERE invite_hash=?').bind(hash).first();
  if(!row||row.state==='revoked')fail(403,'This setup invitation is unavailable. Ask the host for a new invitation.');
  const url=`${new URL(request.url).origin}/stores/${row.id}/`;
  // Client saves generated secrets before sending their hashes. Lost responses can
  // be retried with the SAME identity, without reissuing or exposing any secret.
  if(row.redeemed_at) {
   if(row.owner_hash!==x.ownerHash||row.publisher_hash!==x.publisherHash)fail(409,'This setup invitation has already been used.');
   return reply({url,name:row.name});
  }
  if(row.expires_at<=now||row.state!=='invited')fail(403,'This setup invitation has expired or was revoked.');
  const firstPc=row.id.replace(/(.{8})(.{4})(.{4})(.{4})(.{12})/,'$1-$2-$3-$4-$5');
  const result=await db.batch([
   db.prepare("UPDATE hosted_stores SET name=?,state='active',redeemed_at=?,owner_hash=?,publisher_hash=? WHERE id=? AND state='invited' AND expires_at>? AND redeemed_at IS NULL")
    .bind(name,now,x.ownerHash,x.publisherHash,row.id,now),
   db.prepare(scopedSql("INSERT OR IGNORE INTO store SELECT 1,?,? WHERE EXISTS(SELECT 1 FROM hosted_stores WHERE id=? AND owner_hash=? AND publisher_hash=?)",row.id)).bind(name,token(),row.id,x.ownerHash,x.publisherHash),
   db.prepare(scopedSql("INSERT OR IGNORE INTO sources(id,label) SELECT ?,'This PC' WHERE EXISTS(SELECT 1 FROM hosted_stores WHERE id=? AND owner_hash=? AND publisher_hash=?)",row.id)).bind(firstPc,row.id,x.ownerHash,x.publisherHash),
   db.prepare(scopedSql("INSERT OR IGNORE INTO credentials SELECT 'owner',?,'owner','Store owner',NULL,? WHERE EXISTS(SELECT 1 FROM hosted_stores WHERE id=? AND owner_hash=? AND publisher_hash=?)",row.id)).bind(x.ownerHash,now,row.id,x.ownerHash,x.publisherHash),
   db.prepare(scopedSql("INSERT OR IGNORE INTO credentials SELECT ?,?,'publisher','This PC',?,? WHERE EXISTS(SELECT 1 FROM hosted_stores WHERE id=? AND owner_hash=? AND publisher_hash=?)",row.id)).bind(firstPc,x.publisherHash,firstPc,now,row.id,x.ownerHash,x.publisherHash)
  ]);
  if(!result[0].meta.changes) {
   const saved=await db.prepare('SELECT owner_hash,publisher_hash FROM hosted_stores WHERE id=?').bind(row.id).first();
   if(saved.owner_hash!==x.ownerHash||saved.publisher_hash!==x.publisherHash)fail(409,'This setup invitation has already been used.');
  }
  return reply({url,name});
 }
 const admin=await db.prepare("SELECT id FROM credentials WHERE hash=? AND role='owner'").bind(hash).first();
 if(!admin)fail(403,'Hosting administrator access required.');
 if(path==='/v1/hosting'&&request.method==='GET') {
  const rows=await db.prepare(`SELECT s.*,u.requests,u.rows_read,u.rows_written FROM hosted_stores s
   LEFT JOIN hosting_usage u ON u.store_id=s.id AND u.day=? ORDER BY s.created_at DESC LIMIT 200`).bind(now.slice(0,10)).all();
  return reply({storeLimit:20,stores:rows.results.map(storeView)});
 }
 if(path==='/v1/hosting/invitations'&&request.method==='POST') {
  const x=await body(request),name=label(x.label),l=validateLimits(x,fail);
  const days=x.expiresDays??7;if(!Number.isInteger(days)||days<1||days>30)fail(400,'Choose an expiry between 1 and 30 days.');
  const id=crypto.randomUUID().replaceAll('-',''),invitation=token(),expires=new Date(Date.now()+days*86400000).toISOString();
  // DDL and invitation insertion commit together. The DB trigger caps concurrent creation.
  const schema=storeSchema.replace(/--[^\r\n]*/g,'').split(';').map(s=>s.trim()).filter(Boolean);
  try {await db.batch([
   db.prepare(`INSERT INTO hosted_stores(id,label,state,invite_hash,expires_at,created_at,max_publishers,max_readers,max_queued,daily_requests)
    VALUES(?,?,'invited',?,?,?,?,?,?,?)`).bind(id,name,await digest(invitation),expires,now,l.maxPublishers,l.maxReaders,l.maxQueued,l.dailyRequests),
   ...schema.map(sql=>db.prepare(scopedSql(sql,id))),
   ...quotaTriggers(id).map(sql=>db.prepare(sql))
  ]);}catch {fail(409,'Could not create a store invitation. The hosting limit is 20 stores; revoke an unused invitation or retry later.');}
  return reply({id,token:invitation,expiresAt:expires},201);
 }
 const match=path.match(/^\/v1\/hosting\/stores\/([a-f0-9]{32})$/);
 if(match&&request.method==='PUT') {
  const x=await body(request),l=validateLimits(x,fail),row=await db.prepare('SELECT * FROM hosted_stores WHERE id=?').bind(match[1]).first();
  if(!row)fail(404,'Store not found.');
  const allowed=row.redeemed_at?['active','suspended']:['invited','revoked'];
  if(!allowed.includes(x.state)||row.state==='revoked')fail(400,'Invalid store state.');
  await db.prepare('UPDATE hosted_stores SET state=?,max_publishers=?,max_readers=?,max_queued=?,daily_requests=? WHERE id=?')
   .bind(x.state,l.maxPublishers,l.maxReaders,l.maxQueued,l.dailyRequests,row.id).run();
  return reply({ok:true});
 }
 fail(404,'Not found.');
}

function quotaTriggers(id) {
 const prefix=`s_${id}_`,limit=column=>`(SELECT ${column} FROM hosted_stores WHERE id='${id}')`;
 return [
  `CREATE TRIGGER ${prefix}publisher_limit BEFORE INSERT ON ${prefix}sources WHEN NOT EXISTS(SELECT 1 FROM ${prefix}sources WHERE id=NEW.id) AND (SELECT count(*) FROM ${prefix}sources)>=${limit('max_publishers')} BEGIN SELECT RAISE(ABORT,'Publisher limit reached'); END`,
  `CREATE TRIGGER ${prefix}reader_limit BEFORE INSERT ON ${prefix}credentials WHEN NEW.role='reader' AND (SELECT count(*) FROM ${prefix}credentials WHERE role='reader')>=${limit('max_readers')} BEGIN SELECT RAISE(ABORT,'Friend limit reached'); END`,
  `CREATE TRIGGER ${prefix}queue_limit BEFORE INSERT ON ${prefix}transfer_orders WHEN (SELECT count(*) FROM ${prefix}transfer_orders WHERE state IN ('queued','active'))>=${limit('max_queued')} BEGIN SELECT RAISE(ABORT,'Request queue limit reached'); END`,
  ...[['transfer_orders',5000],['invoices',5000],['invoice_listings',10000],['listing_profiles',200]].map(([table,max])=>
   `CREATE TRIGGER ${prefix}${table}_limit BEFORE INSERT ON ${prefix}${table} WHEN NOT EXISTS(SELECT 1 FROM ${prefix}${table} WHERE id=NEW.id) AND (SELECT count(*) FROM ${prefix}${table})>=${max} BEGIN SELECT RAISE(ABORT,'Store record limit reached'); END`)
 ];
}

export async function routeStore(request,env,h) {
 const {fail}=h,url=new URL(request.url),match=url.pathname.match(/^\/stores\/([a-f0-9]{32})(\/v1\/.*)$/);
 if(!match) {if(url.pathname.startsWith('/stores/'))fail(404,'Store not found.');return {env,path:url.pathname};}
 const row=await env.DB.prepare('SELECT * FROM hosted_stores WHERE id=?').bind(match[1]).first();
 if(!row||!row.redeemed_at||row.state==='revoked')fail(404,'Store not found.');
 if(row.schema_version===7) {
  // Additive, idempotent upgrade for existing invited stores; no inventory is rewritten.
  await env.DB.batch([
   env.DB.prepare(scopedSql("CREATE TABLE IF NOT EXISTS supplier_status (source_id TEXT PRIMARY KEY REFERENCES sources(id) ON DELETE CASCADE,state TEXT NOT NULL CHECK(state IN ('ready','busy','disabled')),seen_at TEXT NOT NULL)",row.id)),
   env.DB.prepare('UPDATE hosted_stores SET schema_version=8 WHERE id=? AND schema_version=7').bind(row.id)]);
  row.schema_version=8;
 }
 if(row.schema_version===8) {
  await env.DB.batch([
   env.DB.prepare(scopedSql('CREATE TABLE IF NOT EXISTS grant_modes (reader_id TEXT NOT NULL,source_id TEXT NOT NULL,can_request INTEGER NOT NULL CHECK(can_request IN (0,1)),PRIMARY KEY(reader_id,source_id),FOREIGN KEY(reader_id,source_id) REFERENCES transfer_grants(reader_id,source_id) ON DELETE CASCADE)',row.id)),
   env.DB.prepare('UPDATE hosted_stores SET schema_version=9 WHERE id=? AND schema_version=8').bind(row.id)]);
  row.schema_version=9;
 }
 if(row.schema_version===9) {
  await env.DB.batch([
   env.DB.prepare(scopedSql("CREATE TABLE IF NOT EXISTS transfer_control (order_id TEXT PRIMARY KEY REFERENCES transfer_orders(id) ON DELETE CASCADE,revision INTEGER NOT NULL DEFAULT 0,mutation_id TEXT,run_id TEXT,job_id TEXT,stop_requested_at TEXT,stop_requested_by TEXT,stop_payload TEXT,host_stopped_at TEXT,guest_stopped_at TEXT,progress_sequence INTEGER NOT NULL DEFAULT 0,progress_at TEXT,progress_receipt TEXT,progress_uncertain INTEGER NOT NULL DEFAULT 0,last_uncertain_progress TEXT,events TEXT NOT NULL DEFAULT '[]')",row.id)),
   env.DB.prepare('UPDATE hosted_stores SET schema_version=10 WHERE id=? AND schema_version=9').bind(row.id)]);
  row.schema_version=10;
 }
 if(row.schema_version!==10)fail(503,'This store needs a service update. Contact the host.');
 if(match[2].startsWith('/v1/hosting'))fail(403,'Hosting administrator access required.');
 const metrics={read:0,written:0};
 return {env:{...env,DB:scopedDatabase(env.DB,row.id,metrics),HOSTED_STORE:row},path:match[2],metrics};
}

export async function accountUsage(root,scoped,path,method,fail) {
 const row=scoped.HOSTED_STORE;if(!row)return;
 const newWork=method!=='GET'&&(path==='/v1/keys'||path==='/v1/source'&&method==='PUT'||path==='/v1/transfers/offer'&&method==='PUT'
  ||path==='/v1/transfers/orders'&&method==='POST'||path==='/v1/billing/listings'&&method==='POST'||path==='/v1/device-links'
  ||path==='/v1/billing/invoices'||path==='/v1/billing/profiles'||path==='/v1/transfers/grants'&&method==='PUT');
 if(row.state==='suspended'&&newWork)fail(403,'Hosting is suspended for this store. Existing deliveries can finish; contact the host.');
 const day=new Date().toISOString().slice(0,10);
 // A fixed-size row per UTC day measures accepted calls. Existing delivery
 // settlement remains available at the quota, rather than losing its journal.
 const recovery=/\/orders\/[^/]+\/(finish|cancel|control|progress|stop|stopped)$/.test(path)
  ||method==='GET'&&/\/orders\/[a-f0-9-]{36}$/.test(path)
  ||/\/billing\/listings\/[^/]+(?:\/cancel)?$/.test(path)&&method!=='GET';
 const result=await root.prepare(`INSERT INTO hosting_usage(store_id,day,requests) VALUES(?,?,1)
  ON CONFLICT(store_id,day) DO UPDATE SET requests=requests+1 WHERE requests<?`).bind(row.id,day,row.daily_requests).run();
 if(!result.meta.changes&&!recovery)fail(429,'This store reached its daily request allowance. Contact the host or wait until the next UTC day.');
}
