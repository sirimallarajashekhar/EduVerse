const {test}=require('node:test');
const assert=require('node:assert/strict');
const {JSDOM,VirtualConsole}=require('jsdom');
const fs=require('node:fs'),path=require('node:path');
const repo=path.resolve(__dirname,'../..');
function files(dir){return fs.readdirSync(dir,{withFileTypes:true}).flatMap(item=>item.isDirectory()?files(path.join(dir,item.name)):[path.join(dir,item.name)]);}
const screens=files(path.join(repo,'src')).filter(file=>file.endsWith('.cshtml')&&fs.readFileSync(file,'utf8').includes('data-activity-page="true"'));
function project(source,key,routeKey=key,fixed=null){
 const dom=new JSDOM(source);
 for(const node of [...dom.window.document.querySelectorAll('[ev-activities]')]){
  if(!node.getAttribute('ev-activities').split(',').includes(key))node.remove();
  else node.removeAttribute('ev-activities');
 }
 for(const node of [...dom.window.document.querySelectorAll('[ev-requested-activities]')]) {
  if(!node.getAttribute('ev-requested-activities').split(',').includes(routeKey))node.remove();
  else node.removeAttribute('ev-requested-activities');
 }
 if(fixed){
  const select=dom.window.document.getElementById(fixed.field);
  const input=dom.window.document.createElement('input');input.type='hidden';input.id=fixed.field;input.value=fixed.value;
  select.replaceWith(input);
 }
 return dom;
}
for(const file of screens){
 test(path.relative(repo,file)+': server response contains only the requested activity',()=>{
  const source=fs.readFileSync(file,'utf8');const original=new JSDOM(source);
  const keys=[...new Set([...original.window.document.querySelectorAll('[data-ev-action-key]')].map(n=>n.dataset.evActionKey))];
  for(const key of keys){
   const dom=project(source,key),doc=dom.window.document;
   const remaining=[...doc.querySelectorAll('[data-ev-action-key]')];
   assert.ok(remaining.length,key+' has no content');
   for(const node of remaining)assert.equal(node.dataset.evActionKey,key);
   const forms=[...doc.querySelectorAll('form')].filter(form=>form.querySelector('button'));
   assert.ok(forms.length<=1,key+' contains more than one form');
   assert.equal(doc.querySelector('#ev-action-select'),null,'in-page switcher must not exist');
   dom.window.close();
  }
  original.window.close();
 });
 test(path.relative(repo,file)+': API adapters initialize with other forms absent',async()=>{
  const source=fs.readFileSync(file,'utf8');const initial=new JSDOM(source);
  const keys=[...new Set([...initial.window.document.querySelectorAll('[data-ev-action-key]')].map(n=>n.dataset.evActionKey))];initial.window.close();
  const scripts=[...source.matchAll(/<script[^>]*src="([^"]+)"/g)].map(match=>match[1]);
  for(const key of keys){
   const projected=project(source,key);const html=projected.serialize();projected.window.close();
   const base=new JSDOM(html).window.document.querySelector('[data-activity-base]').dataset.activityBase;
   const errors=[];const console=new VirtualConsole();console.on('jsdomError',e=>errors.push(e.message));
   const dom=new JSDOM(html,{url:'https://eduverse.test'+base+'/activities/'+key,runScripts:'outside-only',virtualConsole:console});const w=dom.window;
   w.document.body.insertAdjacentHTML('afterbegin','<input name="__RequestVerificationToken" value="test"/>');
   w.confirm=()=>false;w.alert=()=>{};w.prompt=()=>null;
   w.fetch=async url=>{const p=new URL(url,w.location.origin).pathname;let data=[];
    if(p.endsWith('/campuses'))data=[{id:'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',code:'MAIN',name:'Main'}];
    if(p.endsWith('/dashboard')||p.endsWith('/overview'))data={subscription:{status:'ACTIVE',features:[]},months:[],kpis:{},features:[],access:{}};
    return {ok:true,status:200,json:async()=>data};
   };
   for(const src of scripts){
    let relative=src.replace(/^~?\//,'');
    const projectName=file.includes('EduVerse.Ams.Web')?'EduVerse.Ams.Web':file.includes('EduVerse.Hrms.Web')?'EduVerse.Hrms.Web':'EduVerse.Web';
    relative=relative.replace(/^(ams|hrms)\//,'');
    const script=fs.readFileSync(path.join(repo,'src',projectName,'wwwroot',relative),'utf8');
    try{w.eval(script);}catch(e){errors.push(e.message);}
   }
   await new Promise(resolve=>setTimeout(resolve,0));
   for(const status of w.document.querySelectorAll('[role=status],[id$=message],[id$=status],#rbac-feedback'))
    if(/Cannot read|is not iterable|is not a function/.test(status.textContent))errors.push(status.textContent);
   assert.deepEqual(errors,[],key+' failed with unrelated controls absent');
   dom.window.close();
  }
 });
}
test('Refund and reconciliation have disjoint HTML even with JavaScript disabled',()=>{
 const source=fs.readFileSync(path.join(repo,'src/EduVerse.Web/Views/FinanceAdmin/Index.cshtml'),'utf8');
 const refund=project(source,'refund-form');
 assert.ok(refund.window.document.getElementById('refund-form'));
 assert.equal(refund.window.document.getElementById('reconcile-form'),null);
 assert.equal(refund.window.document.getElementById('payment-form'),null);
 refund.window.close();
});
test('A standalone refund page submits to the existing API with reconciliation absent',async()=>{
 const source=fs.readFileSync(path.join(repo,'src/EduVerse.Web/Views/FinanceAdmin/Index.cshtml'),'utf8');
 const projected=project(source,'refund-form');const html=projected.serialize();projected.window.close();
 const dom=new JSDOM(html,{url:'https://eduverse.test/admin/finance/activities/refund-form',runScripts:'outside-only'});
 const w=dom.window,doc=w.document,calls=[];
 doc.body.insertAdjacentHTML('afterbegin','<input name="__RequestVerificationToken" value="csrf"/>');
 w.confirm=()=>true;
 w.fetch=async(url,options={})=>{
  calls.push({url:String(url),options});
  const payload=String(url).includes('dashboard')?{}:[];
  return {ok:true,status:options.method==='POST'?204:200,json:async()=>payload};
 };
 w.eval(fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot/js/finance-admin.js'),'utf8'));
 await new Promise(resolve=>setTimeout(resolve,0));
 const add=(id,value)=>{const option=doc.createElement('option');option.value=value;option.textContent=value;doc.getElementById(id).append(option);doc.getElementById(id).value=value;};
 add('campus','aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');
 add('refund-payment','bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb');
 doc.getElementById('refund-amount').value='125';doc.getElementById('refund-reason').value='Duplicate payment';doc.getElementById('refund-ref').value='RF-001';
 doc.getElementById('refund-form').dispatchEvent(new w.Event('submit',{bubbles:true,cancelable:true}));
 await new Promise(resolve=>setTimeout(resolve,0));
 const posted=calls.find(call=>call.options.method==='POST');
 assert.ok(posted);assert.equal(posted.url,'/bff/finance/refunds');
 assert.equal(JSON.parse(posted.options.body).amount,125);
 assert.equal(doc.getElementById('reconcile-form'),null);
 assert.ok(!calls.some(call=>call.options.method==='POST'&&call.url.includes('reconciliation')));
 dom.window.close();
});

test('Promotion submits its own destination fields without an enrollment form',async()=>{
 const source=fs.readFileSync(path.join(repo,'src/EduVerse.Web/Views/StudentAdmin/Index.cshtml'),'utf8');
 const projected=project(source,'lifecycle-form','promote-student',{field:'lifecycle-action',value:'PROMOTE'});
 const html=projected.serialize();projected.window.close();
 const dom=new JSDOM(html,{url:'https://eduverse.test/admin/students/activities/promote-student',runScripts:'outside-only'});
 const w=dom.window,doc=w.document,calls=[];
 doc.body.insertAdjacentHTML('afterbegin','<input name="__RequestVerificationToken" value="csrf"/>');w.confirm=()=>true;
 w.fetch=async(url,options={})=>{calls.push({url:String(url),options});return {ok:true,status:options.method==='POST'?204:200,json:async()=>[]};};
 w.eval(fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot/js/student-admin.js'),'utf8'));
 await new Promise(resolve=>setTimeout(resolve,0));
 const add=(id,value)=>{const option=doc.createElement('option');option.value=value;option.textContent=value;doc.getElementById(id).append(option);doc.getElementById(id).value=value;};
 add('campus','aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa');add('student','bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb');
 add('promote-year','cccccccc-cccc-cccc-cccc-cccccccccccc');add('promote-item','dddddddd-dddd-dddd-dddd-dddddddddddd');
 doc.getElementById('lifecycle-form').dispatchEvent(new w.Event('submit',{bubbles:true,cancelable:true}));
 await new Promise(resolve=>setTimeout(resolve,0));
 const posted=calls.find(call=>call.options.method==='POST');assert.ok(posted);
 const body=JSON.parse(posted.options.body);
 assert.equal(body.action,'PROMOTE');assert.equal(body.academicYearId,'cccccccc-cccc-cccc-cccc-cccccccccccc');
 assert.equal(body.academicItemId,'dddddddd-dddd-dddd-dddd-dddddddddddd');assert.equal(body.targetCampusId,null);
 assert.equal(doc.getElementById('enroll-form'),null);assert.equal(doc.getElementById('target-campus'),null);
 dom.window.close();
});
async function openActivity(view,script,url,key,routeKey,fixed,responses){
 const projected=project(fs.readFileSync(path.join(repo,'src/EduVerse.Web/Views',view),'utf8'),key,routeKey,fixed);
 const html=projected.serialize();projected.window.close();
 const dom=new JSDOM(html,{url:'https://eduverse.test'+url,runScripts:'outside-only'}),w=dom.window,calls=[],confirms=[];
 w.confirm=text=>{confirms.push(text);return true;};
 w.fetch=async(target,options={})=>{
  calls.push({url:String(target),options});
  const match=responses.find(([part])=>String(target).includes(part));
  return {ok:true,status:options.method==='POST'?204:200,json:async()=>match?match[1]:[]};
 };
 w.eval(fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot/js',script),'utf8'));
 const settle=()=>new Promise(resolve=>setTimeout(resolve,20));await settle();
 return {dom,w,doc:w.document,calls,confirms,settle};
}
test('Withdrawing asks which course only when a student has several',async()=>{
 const enrollments=[{id:'e1',academicItemId:'i1',academicYearId:'y1',status:'ACTIVE'},{id:'e2',academicItemId:'i2',academicYearId:'y1',status:'ACTIVE'}];
 const responses=[['/enrollments',enrollments],['campuses',[{id:'c1',name:'Main',code:'MAIN'}]],['/guardians',[]],['/documents',[]],['/applications',[]],
  ['academic/years',[{id:'y1',name:'2026-27'}]],['academic/catalog',[{id:'i1',kind:'BATCH',name:'Abacus L1'},{id:'i2',kind:'BATCH',name:'Vedic L1'}]],
  ['/bff/students?',[{id:'s1',givenName:'Asha',familyName:'Rao',admissionNumber:'EV-1',status:'ACTIVE'}]]];
 const page=await openActivity('StudentAdmin/Index.cshtml','student-admin.js','/admin/students/activities/withdraw-student','lifecycle-form','withdraw-student',{field:'lifecycle-action',value:'WITHDRAW'},responses);
 const {doc,w}=page,student=doc.getElementById('student'),field=doc.getElementById('lifecycle-enrollment-field');
 assert.equal(field.hidden,true);
 student.value='s1';student.dispatchEvent(new w.Event('change'));await page.settle();
 assert.equal(field.hidden,false);
 doc.getElementById('lifecycle-enrollment').value='e2';
 doc.getElementById('lifecycle-form').dispatchEvent(new w.Event('submit',{bubbles:true,cancelable:true}));await page.settle();
 assert.match(page.confirms[0],/Vedic L1/);
 assert.equal(JSON.parse(page.calls.find(call=>call.options.method==='POST').options.body).enrollmentId,'e2');
 enrollments.pop();student.dispatchEvent(new w.Event('change'));await page.settle();
 assert.equal(field.hidden,true);
 page.dom.window.close();
});
test('Registering a student shows the new admission number',async()=>{
 const application={id:'a1',applicationNumber:7,givenName:'Divya',familyName:'Nair',dateOfBirth:'2014-06-15',status:'APPROVED'};
 const page=await openActivity('StudentAdmin/Index.cshtml','student-admin.js','/admin/students/activities/student-form','student-form','student-form',null,
  [['campuses',[{id:'c1',name:'Main',code:'MAIN'}]],['/applications',[application]]]);
 const {doc,w}=page,fetched=w.fetch;
 assert.equal(doc.getElementById('status').textContent,'Admissions dashboard ready.');
 w.fetch=async(target,options={})=>options.method==='POST'
  ?{ok:true,status:201,json:async()=>({...application,id:'s1',admissionNumber:'20260004'})}:fetched(target,options);
 doc.getElementById('approved').value='a1';
 doc.getElementById('student-form').dispatchEvent(new w.Event('submit',{bubbles:true,cancelable:true}));await page.settle();
 assert.equal(doc.getElementById('status').textContent,'Divya Nair registered. Admission number 20260004.');
 page.dom.window.close();
});
test('Rank list loads for a published examination',async()=>{
 const page=await openActivity('ExamAdmin/Index.cshtml','exam-admin.js','/admin/exams/activities/rank-list','rank-list','rank-list',null,
  [['/ranks',[{rank:1,groupRank:1,enrollmentId:'e1',student:'Asha Rao',admissionNumber:'EV-1',group:'JEE Morning',total:240,maximum:300,percentage:80}]],
   ['/analytics',{students:1}],['/assessments',[]],['campuses',[{id:'c1',name:'Main',code:'MAIN'}]],
   ['/bff/exams/?',[{id:'x1',code:'MOCK-1',title:'JEE Mock 1',status:'PUBLISHED'}]]]);
 const {doc,w}=page,exam=doc.getElementById('exam');
 assert.equal(doc.getElementById('rank-rows').children.length,0);
 exam.value='x1';exam.dispatchEvent(new w.Event('change'));await page.settle();
 assert.deepEqual([...doc.querySelectorAll('#rank-rows td')].map(cell=>cell.textContent),['1','1','Asha Rao (EV-1)','JEE Morning','240 / 300','80']);
 page.dom.window.close();
});
const financeData=[['academic/years',[]],['academic/catalog',[{id:'b1',kind:'BATCH',name:'JEE Morning'},{id:'p1',kind:'PROGRAM',name:'JEE'}]],
 ['/enrollments',[]],['/bff/students?',[{id:'s1',givenName:'Asha',familyName:'Rao',admissionNumber:'EV-1',status:'ACTIVE'},{id:'s2',givenName:'Bala',familyName:'Rao',admissionNumber:'EV-2',status:'ACTIVE'}]],
 ['campuses',[{id:'c1',name:'Main',code:'MAIN'}]],['finance/fees',[{id:'f1',title:'Monthly',amount:1000}]],
 ['finance/discounts',[{studentId:'s1',student:'Asha Rao',admissionNumber:'EV-1',percent:10,reason:'Sibling'}]],
 ['finance/dashboard',{}],['finance/payments',[]],
 ['finance/charges',[{id:'x1',student:'Asha Rao',fee:'Monthly',billingMonth:'2026-12',balance:900},{id:'x2',student:'Asha Rao',fee:'Monthly',billingMonth:'2026-11',balance:0}]],
 ['finance/monthly-plans',[{id:'m1',group:'JEE Morning',fee:'Monthly',amount:1000,firstMonth:'2026-06',lastMonth:'2027-05',dueDay:5,isActive:true}]]];
const financePage=key=>openActivity('FinanceAdmin/Index.cshtml','finance-admin.js','/admin/finance/activities/'+key,key,key,null,financeData);
test('Student discount shows the saved value and falls back to 0%',async()=>{
 const page=await financePage('discount-form'),{doc,w}=page;await page.settle();
 const student=doc.getElementById('discount-student'),percent=doc.getElementById('discount-percent');
 student.value='s1';student.dispatchEvent(new w.Event('change'));assert.equal(percent.value,'10');
 student.value='s2';student.dispatchEvent(new w.Event('change'));assert.equal(percent.value,'0');
 percent.value='';
 doc.getElementById('discount-form').dispatchEvent(new w.Event('submit',{bubbles:true,cancelable:true}));await page.settle();
 const body=JSON.parse(page.calls.find(call=>call.options.method==='POST').options.body);
 assert.equal(body.studentId,'s2');assert.equal(body.percent,0);
 page.dom.window.close();
});
test('Monthly billing offers batches and can be stopped',async()=>{
 const form=await financePage('monthly-form');await form.settle();
 assert.deepEqual([...form.doc.querySelectorAll('#plan-item option')].map(x=>x.value),['','b1']);
 form.dom.window.close();
 const page=await financePage('monthly-plans');await page.settle();
 page.doc.querySelector('#monthly-plans button').click();await page.settle();
 assert.equal(page.calls.find(call=>call.options.method==='POST').url,'/bff/finance/monthly-plans/m1/stop?campusId=c1');
 page.dom.window.close();
});
test('Payments list unpaid bills by student and month',async()=>{
 const page=await financePage('payment-form');await page.settle();
 assert.deepEqual([...page.doc.querySelectorAll('#payment-charge option')].slice(1).map(x=>x.textContent),['Asha Rao · Monthly · 2026-12 · ₹900.00']);
 page.dom.window.close();
});
const familyPage=(view,base,key,records)=>openActivity('RolePortal/'+view+'.cshtml','role-portals.js',base+'/activities/'+key,key,key,null,
 [['parent/children?',[]],['/'+key+'?',records],['parent/children',[{studentId:'s1',studentName:'Asha Rao',campusId:'c1',campusName:'Main'}]],['student/me',[{studentId:'s1',studentName:'Asha Rao',campusId:'c1',campusName:'Main'}]]]);
test('Parents and students see what is due and only load the open page',async()=>{
 const bills=[{fee:'Monthly',billingMonth:'2026-12',group:'JEE Morning',amount:1000,discount:100,paid:200,balance:700,nextDueOn:'2026-12-05',nextDueAmount:700,overdue:700},
  {fee:'Books',billingMonth:null,group:'JEE Morning',amount:500,discount:0,paid:500,balance:0,nextDueOn:null,nextDueAmount:0,overdue:0}];
 for(const [view,base,prefix] of [['Parent','/portal/parent','parent/children/s1'],['Student','/portal/student','student/s1']]){
  const page=await familyPage(view,base,'fees',bills);await page.settle();
  const text=page.doc.getElementById('fees').textContent;
  assert.match(text,/Total to pay: ₹700\.00 · Overdue: ₹700\.00/);assert.match(text,/₹700\.00 was due 05 Dec 2026/);
  assert.equal(page.doc.querySelectorAll('#fees tbody tr').length,2);
  assert.deepEqual(page.calls.slice(1).map(call=>call.url),['/bff/portals/'+prefix+'/fees?campusId=c1']);
  page.dom.window.close();
 }
});
test('Receipts can be downloaded as text',async()=>{
 const page=await familyPage('Parent','/portal/parent','receipts',[{receiptNumber:'EVR-1',institution:'Bright',student:'Asha Rao',admissionNumber:'EV-1',fee:'Monthly · 2026-12',amount:900,refunded:50,method:'UPI_MANUAL',collectedUtc:'2026-12-31T08:00:00Z'}]);
 await page.settle();
 const link=page.doc.querySelector('#receipts a');
 assert.equal(link.download,'eduverse-receipt-EVR-1.txt');
 assert.match(decodeURIComponent(link.href),/Receipt: EVR-1\n[\s\S]*Amount: INR 900\.00\nRefunded: INR 50\.00/);
 assert.match(page.doc.getElementById('receipts').textContent,/UPI MANUAL/);
 page.dom.window.close();
});
test('Lists with no records say so instead of staying blank',async()=>{
 const site=fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot/js/site.js'),'utf8');let checked=0;
 for(const file of screens.filter(f=>f.includes('EduVerse.Web'))){
  const source=fs.readFileSync(file,'utf8');const dom=new JSDOM(source);
  const lists=[...dom.window.document.querySelectorAll('[data-ev-empty]')].map(n=>n.id).filter(id=>id!=='rank-rows');dom.window.close();
  for(const id of lists){
   const projected=project(source,id);const html=projected.serialize();projected.window.close();
   const page=new JSDOM(html,{url:'https://eduverse.test/',runScripts:'outside-only'}),w=page.window;
   w.document.body.insertAdjacentHTML('afterbegin','<input name="__RequestVerificationToken" value="t"/>');
   w.fetch=async target=>{const p=new URL(target,w.location.origin).pathname;
    return {ok:true,status:200,json:async()=>p.endsWith('/campuses')?[{id:'c1',code:'MAIN',name:'Main'}]
     :/dashboard|summary|report$/.test(p)?{subscription:{status:'ACTIVE',features:[]}}:[]};};
   w.eval(site);
   for(const [,src] of source.matchAll(/<script[^>]*src="~([^"]+)"/g))w.eval(fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot',src),'utf8'));
   await new Promise(resolve=>setTimeout(resolve,20));
   const list=w.document.getElementById(id);
   if(id==='campuses-list')assert.match(list.textContent,/Main/);
   else assert.ok(list.children.length===1&&list.textContent.trim(),path.basename(path.dirname(file))+' '+id+' is blank');
   checked++;page.window.close();
  }
 }
 assert.ok(checked>35,'only '+checked+' lists checked');
});
test('An empty fee list is not reported when loading fails',async()=>{
 const source=fs.readFileSync(path.join(repo,'src/EduVerse.Web/Views/FinanceAdmin/Index.cshtml'),'utf8');
 const projected=project(source,'fee-list');const html=projected.serialize();projected.window.close();
 const page=new JSDOM(html,{url:'https://eduverse.test/',runScripts:'outside-only'}),w=page.window;
 w.fetch=async target=>String(target).includes('/bff/finance/')?{ok:false,status:500,json:async()=>({})}
  :{ok:true,status:200,json:async()=>String(target).includes('campuses')?[{id:'c1',code:'MAIN',name:'Main'}]:[]};
 for(const name of ['site.js','finance-admin.js'])w.eval(fs.readFileSync(path.join(repo,'src/EduVerse.Web/wwwroot/js',name),'utf8'));
 await new Promise(resolve=>setTimeout(resolve,20));
 assert.equal(w.document.getElementById('fee-list').textContent,'');
 assert.match(w.document.getElementById('status').textContent,/500/);
 page.window.close();
});
