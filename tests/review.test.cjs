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
test('select-reviewable picks only changed and new snapshots and clear-selection resets them', async()=>{
  const app = await workbench();
  app.run(`
    activeRun = {
      id: 'run', channel: 'main', state: 'complete', testExitCode: 0, baselineRevision: null,
      results: [
        { status: 'changed', snapshot: { key: 'k-changed', id: 's1', width: 2, height: 2, variant: { theme: 'light', width: 2, height: 2 } } },
        { status: 'new', snapshot: { key: 'k-new', id: 's2', width: 2, height: 2, variant: { theme: 'dark', width: 2, height: 2 } } },
        { status: 'matched', snapshot: { key: 'k-matched', id: 's3', width: 2, height: 2, variant: { theme: 'light', width: 2, height: 2 } } }
      ]
    };
    baseline = null; selected = new Set(); showSnapshot = async () => {};
    approvalState();
  `);
  assert.equal(app.get('select-reviewable').disabled, false);
  assert.equal(app.get('clear-selection').disabled, true);
  app.get('select-reviewable').onclick();
  assert.deepEqual([...app.run('selected')], ['k-changed', 'k-new']);
  assert.equal(app.get('select-reviewable').disabled, true);
  assert.equal(app.get('clear-selection').disabled, false);
  app.get('clear-selection').onclick();
  assert.equal(app.run('selected.size'), 0);
  assert.equal(app.get('select-reviewable').disabled, false);
  assert.equal(app.get('clear-selection').disabled, true);
});
test('bulk selection buttons stay disabled when approval is disallowed', async()=>{
  const app = await workbench();
  app.run(`
    activeRun = {
      id: 'run', channel: 'main', state: 'error', testExitCode: 1, baselineRevision: null,
      results: [
        { status: 'new', snapshot: { key: 'k-new', id: 's1', width: 2, height: 2, variant: { theme: 'light', width: 2, height: 2 } } }
      ]
    };
    baseline = null; selected = new Set();
    approvalState();
  `);
  assert.equal(app.get('select-reviewable').disabled, true);
  assert.equal(app.get('clear-selection').disabled, true);
  app.get('select-reviewable').onclick();
  assert.equal(app.run('selected.size'), 0);
  app.run(`activeRun.state = 'complete'; activeRun.testExitCode = 0; boot.offline = true; approvalState();`);
  assert.equal(app.get('select-reviewable').disabled, true);
  assert.equal(app.get('clear-selection').disabled, true);
});
