const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { PreservationController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/preservation-controller.ts'),
);
const { emptyRule } = loadTypeScript(path.resolve(__dirname, '../src/models/rule.ts'));
const {
  condition,
  conditionGroup,
  ruleExpression,
  editableRule,
  expressionText,
  completeExpression,
} = loadTypeScript(path.resolve(__dirname, '../src/utils/rule-expression.ts'));
const { ruleOptions, searchRuleOptions } = loadTypeScript(
  path.resolve(__dirname, '../src/utils/rule-options.ts'),
);

const vocabulary = {
  genres: ['Animation', 'Anime', 'Drama'],
  tags: ['Kids'],
  collections: ['Favourites'],
  ratings: ['PG'],
  libraryIds: ['plex:movies'],
  libraryNames: { 'plex:movies': 'Movies' },
};
const options = ruleOptions(vocabulary);
const option = (field, value) =>
  options.find((item) => item.field === field && item.value === value);
function controller() {
  return new PreservationController({
    addController() {},
    requestUpdate() {},
    async loadPage() {},
  });
}

test('searches category and value prefixes without confusing categories or requiring exact words', () => {
  assert.deepEqual(
    searchRuleOptions(options, '  gEnRe   aNi ').map((item) => item.value),
    ['Animation', 'Anime'],
  );
  assert.deepEqual(
    searchRuleOptions(options, 'Library Mov').map((item) => item.value),
    ['plex:movies'],
  );
  assert.deepEqual(
    searchRuleOptions(options, 'Tags Ki').map((item) => item.value),
    ['Kids'],
  );
  assert.deepEqual(searchRuleOptions(options, 'Rating Ani'), []);
  assert.equal(searchRuleOptions(options, '').length, 9);
});

test('converts legacy arrays and kinds into the same nested expression without changing the original rule', () => {
  const legacy = {
    ...emptyRule(),
    match: 'any',
    genres: ['Animation', 'Anime'],
    tags: ['Kids'],
    kinds: ['movie'],
  };
  const expected = conditionGroup('all', [
    conditionGroup('any', [
      conditionGroup('any', [condition('genre', 'Animation'), condition('genre', 'Anime')]),
      condition('tag', 'Kids'),
    ]),
    condition('kind', 'movie'),
  ]);
  assert.deepEqual(ruleExpression(legacy), expected);
  const converted = editableRule(legacy);
  assert.deepEqual(converted.expression, expected);
  assert.deepEqual(converted.genres, []);
  assert.deepEqual(converted.kinds, []);
  assert.equal(legacy.expression, undefined);
  converted.expression.conditions[0].conditions[0].conditions[0].value = 'changed';
  assert.equal(legacy.genres[0], 'Animation');
});

test('groups selected rows into parenthesized OR before the outer AND and invalidates old previews', () => {
  const review = controller();
  review.addCondition([], option('genre', 'Animation'));
  review.addCondition([], option('genre', 'Anime'));
  review.addCondition([], option('library', 'plex:movies'));
  const prior = review.state.rule;
  review.state.ruleMatches = [{ key: 'old-preview' }];
  review.state.rulePreviewed = true;
  review.groupConditions([], [0, 1], 'any');
  assert.deepEqual(
    review.state.rule.expression,
    conditionGroup('all', [
      conditionGroup('any', [condition('genre', 'Animation'), condition('genre', 'Anime')]),
      condition('library', 'plex:movies'),
    ]),
  );
  assert.equal(
    expressionText(review.state.rule.expression, vocabulary),
    '(Genre: Animation OR Genre: Anime) AND Library: Movies',
  );
  assert.equal(
    prior.expression.conditions.length,
    3,
    'Edits must not mutate a previously captured preview request.',
  );
  assert.equal(review.state.rulePreviewed, false);
  assert.deepEqual(review.state.ruleMatches, []);
});

test('nested group edits, removal and ungrouping preserve neighboring conditions', () => {
  const review = controller();
  review.addCondition([], option('library', 'plex:movies'));
  review.addConditionGroup([]);
  assert.equal(completeExpression(review.state.rule.expression), false);
  review.addCondition([1], option('genre', 'Animation'));
  review.addCondition([1], option('tag', 'Kids'));
  review.changeCondition([1], (group) => ({ ...group, match: 'all' }));
  assert.equal(completeExpression(review.state.rule.expression), true);
  review.removeCondition([1, 0]);
  assert.equal(review.state.rule.expression.conditions[1].conditions[0].value, 'Kids');
  review.ungroupConditions([1]);
  assert.deepEqual(review.state.rule.expression.conditions, [
    condition('library', 'plex:movies'),
    condition('tag', 'Kids'),
  ]);
  review.removeCondition([1]);
  assert.equal(review.state.rule.expression.conditions[0].field, 'library');
});

test('nonadjacent grouping preserves order and rejects stale indices without losing the current rule', () => {
  const review = controller();
  for (const entry of [option('genre', 'Animation'), option('tag', 'Kids'), option('rating', 'PG')])
    review.addCondition([], entry);
  review.groupConditions([], [2, 0, 2], 'all');
  assert.deepEqual(review.state.rule.expression.conditions, [
    conditionGroup('all', [condition('genre', 'Animation'), condition('rating', 'PG')]),
    condition('tag', 'Kids'),
  ]);
  const prior = review.state.rule;
  assert.throws(() => review.groupConditions([], [0, 9], 'any'), RangeError);
  assert.strictEqual(review.state.rule, prior);
});

test('bounds expression size and depth before replacing the current rule', () => {
  const review = controller();
  for (let index = 0; index < 99; index++) review.addCondition([], option('tag', 'Kids'));
  const full = review.state.rule;
  assert.throws(() => review.addCondition([], option('genre', 'Anime')), /at most 100/);
  assert.strictEqual(review.state.rule, full);
  let nested = condition('tag', 'Kids');
  for (let index = 0; index < 5; index++) nested = conditionGroup('all', [nested]);
  review.state.rule = { ...emptyRule(), expression: nested };
  assert.throws(
    () => review.changeCondition([], (root) => conditionGroup('all', [root])),
    /6 levels/,
  );
});

test('a delayed preview cannot label newly edited conditions with stale matches', async () => {
  const review = controller();
  review.addCondition([], option('genre', 'Animation'));
  const originalFetch = global.fetch;
  let resolve;
  global.fetch = () =>
    new Promise((completion) => {
      resolve = completion;
    });
  try {
    const pending = review.previewRule();
    review.addCondition([], option('library', 'plex:movies'));
    resolve(new Response(JSON.stringify([{ key: 'stale' }]), { status: 200 }));
    await pending;
    assert.equal(review.state.rulePreviewed, false);
    assert.deepEqual(review.state.ruleMatches, []);
  } finally {
    global.fetch = originalFetch;
  }
});

test('the saved API payload retains explicit grouping and reviewed expiration', async () => {
  const review = controller();
  review.addCondition([], option('genre', 'Animation'));
  review.addCondition([], option('genre', 'Anime'));
  review.addCondition([], option('library', 'plex:movies'));
  review.groupConditions([], [0, 1], 'any');
  const originalFetch = global.fetch;
  let payload;
  global.fetch = async (url, init) => {
    assert.equal(url, '/api/v1/exceptions/rule-1');
    payload = JSON.parse(init.body);
    return new Response(null, { status: 200 });
  };
  try {
    await review.saveProtection({
      id: 'rule-1',
      name: 'Animation in Movies',
      mode: 'rule',
      expiresAt: '2027-01-01',
      itemKey: '',
    });
    assert.equal(payload.rule.expression.match, 'all');
    assert.equal(payload.rule.expression.conditions[0].match, 'any');
    assert.equal(payload.rule.expression.conditions[1].value, 'plex:movies');
    assert.deepEqual(payload.rule.genres, []);
    assert.equal(payload.expiresAt, '2027-01-01T23:59:59.000Z');
    assert.equal(payload.itemKey, null);
  } finally {
    global.fetch = originalFetch;
  }
});
