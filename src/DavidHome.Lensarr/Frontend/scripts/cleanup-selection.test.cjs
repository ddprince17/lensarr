const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { changeCleanupSelection } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/cleanup-selection.ts'),
);
const episode = (number) => `series~tv~1:${number}`;
function scope(key, numbers, validChildren = numbers) {
  return {
    key,
    complete: true,
    eligible: true,
    fingerprint: `proof:${key}`,
    episodeCount: numbers.length,
    episodeKeys: numbers.map(episode),
    episodeFingerprints: Object.fromEntries(validChildren.map((n) => [episode(n), `proof:${n}`])),
    episodeAssets: Object.fromEntries(numbers.map((n) => [episode(n), [`asset:${n}`]])),
    item: { key, title: 'Series', scopeKind: 'wholeTitle' },
  };
}
const empty = () => ({ selected: new Set(), proofs: new Map() });

test('a page selection is atomic and does not mutate its input', () => {
  const before = empty();
  const nodes = Array.from({ length: 201 }, (_, n) => scope(episode(n + 1), [n + 1]));
  assert.equal(changeCleanupSelection(before, nodes, true, 200), null);
  assert.equal(before.selected.size, 0);
  assert.equal(before.proofs.size, 0);
  const after = changeCleanupSelection(before, nodes.slice(0, 200), true, 200);
  assert.equal(after.selected.size, 200);
  assert.equal(after.proofs.size, 200);
  assert.equal(before.selected.size, 0);
});

test('overlapping parent and child bulk selections normalize to the frozen parent', () => {
  const parent = scope('series', [1, 2, 3]);
  for (const nodes of [
    [parent, scope(episode(2), [2])],
    [scope(episode(2), [2]), parent],
  ]) {
    const after = changeCleanupSelection(empty(), nodes, true, 200);
    assert.deepEqual([...after.selected], ['series']);
    assert.equal(after.proofs.size, 1);
    assert.deepEqual(after.proofs.get('series').episodeKeys, [episode(1), episode(2), episode(3)]);
  }
});

test('child deselection narrows a whole parent to its frozen independently verified children', () => {
  const parent = scope('series', [1, 2, 3]);
  const before = changeCleanupSelection(empty(), [parent], true, 200);
  const after = changeCleanupSelection(before, [scope(episode(2), [2])], false, 200);
  assert.deepEqual([...after.selected], [episode(1), episode(3)]);
  assert.equal(after.proofs.get(episode(1)).fingerprint, 'proof:1');
  assert.equal(after.proofs.get(episode(1)).item.scopeKind, 'episode');
  assert.equal(after.proofs.get(episode(1)).item.key, episode(1));
  assert.equal(after.proofs.has(episode(4)), false);
  assert.deepEqual([...before.selected], ['series']);
});

test('a valid closed parent cannot manufacture independently invalid shared-file children', () => {
  const parent = scope('series', [1, 2, 3], [3]);
  const before = changeCleanupSelection(empty(), [parent], true, 200);
  assert.deepEqual([...before.selected], ['series']);
  assert.equal(changeCleanupSelection(before, [scope(episode(1), [1])], false, 200), null);
  assert.deepEqual([...before.selected], ['series']);
});

test('invalid proof in a mixed page cannot partially select the valid rows', () => {
  const before = empty();
  assert.equal(
    changeCleanupSelection(
      before,
      [
        scope(episode(1), [1]),
        {
          ...scope(episode(2), [2]),
          eligible: false,
        },
      ],
      true,
      200,
    ),
    null,
  );
  assert.equal(before.selected.size, 0);
});
