// Dependency-free, isolated interactive demo. See docs/demo.md.
import { spawnSync } from 'node:child_process';
import { mkdirSync, readFileSync, writeFileSync, existsSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const repository = fileURLToPath(new URL('../../', import.meta.url));
const demoRoot = join(repository, '.visual', 'demo');
const latest = join(demoRoot, 'latest.json');
const cli = join(repository, 'src/Jc.Visual.Cli/bin/Debug/net10.0/Jc.Visual.Cli.dll');
const command = process.argv[2] ?? 'help';

function run(args, { expected = [0], env = process.env, capture = false } = {}) {
  const result = spawnSync('dotnet', args, { cwd: repository, env, stdio: capture ? 'pipe' : 'inherit', encoding: 'utf8' });
  if (result.error) throw result.error;
  if (!expected.includes(result.status)) throw new Error(`dotnet exited ${result.status}${capture ? ': ' + result.stderr : ''}`);
  return capture ? result.stdout : result.status;
}
function session() {
  if (!existsSync(latest)) throw new Error('Start a session first: node samples/Review.Demo/demo.mjs start');
  return JSON.parse(readFileSync(latest, 'utf8'));
}
function jcv(state, args, options) { return run([cli, ...args, '--config', state.config], options); }
function capture(state, scenario, expected, branch) {
  const code = run([cli, 'run', '--config', state.config, '--source-branch', branch, '--', 'dotnet', 'test',
    'samples/Avalonia.Sample', '--no-build', '--no-restore', '--nologo', '--filter', 'FullyQualifiedName~ReviewDemoTests'],
    { expected, env: { ...process.env, JCV_DEMO_SCENARIO: scenario } });
  const runs = JSON.parse(jcv(state, ['runs'], { capture: true }));
  const current = runs[0];
  if (current.results.length !== 2 || current.testExitCode !== (scenario === 'error' ? 1 : 0) || current.state !== (scenario === 'error' ? 'error' : 'complete'))
    throw new Error('Unexpected demo result. Inspect the capture/test errors before continuing.');
  state.run = current.id;
  state.scenario = scenario;
  writeFileSync(latest, JSON.stringify(state, null, 2));
  console.log(`\nVisual gate: ${code}. Session: ${state.directory}\nRun: ${current.id}`);
  console.log('In the review browser, reload the page and select the newest run.');
  return current;
}

try {
  if (command === 'start') {
    run(['build', 'src/Jc.Visual.Cli', '--nologo']);
    run(['build', 'samples/Avalonia.Sample', '--nologo']);
    const directory = join(demoRoot, new Date().toISOString().replaceAll(/[:.]/g, '-') + '-' + process.pid);
    mkdirSync(directory, { recursive: true });
    const state = { directory, config: join(directory, 'jcv.json') };
    jcv(state, ['init', '--project', 'checkout-demo', '--name', 'Checkout demo', '--store', join(directory, 'store')]);
    capture(state, 'initial', [1], 'demo/01-set-baseline');
    console.log('\nNext: node samples/Review.Demo/demo.mjs review\nSelect both snapshots, enter a reason, and approve in the browser.');
  } else if (command === 'review') {
    const state = session();
    // Foreground server: Ctrl+C stops review without deleting the demo session.
    const args = [cli, 'review', '--config', state.config];
    if (process.argv.includes('--no-open')) args.push('--no-open');
    run(args);
  } else if (command === 'update') {
    const state = session();
    capture(state, 'initial', [0], 'demo/01-baseline-verified');
    const updated = capture(state, 'updated', [1], 'demo/02-intended-refresh');
    if (updated.results.filter(r => r.status === 'changed').length !== 1) throw new Error('Expected only the payment snapshot to change.');
    console.log('\nInspect side by side / overlay / difference. Approve only checkout/payment with a reason.');
  } else if (command === 'regression') {
    const state = session();
    capture(state, 'updated', [0], 'demo/02-update-verified');
    const broken = capture(state, 'regression', [1], 'demo/03-do-not-approve');
    if (broken.results.filter(r => r.status === 'changed').length !== 1) throw new Error('Expected one payment regression.');
    console.log('\nThe candidate incorrectly charges £240.00. Leave it UNSELECTED and UNAPPROVED.\nRejecting means keeping the approved £24.00 baseline. There is no saved rejection status.');
  } else if (command === 'fix') {
    const state = session();
    const fixed = capture(state, 'updated', [0], 'demo/04-fixed-without-approval');
    if (!fixed.results.every(r => r.status === 'matched')) throw new Error('The fix must match the existing baseline without approval.');
    console.log('\nBoth snapshots match. The rejected regression remains in history; no new baseline was needed.');
  } else if (command === 'status') {
    const state = session();
    const runs = JSON.parse(jcv(state, ['runs'], { capture: true }));
    console.log(`Session: ${state.directory}`);
    for (const run of runs) console.log(`${run.id}  ${run.sourceBranch}  ${run.results.map(r => r.status).join(', ')}  baseline=${run.baselineRevision ?? '(empty)'}`);
  } else if (command === 'error') {
    const state = session();
    run(['build', 'samples/Avalonia.Sample', '--nologo']);
    capture(state, 'error', [2], 'demo/05-intentional-test-failure');
    console.log('\nThe screenshots are retained, but the test deliberately failed. Browser approval must remain disabled.');
  } else if (command === 'report') {
    const state = session();
    const output = join(state.directory, 'report');
    jcv(state, ['report', state.run, '--output', output]);
    console.log(`\nPortable report: ${join(output, 'index.html')}\nRead only: no approval can change the demo baseline from this report.`);
  } else {
    console.log(`Interactive visual baseline demo (Node 22 and .NET 10)\n\nRun from the repository root:\n  node samples/Review.Demo/demo.mjs start       Build and capture 2 new snapshots in a fresh store\n  node samples/Review.Demo/demo.mjs review      Open review; keep this terminal running\n\nIn a second terminal, after each browser approval:\n  node samples/Review.Demo/demo.mjs update      Verify initial baseline, capture intended changes\n  node samples/Review.Demo/demo.mjs regression  Verify updated baseline, capture a bad price\n  node samples/Review.Demo/demo.mjs fix         Restore the approved design; expect matches\n  node samples/Review.Demo/demo.mjs error       Capture an intentional test failure (gate 2)\n  node samples/Review.Demo/demo.mjs report      Export the last run as a portable HTML report\n  node samples/Review.Demo/demo.mjs status      Print run history\n\nFollow docs/demo.md for browser steps and screenshots. Start always creates a new isolated session.`);
  }
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
