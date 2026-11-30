// Dependency-free regression checks for asynchronous catalogue/approval navigation.
const {test} = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
async function workbench() {
  const nodes = new Map();
  function node() {
    return {textContent:'', value:'all', children:[], style:{}, classList:{toggle(){},add(){}},
      append(...children){this.children.push(...children)},replaceChildren(...children){this.children = children},
      setAttribute(){},querySelectorAll(){return []}};
  }
  const get = id => { if(!nodes.has(id)) nodes.set(id,node()); return nodes.get(id) };
  get('bootstrap').textContent = JSON.stringify({token:'test',offline:false});
  const context = vm.createContext({document:{getElementById:get,createElement:node},
    fetch:async()=>({ok:true,text:async()=> '[]'}),URL,console,confirm:()=>true});
  vm.runInContext(fs.readFileSync(path.join(__dirname,'../src/Jc.Visual.Cli/Web/review.js'),'utf8'),context);
  await new Promise(resolve=>setImmediate(resolve));
  return {context,get,run:code=>vm.runInContext(code,context)};
}
test('project loading removes stale runs before its response arrives', async()=>{
  const app = await workbench();
  app.run(`runs = [{id:'old-run'}]; api = () => new Promise(resolve => globalThis.resolveRuns = resolve);`);
  const pending = app.run(`selectProject('new-project')`);
  assert.equal(app.run('runs.length'),0);
  assert.equal(app.get('runs').children[0].textContent,'Loading runs…');
  app.run('resolveRuns([])'); await pending;
});
test('completed approval does not navigate away from a newer project', async()=>{
  const app = await workbench();
  app.run(`
    projectId='old-project'; activeRun={id:'run',channel:'main',baselineRevision:null};
    selected=new Set(['snapshot']); loadVersion=4;
    canApprove=()=>true; approvalState=()=>{}; snapshotButtons=()=>{};
    projectButtons=()=>{}; runButtons=()=>{};
    globalThis.refreshed=0; selectRun=async()=>{refreshed++};
    api=(url)=>{globalThis.submittedUrl=url; return new Promise(resolve=>globalThis.resolveApproval=resolve)};
  `);
  const pending = app.get('approval').onsubmit({preventDefault(){}});
  app.run(`projectId='new-project'; activeRun={id:'another'}; loadVersion++; resolveApproval({id:'approved-revision'});`);
  await pending;
  assert.equal(app.run('refreshed'),0);
  assert.equal(app.run('submittedUrl'),'/api/projects/old-project/approvals');
  assert.match(app.get('notice').textContent,/Approved revision .* in old-project/);
});
test('a failed refresh reports that approval already succeeded', async()=>{
  const app = await workbench();
  app.run(`projectId='app'; activeRun={id:'run',channel:'main',baselineRevision:null};
    selected=new Set(['snapshot']); canApprove=()=>true; approvalState=()=>{}; snapshotButtons=()=>{};
    projectButtons=()=>{}; runButtons=()=>{}; api=async()=>({id:'revision'});
    selectRun=async()=>{throw Error('disconnected')};`);
  await app.get('approval').onsubmit({preventDefault(){}});
  assert.match(app.get('notice').textContent,/Approved revision .* Could not refresh the review: disconnected/);
  assert.equal(app.run('approving'),false);
});
