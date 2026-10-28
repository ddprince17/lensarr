const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { ManualAiController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/manual-ai-controller.ts'),
);
const { PreservationController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/preservation-controller.ts'),
);
const { PreservationTitlesController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/preservation-titles-controller.ts'),
);
const host = () => ({
  addController() {},
  requestUpdate() {},
  async loadPage() {},
  async openModal() {},
});
const response = (value, status = 200) => new Response(JSON.stringify(value), { status });
const exported = (parts = 1, requestId = 'request') => ({
  requestId,
  prompts: Array.from({ length: parts }, (_, index) => `Complete prompt ${index + 1}`),
  catalogCount: parts * 200,
});
const title = (key) => ({ key, title: key, kind: 'movie', year: 2000, available: true });
const draft = (keys, explanation = 'Review imported metadata.') => ({
  items: keys.map((key) => ({ title: title(key), reason: 'Family metadata.' })),
  explanation,
  unresolvedTerms: ['Audience needs review.'],
  catalogCount: 400,
});
const ruleDraft = () => ({
  rule: {
    match: 'all',
    genres: ['Family'],
    tags: [],
    collections: [],
    ratings: [],
    libraryIds: [],
    kinds: ['movie'],
  },
  explanation: 'Imported Family genre.',
  unresolvedTerms: ['Review audience suitability.'],
  matches: [{ key: 'family', title: 'Family film', kind: 'movie' }],
});

test('metadata imports populate the existing editable rule, explanation, limitations and preview without saving', async () => {
  const controller = new PreservationController(host());
  const original = global.fetch;
  const calls = [];
  global.fetch = async (url, init) => {
    calls.push([url, init.method, JSON.parse(init.body)]);
    return response(url.endsWith('ai-prompts') ? exported() : ruleDraft());
  };
  try {
    controller.changeRulePrompt('Preserve family movies');
    await controller.manual.prepare();
    controller.manual.changeResponse('complete AI reply');
    await controller.manual.importResponse();
    assert.equal(controller.state.rule.expression.match, 'all');
    assert.equal(controller.state.ruleExplanation, 'Imported Family genre.');
    assert.deepEqual(controller.state.ruleUnresolved, ['Review audience suitability.']);
    assert.equal(controller.state.rulePreviewed, true);
    assert.deepEqual(controller.state.ruleMatches, ruleDraft().matches);
    assert.equal(controller.state.ruleAcceptedPrompt, 'Preserve family movies');
    assert.deepEqual(
      calls.map(([url]) => url),
      ['/api/v1/exceptions/ai-prompts', '/api/v1/exceptions/ai-import'],
    );
    assert.equal(calls[1][2].requestId, 'request');
    assert.equal(calls[1][2].part, 1);
    assert.ok(calls.every(([, method]) => method === 'POST'));
    controller.changeCondition([], (group) => ({ ...group, match: 'any' }));
    assert.equal(controller.state.rulePreviewed, false);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('title review waits for every validated part and preserves manual selections, reasons and limitations', async () => {
  const controller = new PreservationTitlesController(host());
  controller.reset([title('manual')]);
  controller.changePrompt('Keep family titles');
  const original = global.fetch;
  const calls = [];
  let fail = true;
  global.fetch = async (url, init) => {
    const body = JSON.parse(init.body);
    calls.push([url, init.method, body]);
    if (url.endsWith('ai-prompts')) return response(exported(2));
    if (body.part === 2 && fail)
      return response({ error: 'The reply belongs to another part.' }, 400);
    return response(body.part === 1 ? draft(['manual', 'first']) : draft(['second']));
  };
  try {
    await controller.manual.prepare();
    controller.manual.changeResponse('part one');
    await controller.manual.importResponse();
    assert.equal(controller.state.proposal, null);
    assert.deepEqual(controller.manual.state.validatedParts, [0]);
    controller.manual.selectPart(1);
    controller.manual.changeResponse('wrong part');
    await controller.manual.importResponse();
    assert.match(controller.manual.state.error, /another part/);
    assert.equal(controller.state.proposal, null);
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual'],
    );
    fail = false;
    controller.manual.changeResponse('correct part two');
    await controller.manual.importResponse();
    assert.equal(controller.state.proposal.catalogCount, 400);
    assert.equal(controller.state.proposal.explanation, 'Review imported metadata.');
    assert.deepEqual(controller.state.proposal.unresolvedTerms, ['Audience needs review.']);
    assert.equal(controller.state.proposal.items[1].reason, 'Family metadata.');
    assert.deepEqual(controller.state.proposalSelection, ['first', 'second']);
    controller.selectSuggestion('second', false);
    controller.addSuggestions();
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual', 'first'],
    );
    assert.equal(controller.state.acceptedPrompt, 'Keep family titles');
    controller.manual.selectPart(0);
    assert.equal(controller.manual.state.responses[0], 'part one');
    controller.manual.changeResponse('edited part one');
    assert.deepEqual(controller.manual.state.validatedParts, [1]);
    assert.equal(controller.state.proposal, null);
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual', 'first'],
    );
    assert.ok(calls.every(([, method]) => method === 'POST'));
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('changed prompts reject delayed exports and imports even when fetch ignores cancellation', async () => {
  const original = global.fetch;
  const pending = [];
  global.fetch = (url, init) => new Promise((resolve) => pending.push({ url, init, resolve }));
  const controller = new PreservationTitlesController(host());
  try {
    controller.changePrompt('First request');
    const first = controller.manual.prepare();
    controller.changePrompt('Second request');
    const second = controller.manual.prepare();
    assert.equal(pending[0].init.signal.aborted, true);
    pending[1].resolve(response(exported(1, 'new')));
    await second;
    pending[0].resolve(response(exported(1, 'old')));
    await first;
    assert.equal(controller.manual.state.exported.requestId, 'new');
    controller.manual.changeResponse('new reply');
    const importing = controller.manual.importResponse();
    controller.changePrompt('Third request');
    pending[2].resolve(response(draft(['stale'])));
    await importing;
    assert.equal(controller.state.proposal, null);
    assert.equal(controller.manual.state.exported, null);
    assert.deepEqual(controller.manual.state.validatedParts, []);
    assert.equal(controller.manual.state.busy, false);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('closing a form or switching AI method cannot apply a delayed reply or replace the existing rule', async () => {
  const controller = new PreservationController(host());
  const original = global.fetch;
  let release;
  global.fetch = async (url) =>
    url.endsWith('ai-prompts')
      ? response(exported())
      : new Promise((resolve) => {
          release = resolve;
        });
  try {
    controller.changeRulePrompt('Keep family movies');
    await controller.manual.prepare();
    controller.manual.changeResponse('reply');
    const originalRule = controller.state.rule;
    const pending = controller.manual.importResponse();
    controller.cancelPending();
    release(response(ruleDraft()));
    await pending;
    assert.strictEqual(controller.state.rule, originalRule);
    assert.equal(controller.state.rulePreviewed, false);
    assert.equal(controller.manual.state.busy, false);
    const connected = controller.suggestRule();
    controller.manual.setMethod('manual');
    release(response(ruleDraft()));
    await connected;
    assert.strictEqual(controller.state.rule, originalRule);
    assert.equal(controller.state.ruleAiLoading, false);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('failed rule imports leave reviewed conditions and their original prompt intact when saving', async () => {
  const controller = new PreservationController(host());
  const original = global.fetch;
  let saved;
  let reject = false;
  global.fetch = async (url, init) => {
    if (init.method === 'PUT') {
      saved = JSON.parse(init.body);
      return new Response(null);
    }
    if (url.endsWith('ai-prompts')) return response(exported());
    return reject ? response({ error: 'Unsupported metadata.' }, 400) : response(ruleDraft());
  };
  try {
    controller.changeRulePrompt('Original request');
    await controller.manual.prepare();
    controller.manual.changeResponse('valid reply');
    await controller.manual.importResponse();
    const reviewed = controller.state.rule;
    controller.changeRulePrompt('Unaccepted new request');
    await controller.manual.prepare();
    reject = true;
    controller.manual.changeResponse('invalid reply');
    await controller.manual.importResponse();
    assert.strictEqual(controller.state.rule, reviewed);
    assert.match(controller.manual.state.error, /Unsupported metadata/);
    await controller.saveProtection({
      id: 'reviewed',
      name: 'Family',
      mode: 'ai',
      expiresAt: '2027-12-01',
    });
    assert.equal(saved.prompt, 'Original request');
    assert.equal(saved.rule.expression.conditions.length, reviewed.expression.conditions.length);
    assert.equal(saved.expiresAt, '2027-12-01T23:59:59.000Z');
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('clipboard failures expose a selectable prompt and changing parts during import preserves progress', async () => {
  const originalFetch = global.fetch;
  const originalNavigator = Object.getOwnPropertyDescriptor(globalThis, 'navigator');
  let copied;
  let release;
  let completed = 0;
  const controller = new ManualAiController(
    host(),
    '/exceptions/titles',
    () => {
      completed++;
    },
    () => {},
  );
  global.fetch = async (url) =>
    url.endsWith('ai-prompts')
      ? response(exported(2))
      : new Promise((resolve) => {
          release = resolve;
        });
  Object.defineProperty(globalThis, 'navigator', {
    configurable: true,
    value: {
      clipboard: {
        async writeText(text) {
          copied = text;
        },
      },
    },
  });
  try {
    controller.reset('Keep favourites');
    await controller.prepare();
    await controller.copyPrompt();
    assert.equal(copied, 'Complete prompt 1');
    assert.match(controller.state.copyStatus, /copied/);
    navigator.clipboard.writeText = async () => {
      throw new Error('Permission denied');
    };
    await controller.copyPrompt();
    assert.equal(controller.state.copyFallback, true);
    assert.match(controller.state.copyStatus, /Select and copy/);
    controller.changeResponse('reply');
    const pending = controller.importResponse();
    controller.selectPart(1);
    release(response(draft(['stale'])));
    await pending;
    assert.equal(completed, 0);
    assert.deepEqual(controller.state.validatedParts, []);
    assert.equal(controller.state.responses[0], 'reply');
  } finally {
    controller.cancel();
    global.fetch = originalFetch;
    if (originalNavigator) Object.defineProperty(globalThis, 'navigator', originalNavigator);
    else delete globalThis.navigator;
  }
});
