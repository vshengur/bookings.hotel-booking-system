// Local Compose or --k8s for the frontend port forward. Use two Google sessions.
const http = require('node:http');
const port = process.argv.includes('--k8s') ? 5174 : 8080;
const {randomUUID} = require('node:crypto');
const assert = require('node:assert/strict');
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));
function call(path, token, body) {
  return new Promise((resolve,reject) => {
    const req = http.request({hostname:'127.0.0.1',port,path,method:body?'POST':'GET',
      headers:{Authorization:'Bearer '+token,'Content-Type':'application/json'}},res=>{
      let data='';
      res.on('data',d=>data+=d);
      res.on('end',()=>{try {resolve({code:res.statusCode,data:data?JSON.parse(data):null})}
        catch {reject(Error(path+' HTTP '+res.statusCode))}});
    });
    req.setTimeout(15000,()=>req.destroy(Error('timeout '+path)));
    req.on('error',reject);
    req.end(body && JSON.stringify(body));
  });
}
async function check(path,t,body,code=200){
  let r;
  // Only retry safe reads during transient gateway restarts.
  for(let i=0;i<5;i++){
    try {
      r=await call(path,t,body);
      if(body || ![502,503,504].includes(r.code))break;
    } catch(error) {
      if(body || i===4 || !['ECONNRESET','ECONNREFUSED'].includes(error.code))throw error;
    }
    await sleep(1000);
  }
  assert.equal(r.code,code,path+' HTTP '+r.code+' '+(r.data?.detail||''));
  return r.data;
}
async function main(){
  const a=process.env.POC_ACCESS_TOKEN,b=process.env.POC_SECOND_TOKEN;
  assert.ok(a && b, 'Set POC_ACCESS_TOKEN and POC_SECOND_TOKEN');
  const subject=async t=>(await check('/api/auth/validate-token',t)).claims.sub;
  const guestId=await subject(a);
  assert.notEqual(guestId,await subject(b));
  const profile=await call('/api/guests/me',a);
  assert.ok([200,404].includes(profile.code),'Could not determine guest profile status');
  const expectedContact=profile.code===200?'found':'missing';
  const day=offset=>new Date(Date.now()+offset*86400000).toISOString().slice(0,10);
  const start=40+Math.floor(Math.random()*250);
  const checkIn=day(start),checkOut=day(start+2);
  const query='?checkIn='+checkIn+'T00:00:00Z&checkOut='+checkOut+'T00:00:00Z';
  const rooms=(await check('/api/rooms/search'+query+'&adults=2&children=0',a)).rooms;
  assert.ok(rooms.length>=4);
  const rates=await check("/api/pricing/active",a);
  const quotes=await Promise.all(rooms.slice(0,4).map(async room=>{
    if(rates.some(p=>p.roomId===room.id)){
      const quote=await check('/api/pricing/calculate',a,{roomId:room.id,checkIn,checkOut});
      assert.equal(quote.nightlyAmounts.length,2);
      return quote;
    }
    const amount={villa:350,entire_accommodation:200}[room.accommodation_type] ?? 100;
    return {nightlyAmounts:[amount,amount],currency:'EUR'};
  }));
  const make=i=>{
    const {nightlyAmounts,currency}=quotes[i];
    return {bookingId:randomUUID(),guestId,checkIn,checkOut,items:[{
      roomId:rooms[i].id,adults:2,children:0,nights:2,nightlyAmounts,
      pricePerNight:{amount:nightlyAmounts[0],currency}
    }]};
  };
  const path=x=>'/api/booking/'+x.bookingId;
  const available=async x=>(await check('/api/rooms/'+x.items[0].roomId+'/availability'+query,a)).is_available;
  const status=async x=>(await check(path(x),a)).status;
  async function checkNotice(x,expected) {
    const inbox='/api/booking/notifications';
    let own=[];
    for(let i=0;i<30;i++){
      own=(await check(inbox,a)).filter(n=>n.bookingId===x.bookingId && n.status===expected);
      if(own.length) break;
      await sleep(500);
    }
    assert.equal(own.length,1,'Expected a single '+expected+' notification');
    const foreign=await check(inbox+'?guestId='+guestId,b);
    assert.equal(foreign.some(n=>n.bookingId===x.bookingId),false,'Foreign notification leaked');
    const receipt=inbox+'/'+own[0].id+'/read';
    await check(receipt,b,{},404);
    await check(receipt,a,{},204);
    const seen=async ()=>(await check(inbox,a)).find(n=>n.id===own[0].id)?.readAt;
    const first=await seen();
    assert.ok(first,'Missing read receipt');
    await check(receipt,a,{},204);
    assert.equal(await seen(),first,'Repeated read changed the first read time');
    console.log('Private notification and receipt verified',expected);
  }
  async function wait(x,target){
    for(let i=0;i<60;i++){
      const s=await status(x);
      if(s===target)return;
      if(i===59)throw Error(x.bookingId+' expected '+target+' got '+s);
      await sleep(1000);
    }
  }
  async function create(x){
    await check('/api/booking',a,x,202);
    console.log(new Date(),x.bookingId,x.items[0].roomId,checkIn);
    await wait(x,'AwaitingPayment');
    assert.equal(await available(x),false);
    return check(path(x),a);
  }
  async function pay(x,scenario){
    for(let i=0;i<60;i++){
      const r=await call('/payment/intent',a,{bookingId:x.bookingId});
      if(r.code===200 && r.data.status==='created')break;
      if(r.code!==404)assert.equal(r.data?.status,'pending','intent HTTP '+r.code);
      if(i===59)throw Error('Intent never became ready');
      await sleep(1000);
    }
    await check('/payment/simulate/'+x.bookingId+'?scenario='+scenario,a,{});
  }
  const unpaid=make(0),paid=make(1),failed=make(2);
  const invalid=make(0);
  invalid.items[0].pricePerNight.amount=invalid.items[0].pricePerNight.amount===0.01 ? 0.02 : 0.01;
  await check('/api/booking',a,invalid,409);
  assert.equal(await available(invalid),true);
  const begin=Date.now();
  let deadline,end;
  if (!process.argv.includes("--quick")) {
    const hold=await create(unpaid);
    deadline=Date.parse(hold.paymentExpiresAt);
    assert.ok(Number.isFinite(deadline));
    await check('/api/bookings/history?guestId='+unpaid.guestId,b,null,403);
    await check(path(unpaid)+'?includeContact=true',b,null,404);
    await check(path(unpaid)+'/cancel',b,{},404);
    await check('/payment/intent?includeContact=true',b,{bookingId:unpaid.bookingId},403);
    const other=await create(paid);
    const duration=Date.parse(other.paymentExpiresAt)-Date.parse(other.createdAt);
    assert.ok(duration>=60000 && duration<=86400000 && duration%60000===0);
    await pay(paid,'success');
    await wait(paid,'Confirmed');
    await checkNotice(paid,'Confirmed');
    const history=await check('/api/bookings/history?guestId='+paid.guestId,a);
    assert.ok(history.bookings.some(r=>r.id===paid.bookingId && r.status==='Confirmed'));
    assert.ok(history.summary.confirmedBookings && history.summary.confirmedTotals.length && history.summary.totalSpent.length);
    end=Date.now()+duration+60000;
  }
  await create(failed);
  await pay(failed,'expired_card');
  await wait(failed,'Failed');
  await checkNotice(failed,'Failed');
  assert.equal(await available(failed),true);
  const details=await check(path(failed)+'?includeContact=true',a);
  const intent=await check('/payment/intent?includeContact=true',a,{bookingId:failed.bookingId});
  for(const result of [details,intent]){
    assert.ok(result.guestContact===expectedContact,'Unexpected contact status');
    assert.ok(!JSON.stringify(result).includes('@'),'Contact address in response');
  }
  await check(path(failed)+'?includeContact=true',b,null,404);
  await check('/payment/intent?includeContact=true',b,{bookingId:failed.bookingId},403);
  console.log('Guest contact status and access checks passed');
  const candidates=[make(3),make(3)];
  const results=await Promise.all(candidates.map(x=>call('/api/booking',a,x)));
  assert.deepEqual(results.map(r=>r.code).sort(),[202,409]);
  const winner=candidates[results.findIndex(r=>r.code===202)];
  await wait(winner,'AwaitingPayment');
  await check(path(winner)+'/cancel',a,{reason:'PoC'},204);
  await wait(winner,'Cancelled');
  await checkNotice(winner,'Cancelled');
  assert.equal(await available(winner),true);
  console.log('Failure, race and cancellation passed',winner.bookingId);
  if(process.argv.includes('--quick'))return;
  while(Date.now()<deadline+120000){
    const s=await status(unpaid);
    if(s==='Expired')break;
    assert.equal(s,'AwaitingPayment');
    if(Date.now()<deadline-5000)assert.equal(await available(unpaid),false);
    await sleep(5000);
  }
  assert.equal(await status(unpaid),'Expired');
  await checkNotice(unpaid,'Expired');
  assert.ok(Date.now()>=deadline);
  console.log('Expired after seconds',(Date.now()-begin)/1000);
  assert.equal(await available(unpaid),true);
  await sleep(Math.max(0,end-Date.now()));
  assert.equal(await status(paid),'Confirmed');
  assert.equal(await available(paid),false);
  console.log('Timeout and paid booking passed');
}
main().catch(e=>{console.error(e.message);process.exitCode=1});
