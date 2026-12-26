const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const root = path.join(__dirname, '../..');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const app = read('tools/admin/app.js');
const between = (source, start, end) => {
  const first = source.indexOf(start);
  const last = source.indexOf(end, first);
  assert(first >= 0 && last > first, `${start} was not found`);
  return source.slice(first, last);
};
const packs = fs.readdirSync(path.join(root, 'examples/collections')).filter(name => name.endsWith('.circuitcollection'))
  .map(name => JSON.parse(read(`examples/collections/${name}`)));

function node(value = '') {
  const classes = new Set();
  return {
    value, hidden: false, dataset: {}, style: { setProperty() {} }, attributes: {}, listeners: {}, children: [],
    classList: { toggle: (name, on) => on ? classes.add(name) : classes.delete(name), contains: name => classes.has(name) },
    addEventListener(name, listener) { this.listeners[name] = listener; }, setAttribute(name, text) { this.attributes[name] = text; },
    removeAttribute(name) { delete this.attributes[name]; }, append(...items) { this.children.push(...items); }, replaceChildren(...items) { this.children = items; },
    closest: () => null, querySelector: () => node(), focus() { this.focused = true; }
  };
}

function setup(values = {}, extra = {}) {
  const nodes = {};
  for (const [id, value] of Object.entries(values)) nodes[id] = node(value);
  const context = vm.createContext({
    document: { getElementById: id => nodes[id] ||= node(), querySelectorAll: () => [], querySelector: () => node() },
    window: { addEventListener() {}, setTimeout() {} }, location: { origin: 'http://127.0.0.1' }, navigator: {},
    element: (tag, name, text) => Object.assign(node(), { className: name, textContent: text }), clone: value => JSON.parse(JSON.stringify(value)),
    DEFAULT_THEME: 'midnight', overlayConfig: {}, overlayFilePath: '', streamCheck: null, renderStreamCheck() {}, firstRunStarterConfiguration: null, ...extra
  });
  vm.runInContext(between(app, 'const defaultSystemProfile', 'const messageDefinitions') + between(app, 'function wizardSlug(', 'function normalizeModel(') + read('tools/admin/setup.js'), context);
  return { context, nodes, run: code => vm.runInContext(code, context) };
}

const ownValues = {
  wizardGameName: 'Card Quest', wizardRedemptionName: 'Pull a Card', wizardItemSingular: 'card', wizardItemPlural: 'cards',
  wizardCollectionSingular: 'set', wizardCollectionPlural: 'sets', wizardCurrencyName: 'Coins', wizardCollectionName: 'First Set',
  wizardAccent: '#123456', wizardItems: 'Ace\n\n Ace \nKing'
};

test('every ready-made game becomes a complete game with its own words and look', () => {
  assert.equal(packs.length, 3);
  const { context, run } = setup();
  for (const pack of packs) {
    context.pack = pack;
    const game = run('setupGameFromPack(pack)');
    assert.equal(game.name, pack.profile.gameName);
    assert.equal(game.sample.parts.length, 15);
    assert.ok(game.colors, `${game.name} needs a look in setupLooks`);
    assert.equal(game.profile.accent, game.colors.accentColor);
    assert.equal(game.profile.commands.inventory, pack.profile.commands.inventory);
    assert.equal(game.profile.commands.gift, 'gift', 'commands the pack leaves out keep their defaults');
    assert.doesNotMatch(game.profile.messages.redeemSuccess, /scan|component/i);
  }
});

test('a pack that cannot be used is left out', () => {
  const { run } = setup();
  assert.equal(run('setupGameFromPack({ collections: {}, profile: { gameName: "x" } })'), null);
  assert.equal(run('setupGameFromPack({})'), null);
});

test('my own list builds unique items and keeps the chosen words', () => {
  const { run } = setup(ownValues);
  assert.equal(run('validateOwnGame()'), '');
  const game = run('buildOwnGame()');
  const collection = game.configuration.components.collections.first_set;
  assert.deepEqual(Array.from(collection.parts, part => part.id), ['first_set_ace', 'first_set_ace_2', 'first_set_king']);
  assert.equal(game.profile.itemSingular, 'card');
  assert.equal(game.profile.redemptionName, 'Pull a Card');
  assert.equal(game.colors.accentColor, '#123456');
});

test('my own list points at what is missing, opening the optional words when needed', () => {
  const { nodes, run } = setup({ ...ownValues, wizardCurrencyName: '' });
  const details = { open: false };
  nodes.wizardCurrencyName.closest = selector => selector === 'details' ? details : { querySelector: () => ({ textContent: 'Game currency' }) };
  assert.match(run('validateOwnGame()'), /Game currency/);
  assert.equal(details.open, true);
  assert.equal(nodes.wizardCurrencyName.focused, true);
  assert.match(setup({ ...ownValues, wizardItems: ' \n' }).run('validateOwnGame()'), /at least one item/);
});

test('creating the game moves on to Twitch, and a failure stays on the first step', async () => {
  let sent;
  const calls = { loadConfiguration: async () => {}, refreshStreamCheck: async () => {} };
  const good = setup(ownValues, { ...calls, fetch: async (url, options) => { sent = [url, JSON.parse(options.body)]; return { ok: true, json: async () => ({ ok: true }) }; } });
  good.run('setupChoice = SETUP_OWN');
  await good.run('createSetupGame()');
  assert.equal(sent[0], '/api/first-run');
  assert.equal(sent[1].overlayColors.barColor, '#123456');
  assert.equal(good.run('setupStep'), 2);

  const bad = setup(ownValues, { ...calls, fetch: async () => ({ ok: false, json: async () => ({ errors: ['Disk is full.'] }) }) });
  bad.run('setupChoice = SETUP_OWN');
  await bad.run('createSetupGame()');
  assert.equal(bad.run('setupStep'), 1);
  assert.equal(bad.nodes.wizardError.textContent, 'Disk is full.');
  assert.equal(bad.nodes.wizardNextButton.disabled, false);
});

test('a setup step is ticked only when its live check passes', () => {
  const cards = [{ tone: 'good' }, { tone: 'good' }, { tone: 'todo', action: 'obs' }];
  const { run } = setup({}, { streamCheck: {}, describeStreamCheck: () => ({ cards }) });
  run('setSetupStep(3)');
  assert.equal(run('setupStepDone(2)'), true);
  assert.equal(run('setupStepDone(3)'), false);
  assert.equal(run('setupChecksForStep(describeStreamCheck().cards, 3)[0].action'), '', 'the step is already the instructions');
  cards[2].tone = 'good';
  assert.equal(run('setupStepDone(3)'), true);
});

test('every page is reachable from the menu', () => {
  const html = read('tools/admin/index.html');
  const pages = [...html.matchAll(/<section id="(\w+)View" class="view/g)].map(match => match[1]).sort();
  const tabs = [...html.matchAll(/class="section-tab" data-view="(\w+)"/g)].map(match => match[1]);
  assert.deepEqual(['overview', ...tabs].sort(), pages);
  const sections = [...html.matchAll(/data-section="(\w+)"/g)].map(match => match[1]);
  assert.deepEqual(sections, ['home', 'game', 'viewers', 'stream', 'settings']);
  for (const name of sections.slice(1)) assert.ok(html.includes(`data-section-tabs="${name}"`));
  for (const [, view] of html.matchAll(/data-jump-view="(\w+)"/g)) assert.ok(pages.includes(view), view);
});

test('Latest reveals names the outcome and its age', () => {
  const context = vm.createContext({});
  vm.runInContext(between(read('tools/admin/stream-check.js'), 'function revealAge(', 'let renderedReveals'), context);
  const outcome = reveal => { context.reveal = reveal; return vm.runInContext('revealOutcome(reveal).text', context); };
  assert.equal(outcome({}), 'New');
  assert.equal(outcome({ isDuplicate: true, quantity: 3 }), 'Duplicate x3');
  assert.equal(outcome({ rareLabel: 'RARE PULL' }), 'RARE PULL');
  assert.equal(outcome({ newlyCompleted: true, rareLabel: 'RARE PULL' }), 'Collection complete');
  const now = Date.parse('2026-01-02T00:00:00Z');
  assert.equal(context.revealAge('2026-01-01T23:59:40Z', now), 'just now');
  assert.equal(context.revealAge('2026-01-01T23:55:00Z', now), '5 min ago');
  assert.equal(context.revealAge('2026-01-01T00:00:00Z', now), '1 day ago');
  assert.equal(context.revealAge('nonsense', now), '');
});
