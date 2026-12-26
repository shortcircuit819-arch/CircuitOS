const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = fs.readFileSync(path.join(__dirname, '../admin/app.js'), 'utf8');
function deferred() { let resolve; const promise = new Promise(done => { resolve = done; }); return { promise, resolve }; }
function contextFor(fetch) {
  const timers = new Map(); let next = 0;
  const context = vm.createContext({
    dirty: false, catalogRevision: 'r1', catalogSavedSnapshot: '{"weight":1}', catalogUndoHistory: new Map(), catalogSaveTimer: null,
    catalogSaveInFlight: false, catalogSaveError: '', catalogLoadGeneration: 0, economyAssistantBusy: false, economyCatalogStale: false,
    profilesData: { activeProfileId: 'one' }, model: { weight: 1 },
    serializeModel: () => context.model, normalizeModel: value => { context.model = value; }, validateModel: () => [],
    window: { setTimeout(fn) { timers.set(++next, fn); return next; }, clearTimeout(id) { timers.delete(id); } },
    saveButton: {}, document: { querySelectorAll: () => [], querySelector: () => null, getElementById: () => ({}) }, renderAll() {}, showNotice() {},
    fetch: fetch || (async () => ({ ok: true, json: async () => ({ ok: true, revision: 'r2' }) }))
  });
  for (const [start, end] of [['function markDirty(', 'function normalizeProfile('], ['async function _saveCatalogData(', 'async function saveConfiguration(']]) {
    const first = source.indexOf(start); vm.runInContext(source.slice(first, source.indexOf(end, first)), context);
  }
  return { context, timers };
}
test('catalog typing coalesces to one pending idle save', () => {
  const { context, timers } = contextFor();
  vm.runInContext('markDirty(); markDirty(); markDirty()', context);
  assert.equal(timers.size, 1);
});
test('invalid draft stays unsaved without scheduling a request', () => {
  const { context, timers } = contextFor();
  context.validateModel = () => ['Weight invalid'];
  vm.runInContext('markDirty()', context);
  assert.equal(timers.size, 0);
  assert.equal(context.dirty, true);
});
test('acknowledged autosave keeps newer typing and schedules it without rebuilding the form', async () => {
  const pending = deferred(); let requests = 0, renders = 0;
  const { context, timers } = contextFor(async () => { requests++; await pending.promise; return { ok: true, json: async () => ({ ok: true, revision: 'r2' }) }; });
  context.renderAll = () => { renders++; };
  context.model.weight = 2; context.dirty = true;
  const saving = vm.runInContext('_saveCatalogData()', context);
  context.model.weight = 3;
  vm.runInContext('markDirty()', context);
  assert.equal(requests, 1); assert.equal(timers.size, 0);
  pending.resolve(); await saving;
  assert.equal(context.model.weight, 3); assert.equal(context.dirty, true); assert.equal(renders, 0);
  assert.equal(context.catalogSavedSnapshot, '{"weight":2}');
  assert.equal(context.catalogUndoHistory.get('one')[0].before, '{"weight":1}');
  assert.equal(timers.size, 1);
});
test('failed autosave preserves draft without adding undo or looping retries', async () => {
  const { context, timers } = contextFor(async () => ({ ok: false, status: 500, json: async () => ({ errors: ['Disk unavailable'] }) }));
  context.model.weight = 2; context.dirty = true;
  await assert.rejects(vm.runInContext('_saveCatalogData()', context), /Disk unavailable/);
  assert.equal(context.dirty, true); assert.equal(context.catalogRevision, 'r1');
  assert.equal(context.catalogUndoHistory.size, 0); assert.equal(timers.size, 0);
  assert.match(context.catalogSaveError, /Disk unavailable/);
});
test('undo only removes history after the revision-checked save succeeds', async () => {
  const { context } = contextFor(async () => ({ ok: false, status: 409, json: async () => ({ errors: ['Changed elsewhere'] }) }));
  context.catalogUndoHistory.set('one', [{ before: '{"weight":1}', after: '{"weight":2}' }]);
  context.model.weight = 2; context.catalogSavedSnapshot = '{"weight":2}';
  await assert.rejects(vm.runInContext('_saveCatalogData(true)', context));
  assert.equal(context.catalogUndoHistory.get('one').length, 1);
  assert.equal(context.model.weight, 2);
  assert.equal(context.economyCatalogStale, true);
});

test('typing during undo preserves the newer draft and pauses automatic writes', async () => {
  const pending = deferred();
  const { context, timers } = contextFor(async () => { await pending.promise; return { ok: true, json: async () => ({ ok: true, revision: 'r2' }) }; });
  context.catalogUndoHistory.set('one', [{ before: '{"weight":1}', after: '{"weight":2}' }]);
  context.model.weight = 2; context.catalogSavedSnapshot = '{"weight":2}';
  const saving = vm.runInContext('_saveCatalogData(true)', context);
  context.model.weight = 3; vm.runInContext('markDirty()', context);
  pending.resolve(); await saving;
  assert.equal(context.model.weight, 3); assert.equal(context.dirty, true);
  assert.equal(context.catalogSavedSnapshot, '{"weight":1}');
  assert.equal(context.economyCatalogStale, true); assert.equal(timers.size, 0);
});

test('empty numeric field remains an invalid draft instead of becoming zero', () => {
  const { context, timers } = contextFor();
  let input;
  context.element = () => ({ append() {} });
  context.document.createElement = () => input = { addEventListener(_, fn) { this.onInput = fn; } };
  context.renderOverview = () => {};
  context.validateModel = () => Number.isFinite(context.model.weight) ? [] : ['Weight required'];
  const start = source.indexOf('function makeField(');
  vm.runInContext(source.slice(start, source.indexOf('function renderCollectionList(', start)), context);
  vm.runInContext('makeField("Weight", "number", 1, next => { model.weight = Number(next); })', context);
  input.value = ''; input.onInput();
  assert.equal(Number.isNaN(context.model.weight), true); assert.equal(timers.size, 0);
  input.value = '0'; input.onInput();
  assert.equal(context.model.weight, 0); assert.equal(timers.size, 1);
});

test('full reload cannot replace catalog edits made while its reads are pending', async () => {
  const pending = deferred();
  const { context } = contextFor(async () => { await pending.promise; return { ok: true, json: async () => ({}) }; });
  Object.assign(context, { profileDirty: false, overlayDirty: false, roleNamesDirty: false, achievementsDirty: false, economyAssistantDirty: false, clearNotice() {}, loadProfiles: async () => {} });
  const start = source.indexOf('async function loadConfiguration(');
  vm.runInContext(source.slice(start, source.indexOf('async function refreshOperationalData(', start)), context);
  const loading = vm.runInContext('loadConfiguration(true)', context);
  context.model.weight = 3; context.dirty = true;
  pending.resolve(); await loading;
  assert.equal(context.model.weight, 3); assert.equal(context.dirty, true); assert.equal(context.catalogRevision, 'r1');
});

test('restore cancels scheduled autosave and keeps recovery blocked if reload cannot adopt', async () => {
  const pending = deferred();
  const { context, timers } = contextFor(async () => { await pending.promise; return { ok: true, json: async () => ({ ok: true }) }; });
  Object.assign(context, { selectedBackupPreview: { file: { fileName: 'backup.json', targetLabel: 'catalog' } }, selectedBackupFile: 'backup.json', loadConfiguration: async () => false });
  context.window.confirm = () => true;
  vm.runInContext('markDirty()', context); assert.equal(timers.size, 1);
  const start = source.indexOf('async function restoreSelectedBackup(');
  vm.runInContext(source.slice(start, source.indexOf('function element(', start)), context);
  const restoring = vm.runInContext('restoreSelectedBackup()', context);
  assert.equal(context.catalogSaveInFlight, true); assert.equal(timers.size, 0);
  vm.runInContext('markDirty()', context); assert.equal(timers.size, 0);
  pending.resolve(); await restoring;
  assert.equal(context.catalogSaveInFlight, false); assert.equal(context.economyCatalogStale, true);
  assert.equal(timers.size, 0);
});

test('weight summary follows draft values without replacing its node', () => {
  const { context } = contextFor(); const summary = { dataset: { collectionWeight: 'cards' } };
  context.collections = [{ key: 'cards', value: { weight: 47 } }];
  context.document.querySelectorAll = selector => selector === '[data-collection-weight]' ? [summary] : [];
  vm.runInContext('markDirty()', context); assert.equal(summary.textContent, 'weight 47');
  context.collections[0].value.weight = NaN;
  vm.runInContext('markDirty()', context); assert.equal(summary.textContent, 'weight unfinished');
});
