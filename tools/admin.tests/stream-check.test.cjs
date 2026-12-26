const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const read = file => fs.readFileSync(path.join(__dirname, '../..', file), 'utf8');
function load(file, start, end) {
  const source = read(file);
  const first = source.indexOf(start);
  const last = source.indexOf(end, first);
  assert(first >= 0 && last > first, `${start} was not found in ${file}`);
  const context = vm.createContext({});
  vm.runInContext(source.slice(first, last), context);
  return context;
}

const overlay = load('overlays/lower-quarter/overlay.js', 'function revealKey(', 'function acceptState(');
const now = Date.parse('2026-01-01T00:00:10Z');
const reveal = (id, until = '2026-01-01T00:00:25Z') => ({ revealId: id, updatedAtUtc: '2026-01-01T00:00:05Z', visibleUntilUtc: until });
const ids = list => Array.from(list, item => item.revealId).join();

test('a burst of pulls is shown in order and only once', () => {
  const first = overlay.newReveals({ recent: [reveal('a')] }, new Set(), now);
  assert.equal(ids(first.fresh), 'a');
  const burst = { recent: ['a', 'b', 'c', 'd'].map(id => reveal(id)) };
  const second = overlay.newReveals(burst, first.known, now);
  assert.equal(ids(second.fresh), 'b,c,d');
  assert.equal(overlay.newReveals(burst, second.known, now).fresh.length, 0);
});

test('opening the overlay shows only the current reveal, never old ones', () => {
  assert.equal(ids(overlay.newReveals({ recent: [reveal('a'), reveal('b')] }, null, now).fresh), 'b');
  assert.equal(overlay.newReveals({ recent: [reveal('a', '2026-01-01T00:00:01Z')] }, null, now).fresh.length, 0);
});

test('a state file from an older version still shows', () => {
  const { revealId, ...old } = reveal('x');
  assert.equal(overlay.newReveals(old, new Set(), now).fresh.length, 1);
  assert.equal(overlay.newReveals({}, null, now).fresh.length, 0);
});

test('waiting reveals shorten the one on screen but never lengthen it', () => {
  assert.equal(overlay.revealDuration(8, 0), 8000);
  assert.equal(overlay.revealDuration(8, 2), 3500);
  assert.equal(overlay.revealDuration(8, 12), 2000);
  assert.equal(overlay.revealDuration(1.5, 12), 1500);
});

const check = load('tools/admin/stream-check.js', 'function streamCheckTime(', 'function streamCheckActions(');
const status = (twitch, reward, obs, ready = false) => ({
  ready,
  twitch: { state: twitch, login: 'me', detail: '', since: '2026-01-01T00:00:00Z', chatReady: true },
  reward: { state: reward, title: 'Pull', cost: 100, detail: 'Reason' },
  overlay: { state: obs, lastSeenSeconds: obs === 'obs' ? 2 : null }
});

test('the headline says ready only when everything is, and otherwise names the first problem', () => {
  assert.equal(check.describeStreamCheck(status('listening', 'ready', 'obs', true)).headline.title, 'Ready to go live');
  const ended = check.describeStreamCheck(status('sign-in', 'ready', 'obs')).headline;
  assert.equal(ended.tone, 'bad');
  assert.equal(ended.action, 'signIn');
  assert.equal(check.describeStreamCheck(status('listening', 'ready', 'missing')).headline.title, 'Not ready to go live yet');
});

test('every unfinished check offers a fix, and working ones offer none', () => {
  for (const [twitch, reward, obs] of [['signed-out', 'off', 'missing'], ['sign-in', 'problem', 'browser'], ['retrying', 'off', 'disabled']])
    for (const card of check.describeStreamCheck(status(twitch, reward, obs)).cards) assert.ok(card.action, card.title);
  for (const card of check.describeStreamCheck(status('listening', 'ready', 'obs', true)).cards) assert.equal(card.action, undefined);
});
