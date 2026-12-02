// Dependency-free UI wiring test. A browser is still required for visual/OS integration.
const assert=require('node:assert/strict'), fs=require('node:fs'), path=require('node:path'), vm=require('node:vm');
const html=fs.readFileSync(path.join(__dirname,'index.html'),'utf8');
class Element {
  constructor(id){this.id=id;this.value='';this.children=[];this.events={};this.classList={toggle(){}};this.style={};this.dataset={};this.width=0;this.height=0;this.checked=false;this.textContent='';this.disabled=false}
  replaceChildren(){this.children=[]} append(e){this.children.push(e)} addEventListener(name,fn){this.events[name]=fn} click(){if(!this.disabled)this.onclick?.()}
  getContext(){return new Proxy({}, {get:(o,k)=>o[k]??(()=>{}),set:(o,k,v)=>(o[k]=v,true)})}
  getBoundingClientRect(){return {left:0,top:0,width:this.width,height:this.height}}
}
const elements=new Map([...html.matchAll(/id="([^"]+)"/g)].map(m=>[m[1],new Element(m[1])]));
const tools=[...html.matchAll(/data-tool="([^"]+)"/g)].map(m=>{let e=new Element(m[1]);e.dataset.tool=m[1];return e});
for(const [k,v] of Object.entries({zoom:'36',category:'marker',rotation:'0',size:'2',height:'0',width:'16',heightMap:'16',name:'Untitled dungeon'}))elements.get(k).value=v;
const doc={getElementById:id=>elements.get(id),querySelectorAll:()=>tools,createElement:()=>new Element('new'),activeElement:{tagName:'BODY'}};
let blob;
const context=vm.createContext({document:doc,window:{addEventListener(){}},confirm:()=>true,Blob:class{constructor(parts){blob=parts.join('')}},URL:{createObjectURL:()=> 'blob:test',revokeObjectURL(){}},setTimeout:fn=>fn()});
for(const m of html.matchAll(/<script(?: id="core")?>([\s\S]*?)<\/script>/g))vm.runInContext(m[1],context);
const at=id=>elements.get(id), click=(x,y)=>at('canvas').events.click({clientX:x*36+18,clientY:(15-y)*36+18});
at('catalogue').children[0].click();click(2,3);at('rotate').click();assert.match(at('inspect').textContent,/90°/);
at('move').click();click(3,3);assert.match(at('inspect').textContent,/Tile 3, 3/);
tools.find(t=>t.dataset.tool==='wall').click();click(4,4);click(5,4);at('undo').click();at('redo').click();
at('save').click();let p=JSON.parse(blob);assert.equal(p.objects[0].x,3);assert.equal(p.objects[0].rotation,90);assert.equal(p.walls.length,1);
(async()=>{at('file').files=[{name:'test.json',size:blob.length,text:async()=>blob}];await at('file').onchange();assert.match(at('status').textContent,/Loaded test.json/);at('validate').click();assert.match(at('issues').textContent,/0 errors/);console.log('External editor UI wiring: place, rotate, move, wall, undo/redo, save, reopen, validate passed')})().catch(e=>{console.error(e);process.exitCode=1});
