// Run after installing the packed tool: node tests/mcp-package-smoke.cjs artifacts/tools/jcv
const assert = require('node:assert/strict');
const { spawn, execFileSync } = require('node:child_process');
const { mkdtempSync, writeFileSync, rmSync } = require('node:fs');
const { tmpdir } = require('node:os');
const { resolve, join } = require('node:path');
const { createInterface } = require('node:readline');

async function main() {
  const executable = resolve(process.argv[2] + (process.platform === 'win32' && !process.argv[2].endsWith('.exe') ? '.exe' : ''));
  const root = mkdtempSync(join(tmpdir(), 'jcv-package-'));
  const pending = new Map();
  let child;
  let stderr = '';
  try {
    const config = join(root, 'jcv.json');
    const targets = join(root, 'jcv.mcp.json');
    execFileSync(executable, ['init', '--config', config, '--project', 'smoke', '--store', join(root, 'store')]);
    writeFileSync(targets, JSON.stringify({ schemaVersion: 1, targets: [] }));
    child = spawn(executable, ['mcp', '--config', config, '--targets', targets], { cwd: tmpdir(), stdio: 'pipe' });
    const exited = new Promise((resolve, reject) => {
      child.once('error', reject);
      child.once('exit', code => resolve(code));
    });
    child.stderr.on('data', data => { stderr = (stderr + data).slice(-8192); });
    createInterface({ input: child.stdout }).on('line', line => {
      try {
        const message = JSON.parse(line); // Every stdout line must be an MCP message.
        if (pending.has(message.id)) pending.get(message.id)(message);
      } catch (error) {
        for (const receive of pending.values()) receive({ error: { message: `Invalid protocol stdout: ${error.message}` } });
      }
    });
    let sequence = 0;
    function request(method, params = {}) {
      const id = ++sequence;
      return new Promise((resolve, reject) => {
        const timeout = setTimeout(() => { pending.delete(id); reject(new Error(`${method} timed out: ${stderr}`)); }, 15000);
        pending.set(id, message => {
          clearTimeout(timeout); pending.delete(id);
          if (message.error) reject(new Error(JSON.stringify(message.error)));
          else resolve(message.result);
        });
        child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
      });
    }
    const initialized = await request('initialize', {
      protocolVersion: '2025-11-25', capabilities: {}, clientInfo: { name: 'jcv-package-smoke', version: '1' }
    });
    assert.ok(initialized.capabilities.tools);
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', method: 'notifications/initialized' }) + '\n');
    const listed = await request('tools/list');
    assert.equal(listed.tools.length, 11);
    const targetsResult = await request('tools/call', { name: 'list_targets', arguments: {} });
    assert.ok(!targetsResult.isError);
    assert.deepEqual(targetsResult.structuredContent.targets, []);
    const projects = await request('tools/call', { name: 'list_projects', arguments: {} });
    assert.equal(projects.structuredContent.projects[0].id, 'smoke');
    child.stdin.end();
    let shutdownTimer;
    try {
      assert.equal(await Promise.race([exited, new Promise((_, reject) => {
        shutdownTimer = setTimeout(() => reject(new Error(`Server did not shut down: ${stderr}`)), 15000);
      })]), 0, stderr);
    } finally { clearTimeout(shutdownTimer); }
    console.log('Packaged MCP smoke test passed.');
  } finally {
    if (child && child.exitCode === null) child.kill();
    rmSync(root, { recursive: true, force: true });
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
