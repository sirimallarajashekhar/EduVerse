const {test}=require('node:test');
const assert=require('node:assert/strict');
const {JSDOM}=require('jsdom');
const fs=require('node:fs'),path=require('node:path');
const script=fs.readFileSync(path.resolve(__dirname,'../../src/EduVerse.DesignSystem/wwwroot/js/session-keepalive.js'),'utf8');
const MINUTE=60000;
function open({status=204,shell='ev-app-shell'}={}){
 const dom=new JSDOM('<body class="'+shell+'"><input></body>',{url:'http://localhost/',runScripts:'outside-only'}),w=dom.window;
 const page={calls:[],status,now:1800000000000,w};
 w.Date.now=()=>page.now;
 let tick=()=>{};
 w.setInterval=fn=>{tick=fn;return 1;};
 w.fetch=async(url,options)=>{page.calls.push([url,options]);return {status:page.status};};
 w.eval(script);
 page.wait=async minutes=>{for(let i=0;i<minutes*2;i++){page.now+=MINUTE/2;tick();await new Promise(r=>setImmediate(r));}};
 page.type=()=>w.document.querySelector('input').dispatchEvent(new w.Event('input',{bubbles:true}));
 return page;
}
test('opening a page renews once, and an idle page never renews again',async()=>{
 const page=open();await new Promise(r=>setImmediate(r));
 assert.equal(page.calls.length,1);
 assert.equal(page.calls[0][0],'/account/session/renew');
 assert.equal(page.calls[0][1].headers['X-EduVerse-Keepalive'],'1');
 await page.wait(60);assert.equal(page.calls.length,1);
});
test('typing in a long form keeps renewing',async()=>{
 const page=open();
 for(let i=0;i<30;i++){await page.wait(1);page.type();}
 assert.ok(page.calls.length>=12&&page.calls.length<=16,String(page.calls.length));
});
test('a signed-out page waits for the next activity',async()=>{
 const page=open({status:401});await page.wait(10);assert.equal(page.calls.length,1);
 page.type();await page.wait(10);assert.equal(page.calls.length,2);
});
test('a short server problem is tried again',async()=>{
 const page=open({status:503});await page.wait(1);assert.ok(page.calls.length>1);
 page.status=204;await page.wait(1);const done=page.calls.length;await page.wait(10);assert.equal(page.calls.length,done);
});
test('public pages do not renew',()=>assert.equal(open({shell:'ev-public-shell'}).calls.length,0));
