const {test}=require('node:test');
const assert=require('node:assert/strict');
const {JSDOM}=require('jsdom');
const fs=require('node:fs'),path=require('node:path');
const design=path.resolve(__dirname,'../../src/EduVerse.DesignSystem');
const read=file=>fs.readFileSync(path.join(design,file),'utf8');
const sprite=new Set([...read('wwwroot/img/icons.svg').matchAll(/<symbol id="([^"]+)"/g)].map(m=>m[1]));
async function load(saved){
 const dom=new JSDOM('<span id="ev-theme-switch"></span>',{url:'http://localhost/',runScripts:'outside-only'});
 if(saved)dom.window.localStorage.setItem('ev-theme',saved);
 dom.window.eval(read('wwwroot/js/theme.js'));
 if(!dom.window.document.querySelector('select'))await new Promise(r=>dom.window.document.addEventListener('DOMContentLoaded',()=>setTimeout(r)));
 return dom;
}
for(const [saved,theme,value] of [[null,null,'forest'],['forest',null,'forest'],['blue','blue','blue'],['maroon','blue','blue'],['unknown',null,'forest']])
 test('saved theme '+saved+' opens as '+value,async()=>{
  const dom=await load(saved),doc=dom.window.document;
  assert.equal(doc.documentElement.getAttribute('data-theme'),theme);
  assert.equal(doc.querySelector('select').value,value);
  dom.window.close();
 });
test('switching theme applies and saves it',async()=>{
 const dom=await load(null),doc=dom.window.document,select=doc.querySelector('select');
 select.value='blue';select.dispatchEvent(new dom.window.Event('change'));
 assert.equal(doc.documentElement.getAttribute('data-theme'),'blue');
 assert.equal(dom.window.localStorage.getItem('ev-theme'),'blue');
 dom.window.close();
});
test('every icon that code asks for is in the icon file',()=>{
 const code=read('Activities/Icons.cs').split('class ActivityIcons')[1],nav=read('wwwroot/js/tenant-navigation.js');
 const list=nav.slice(nav.indexOf('const icons = {'),nav.indexOf('};',nav.indexOf('const icons = {')));
 const names=[...code.matchAll(/\["[^"]+"\]="([^"]+)"/g),...code.matchAll(/\("[^"]+","([^"]+)"\)/g),...list.matchAll(/:\s*'([^']+)'/g)].map(m=>m[1]);
 assert.ok(names.length>80);
 assert.deepEqual([...new Set(names)].filter(name=>!sprite.has(name)),[]);
});
test('every icon used in a page is in the icon file',()=>{
 const src=path.resolve(design,'..');
 const pages=dir=>fs.readdirSync(dir,{withFileTypes:true}).flatMap(f=>['bin','obj'].includes(f.name)?[]:f.isDirectory()?pages(path.join(dir,f.name)):f.name.endsWith('.cshtml')?[path.join(dir,f.name)]:[]);
 const names=pages(src).flatMap(f=>[...fs.readFileSync(f,'utf8').matchAll(/<ev-icon name="([a-z-]+)"/g)].map(m=>m[1]));
 assert.ok(names.length>20);
 assert.deepEqual([...new Set(names)].filter(name=>!sprite.has(name)),[]);
});
