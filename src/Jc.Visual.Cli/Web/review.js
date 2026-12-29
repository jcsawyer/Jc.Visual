'use strict';
const boot = JSON.parse(document.getElementById('bootstrap').textContent);
const $ = id => document.getElementById(id);
const element = (tag, text, className) => {
  const node = document.createElement(tag);
  if (text !== undefined) node.textContent = text;
  if (className) node.className = className;
  return node;
};
let projects = [], runs = [], projectId = boot.project, activeRun, currentSnapshot, baseline;
let selected = new Set(), loadVersion = 0, detailVersion = 0, approving = false;
const imageCache = new Map();
const path = value => encodeURIComponent(value);
const apiRoot = () => `/api/projects/${path(projectId)}`;
const short = id => id ? id.slice(0, 10) : '(empty)';
function notice(text, error = false) {
  $('notice').textContent = text;
  $('notice').classList.toggle('error', error);
}
async function api(url, body) {
  const response = await fetch(url, {
    method: body === undefined ? 'GET' : 'POST',
    headers: {'X-Jcv-Token': boot.token, ...(body === undefined ? {} : {'Content-Type': 'application/json'})},
    ...(body === undefined ? {} : {body: JSON.stringify(body)})
  });
  if (!response.ok) {
    let text = `Request failed (${response.status}).`;
    try { text = (await response.json()).error || text; } catch { /* Keep the HTTP status. */ }
    throw new Error(text);
  }
  const text = await response.text();
  return text ? JSON.parse(text) : null;
}
async function imageUrl(hash) {
  if (!hash) return null;
  if (boot.offline) return boot.images[hash] || null;
  const key = `${projectId}/${hash}`;
  if (!imageCache.has(key)) {
    const response = await fetch(`${apiRoot()}/artifacts/${path(hash)}`, {headers: {'X-Jcv-Token': boot.token}});
    if (!response.ok) throw new Error(`Cannot load image ${short(hash)} (${response.status}).`);
    imageCache.set(key, URL.createObjectURL(await response.blob()));
  }
  return imageCache.get(key);
}
function runStatus(run) {
  return run.state === 'error' ? 'error' : run.results.every(r => r.status === 'matched') && run.results.length ? 'matched' : 'changed';
}
function projectButtons() {
  $('projects').replaceChildren();
  for (const project of projects) {
    const button = element('button', project.name);
    button.type = 'button'; button.disabled = approving; button.setAttribute('aria-current', String(project.id === projectId));
    button.onclick = () => selectProject(project.id).catch(ex => notice(ex.message, true));
    $('projects').append(button);
  }
  if (!projects.length) $('projects').append(element('p', 'No projects registered. Run jcv init to create one.'));
}
function runButtons() {
  $('runs').replaceChildren();
  const query = $('run-filter').value.toLowerCase();
  const filtered = runs.filter(r => `${r.id} ${r.channel} ${r.sourceBranch || ''}`.toLowerCase().includes(query));
  for (const run of filtered) {
    const button = element('button'); button.type = 'button'; button.disabled = approving;
    button.setAttribute('aria-current', String(run.id === activeRun?.id));
    button.append(element('span', `${short(run.id)} · ${runStatus(run)}`, runStatus(run)),
      element('small', `${run.channel} · ${new Date(run.startedAt).toLocaleString()}`),
      element('small', `${run.results.length} snapshots${run.sourceBranch ? ' · ' + run.sourceBranch : ''}`));
    button.onclick = () => selectRun(run.id).catch(ex => notice(ex.message, true));
    $('runs').append(button);
  }
  if (!filtered.length) $('runs').append(element('p', runs.length ? 'No runs match this search.' : 'No runs yet. Capture or ingest screenshots to start.'));
}
async function selectProject(id, initialRun) {
  const version = ++loadVersion;
  projectId = id; activeRun = null; selected.clear(); runs = [];
  $('runs').replaceChildren(element('p', 'Loading runs…'));
  for (const url of imageCache.values()) URL.revokeObjectURL(url);
  imageCache.clear(); detailVersion++;
  $('review').hidden = true; $('empty').hidden = false;
  projectButtons(); notice('Loading runs…');
  const loaded = boot.offline ? boot.runs : await api(`${apiRoot()}/runs`);
  if (version !== loadVersion) return;
  runs = loaded; runButtons(); notice('');
  if (initialRun || runs.length) await selectRun(initialRun || runs[0].id);
}
async function selectRun(id) {
  const version = ++loadVersion;
  const root = apiRoot(); notice('Loading comparison…');
  const loaded = boot.offline ? boot.runs.find(r => r.id === id) : await api(`${root}/runs/${path(id)}`);
  if (!loaded) throw new Error('Run not found. Select a run from the catalogue.');
  const approved = boot.offline ? boot.baseline : await api(`${root}/baseline?channel=${path(loaded.channel)}`);
  if (version !== loadVersion) return;
  activeRun = loaded; baseline = approved; selected.clear(); currentSnapshot = null;
  $('review').hidden = false; $('empty').hidden = true;
  $('run-title').textContent = `${loaded.channel} / ${short(loaded.id)}`;
  $('run-meta').textContent = `${new Date(loaded.startedAt).toLocaleString()} · source ${loaded.sourceRevision || '(unspecified)'} · baseline ${short(loaded.baselineRevision)}`;
  const status = runStatus(loaded);
  $('run-status').textContent = status; $('run-status').className = `status ${status}`;
  $('run-error').textContent = loaded.error || (loaded.state === 'error' ? 'This run contains capture or execution errors.' : '');
  $('run-error').hidden = !$('run-error').textContent;
  $('summary').textContent = ['changed', 'new', 'matched', 'error'].map(s => `${loaded.results.filter(r => r.status === s).length} ${s}`).join(' · ');
  $('actor').value = boot.actor || ''; $('reason').value = '';
  runButtons(); snapshotButtons(); approvalState(); notice('');
  $('history').replaceChildren();
  let revision = approved;
  const history = boot.offline ? boot.history : [];
  if (!boot.offline) {
    const seen = new Set();
    while (revision && !seen.has(revision.id)) {
      seen.add(revision.id); history.push(revision);
      revision = revision.parent ? await api(`${root}/revisions/${path(revision.parent)}`) : null;
      if (version !== loadVersion) return;
    }
  }
  for (const item of history) {
    const li = element('li', `${item.actor}: ${item.reason}`);
    li.append(element('small', `${new Date(item.approvedAt).toLocaleString()} · revision ${short(item.id)}${item.sourceRun ? ' · run ' + short(item.sourceRun) : ''}`));
    $('history').append(li);
  }
  if (!history.length) $('history').append(element('li', 'No approved baseline yet.'));
}
function canApprove() {
  return activeRun && !boot.offline && activeRun.state === 'complete' && activeRun.testExitCode === 0 &&
    !activeRun.results.some(r => r.status === 'error') && (baseline?.id || null) === activeRun.baselineRevision;
}
function reviewableKeys() {
  return activeRun ? activeRun.results.filter(r => r.status === 'changed' || r.status === 'new').map(r => r.snapshot.key) : [];
}
function approvalState() {
  const reviewable = reviewableKeys();
  $('select-reviewable').disabled = !canApprove() || approving || !reviewable.length || reviewable.every(k => selected.has(k));
  $('clear-selection').disabled = !canApprove() || approving || !selected.size;
  $('approval-summary').textContent = `${selected.size} selected · destination ${activeRun?.channel || ''} · expected revision ${short(activeRun?.baselineRevision)}`;
  $('approve').disabled = !canApprove() || !selected.size || approving;
  $('approve').textContent = approving ? 'Approving…' : `Approve selected${selected.size ? ' (' + selected.size + ')' : ''}`;
  $('actor').disabled = $('reason').disabled = !canApprove() || approving;
  $('approval-hint').textContent = boot.offline ? 'Portable report — read only. Use jcv review to approve.' :
    activeRun?.state === 'error' ? 'Fix capture or test errors and capture a new run before approving.' :
    !canApprove() ? `The channel has advanced to ${short(baseline?.id)}. Run jcv recompare ${activeRun?.id} before approving again.` :
    'Approvals update only selected snapshots. Actor names are informational in the file store.';
}
function snapshotButtons() {
  if (!activeRun) return;
  $('snapshots').replaceChildren();
  const filtered = activeRun.results.filter(r => $('status-filter').value === 'all' || r.status === $('status-filter').value);
  for (const result of filtered) {
    const row = element('div', undefined, 'snapshot-row');
    const checkbox = element('input'); checkbox.type = 'checkbox'; checkbox.checked = selected.has(result.snapshot.key);
    checkbox.disabled = !canApprove() || approving;
    checkbox.setAttribute('aria-label', `Select ${result.snapshot.id}, ${result.snapshot.variant.theme}, ${result.snapshot.variant.width} by ${result.snapshot.variant.height}`);
    checkbox.onchange = () => { checkbox.checked ? selected.add(result.snapshot.key) : selected.delete(result.snapshot.key); approvalState(); };
    const button = element('button'); button.type = 'button';
    button.setAttribute('aria-current', String(result.snapshot.key === currentSnapshot?.snapshot.key));
    button.append(element('span', result.snapshot.id), element('small', `${result.status} · ${result.snapshot.variant.theme} · ${result.snapshot.width}×${result.snapshot.height}`, result.status));
    button.onclick = () => showSnapshot(result).catch(ex => notice(ex.message, true));
    row.append(checkbox, button); $('snapshots').append(row);
  }
  if (!filtered.length) $('snapshots').append(element('p', 'No snapshots match this filter.'));
  const next = filtered.find(r => r.snapshot.key === currentSnapshot?.snapshot.key) || filtered[0];
  $('inspector').hidden = !next;
  if (next && next !== currentSnapshot) showSnapshot(next).catch(ex => notice(ex.message, true));
  else if (!next) { currentSnapshot = null; detailVersion++; }
}
async function showSnapshot(result) {
  currentSnapshot = result;
  $('inspector').hidden = false;
  for (const button of $('snapshots').querySelectorAll('button')) button.setAttribute('aria-current', 'false');
  const index = activeRun.results.filter(r => $('status-filter').value === 'all' || r.status === $('status-filter').value).indexOf(result);
  $('snapshots').querySelectorAll('button')[index]?.setAttribute('aria-current', 'true');
  $('snapshot-title').textContent = result.snapshot.id;
  const v = result.snapshot.variant, env = result.snapshot.environment;
  $('snapshot-meta').textContent = `${v.theme} · ${v.width}×${v.height} @ ${v.scale}x · ${v.culture} · ${env.os}/${env.architecture} · ${env.profile}`;
  $('metrics').textContent = `${result.changedPixels} changed pixels · ${(result.changedPixelRatio * 100).toFixed(4)}%${result.bounds ? ' · bounds ' + JSON.stringify(result.bounds) : ''}`;
  $('snapshot-error').textContent = result.error || '';
  $('identity').textContent = JSON.stringify(result.snapshot, null, 2);
  await renderImages();
}
async function renderImages() {
  if (!currentSnapshot) return;
  const version = ++detailVersion, result = currentSnapshot, mode = $('view-mode').value;
  $('stage').replaceChildren(element('p', 'Loading images…'));
  try {
    const hashes = mode === 'diff' ? [result.diffArtifact] : [result.baselineArtifact, result.snapshot.artifact];
    const urls = await Promise.all(hashes.map(imageUrl));
    if (version !== detailVersion) return;
    const stage = $('stage'); stage.replaceChildren();
    stage.className = `stage${mode === 'overlay' ? ' overlay' : ''}${$('zoom').value !== 'fit' ? ' actual' : ''}`;
    $('overlay-control').hidden = mode !== 'overlay';
    const makeImage = (url, label) => {
      if (!url) return element('p', label === 'Baseline' ? 'No baseline — this is a new snapshot.' :
        label === 'Difference' ? (result.status === 'new' ? 'No difference image — this is a new snapshot.' :
          result.changedPixels === 0 && result.status === 'matched' ? 'No differences — candidate matches baseline.' : 'No difference image available.') :
        'No image available.');
      const img = element('img'); img.alt = `${label}: ${result.snapshot.id}`;
      const zoom = $('zoom').value;
      if (zoom !== 'fit') img.onload = () => { img.style.width = img.naturalWidth * Number(zoom) / 100 + 'px'; };
      img.src = url;
      return img;
    };
    if (mode === 'overlay' && urls[0] && urls[1]) {
      const wrapper = element('div', undefined, 'overlay-images');
      const before = makeImage(urls[0], 'Baseline'), after = makeImage(urls[1], 'Candidate');
      after.classList.add('candidate'); after.style.opacity = Number($('opacity').value) / 100;
      wrapper.append(before, after); stage.append(wrapper);
    } else {
      const labels = mode === 'diff' ? ['Difference'] : ['Baseline', 'Candidate'];
      for (let i = 0; i < urls.length; i++) {
        const figure = element('figure'); figure.append(element('figcaption', labels[i]), makeImage(urls[i], labels[i])); stage.append(figure);
      }
    }
  } catch (ex) { if (version === detailVersion) { $('stage').replaceChildren(element('p', ex.message)); notice(ex.message, true); } }
}
$('run-filter').oninput = runButtons;
$('status-filter').onchange = snapshotButtons;
$('select-reviewable').onclick = () => {
  if (!canApprove() || approving) return;
  for (const key of reviewableKeys()) selected.add(key);
  snapshotButtons(); approvalState();
};
$('clear-selection').onclick = () => {
  if (!canApprove() || approving || !selected.size) return;
  selected.clear();
  snapshotButtons(); approvalState();
};
$('view-mode').onchange = $('zoom').onchange = () => renderImages();
$('opacity').oninput = () => { const image = $('stage').querySelector('.candidate'); if (image) image.style.opacity = Number($('opacity').value) / 100; };
$('approval').onsubmit = async event => {
  event.preventDefault();
  if (!canApprove() || !selected.size || approving) return;
  if (!confirm(`Approve ${selected.size} snapshot(s) into ${projectId}/${activeRun.channel}?\nExpected baseline: ${short(activeRun.baselineRevision)}\n\n${$('reason').value}`)) return;
  const id = activeRun.id, submittedProject = projectId, version = loadVersion, root = apiRoot();
  approving = true; approvalState(); snapshotButtons(); projectButtons(); runButtons();
  try {
    const revision = await api(`${root}/approvals`, {runId: id, expectedRevision: activeRun.baselineRevision, snapshotKeys: [...selected], actor: $('actor').value, reason: $('reason').value});
    const message = `Approved revision ${short(revision.id)} in ${submittedProject}. Capture again or recompare to verify against it.`;
    if (loadVersion === version && projectId === submittedProject && activeRun?.id === id) {
      try { await selectRun(id); }
      catch (ex) { notice(`${message} Could not refresh the review: ${ex.message}`, true); return; }
    }
    notice(message);
  } catch (ex) { notice(ex.message, true); }
  finally { approving = false; approvalState(); snapshotButtons(); projectButtons(); runButtons(); }
};
async function start() {
  $('connection').textContent = boot.offline ? 'Portable report · read only' : 'Local workspace';
  if (boot.offline) document.querySelector('.brand').href = 'index.html';
  notice('Loading projects…');
  projects = boot.offline ? boot.projects : await api('/api/projects');
  projectId = projects.some(p => p.id === projectId) ? projectId : projects[0]?.id;
  projectButtons();
  if (projectId) await selectProject(projectId, boot.run); else notice('');
}
start().catch(ex => notice(ex.message, true));
