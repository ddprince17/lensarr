const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { PreservationTitlesController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/preservation-titles-controller.ts'),
);
const { PreservationController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/preservation-controller.ts'),
);
const host = () => ({
  addController() {},
  requestUpdate() {},
  async loadPage() {},
  async openModal() {},
});
const title = (key, name = key) => ({
  key,
  title: name,
  kind: 'movie',
  year: 2000,
  available: true,
});
const response = (value, status = 200) => new Response(JSON.stringify(value), { status });
const page = (items, current = 1, total = items.length) => ({
  items,
  hasMore: current === 1 && total > items.length,
  nextCursor: current === 1 && total > items.length ? 'title-boundary' : null,
  pageSize: 24,
});
const flush = () => new Promise((resolve) => setImmediate(resolve));

test('title search loads further pages, searches the full catalog and deduplicates overlapping results', async () => {
  const controller = new PreservationTitlesController(host());
  const original = global.fetch;
  const calls = [];
  global.fetch = async (url) => {
    calls.push(url);
    return response(
      url.includes('cursor=title-boundary')
        ? page([title('second'), title('third')], 2, 3)
        : page([title('first'), title('second')], 1, 3),
    );
  };
  try {
    await controller.searchTitles('Family 1999');
    await controller.searchTitles('Family 1999', true);
    assert.deepEqual(
      controller.state.choices.map((item) => item.key),
      ['first', 'second', 'third'],
    );
    assert.equal(controller.state.page, 2);
    assert.equal(controller.state.hasMore, false);
    assert.ok(calls.every((url) => url.includes('/exceptions/titles?search=Family%201999')));
    assert.ok(calls.every((url) => !url.includes('days=')));
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('delayed search results cannot replace a newer query even when transport ignores abort', async () => {
  const controller = new PreservationTitlesController(host());
  const original = global.fetch;
  const pending = [];
  global.fetch = (url, init) => new Promise((resolve) => pending.push({ url, init, resolve }));
  try {
    const first = controller.searchTitles('old');
    const second = controller.searchTitles('new');
    assert.equal(pending[0].init.signal.aborted, true);
    pending[1].resolve(response(page([title('new')])));
    await second;
    pending[0].resolve(response(page([title('old')])));
    await first;
    assert.deepEqual(
      controller.state.choices.map((item) => item.key),
      ['new'],
    );
    assert.equal(controller.state.query, 'new');
    assert.equal(controller.state.searchLoading, false);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('typing debounces requests and cancelling the picker clears its pending timer', async () => {
  const controller = new PreservationTitlesController(host());
  const original = global.fetch;
  const calls = [];
  global.fetch = async (url) => {
    calls.push(url);
    return response(page([title('final')]));
  };
  try {
    controller.queueSearch('F');
    controller.queueSearch('Fam');
    controller.queueSearch('Family');
    await new Promise((resolve) => setTimeout(resolve, 250));
    assert.equal(calls.length, 1);
    assert.ok(calls[0].includes('search=Family'));
    controller.queueSearch('cancelled');
    controller.cancelPending();
    await new Promise((resolve) => setTimeout(resolve, 250));
    assert.equal(calls.length, 1);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('choosing requires Add, supports several unique titles and never sends a save request', async () => {
  const controller = new PreservationTitlesController(host());
  const original = global.fetch;
  const calls = [];
  global.fetch = async (url, init) => {
    calls.push([url, init.method]);
    return response(page([]));
  };
  try {
    controller.choose(title('one'));
    assert.deepEqual(controller.state.selected, []);
    controller.addChoice();
    controller.choose(title('two'));
    controller.addChoice();
    controller.choose(title('one'));
    controller.addChoice();
    await flush();
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['one', 'two'],
    );
    assert.ok(calls.every(([, method]) => method === 'GET'));
    controller.removeTitle('one');
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['two'],
    );
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('cancelled selection resolution cannot replace the selections of another rule', async () => {
  const controller = new PreservationTitlesController(host());
  const original = global.fetch;
  let resolve;
  global.fetch = () =>
    new Promise((completion) => {
      resolve = completion;
    });
  try {
    const pending = controller.resolveSelection(['old-rule']);
    controller.reset([title('new-rule')]);
    resolve(response([title('old-rule')]));
    await pending;
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['new-rule'],
    );
    assert.equal(controller.state.selectionLoading, false);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('search failures offer a retry without clearing already selected titles', async () => {
  const controller = new PreservationTitlesController(host());
  controller.reset([title('manual')]);
  const original = global.fetch;
  global.fetch = async () => response({ error: 'Library temporarily unavailable' }, 503);
  try {
    await controller.searchTitles('Family');
    assert.equal(controller.state.searchError, 'Library temporarily unavailable');
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual'],
    );
    global.fetch = async () => response(page([title('found')]));
    await controller.searchTitles('Family');
    assert.equal(controller.state.searchError, '');
    assert.equal(controller.state.choices[0].key, 'found');
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('AI proposals remain separate until accepted and merge with manually chosen titles', async () => {
  const controller = new PreservationTitlesController(host());
  controller.reset([title('manual')]);
  controller.changePrompt('Preserve family movies');
  const original = global.fetch;
  const calls = [];
  global.fetch = async (url, init) => {
    calls.push([url, JSON.parse(init.body)]);
    return response({
      items: ['manual', 'new-one', 'new-two'].map((key) => ({
        title: title(key),
        reason: 'Family film',
      })),
      explanation: 'Review the ratings',
      unresolvedTerms: [],
      catalogCount: 135,
    });
  };
  try {
    await controller.suggestTitles();
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual'],
    );
    assert.deepEqual(controller.state.proposalSelection, ['new-one', 'new-two']);
    controller.selectSuggestion('new-two', false);
    controller.addSuggestions();
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual', 'new-one'],
    );
    assert.equal(controller.state.acceptedPrompt, 'Preserve family movies');
    assert.deepEqual(calls, [
      ['/api/v1/exceptions/titles/ai-draft', { prompt: 'Preserve family movies' }],
    ]);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('changing the prompt or dismissing the dialog rejects late AI proposals', async () => {
  const controller = new PreservationTitlesController(host());
  controller.reset([title('manual')]);
  controller.changePrompt('Old prompt');
  const original = global.fetch;
  let resolve;
  global.fetch = () =>
    new Promise((completion) => {
      resolve = completion;
    });
  try {
    const pending = controller.suggestTitles();
    controller.changePrompt('New prompt');
    resolve(
      response({
        items: [{ title: title('stale'), reason: 'old prompt' }],
        explanation: '',
        unresolvedTerms: [],
        catalogCount: 135,
      }),
    );
    await pending;
    assert.equal(controller.state.proposal, null);
    assert.equal(controller.state.aiLoading, false);
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual'],
    );
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('a failed AI request leaves manual selections intact and reports the failure', async () => {
  const controller = new PreservationTitlesController(host());
  controller.reset([title('manual')]);
  controller.changePrompt('Preserve family movies');
  const original = global.fetch;
  global.fetch = async () =>
    response({ error: 'OpenAI returned HTTP 429. Verify account limits.' }, 502);
  try {
    await controller.suggestTitles();
    assert.match(controller.state.aiError, /429/);
    assert.equal(controller.state.aiLoading, false);
    assert.deepEqual(
      controller.state.selected.map((item) => item.key),
      ['manual'],
    );
    assert.equal(controller.state.proposal, null);
  } finally {
    controller.cancelPending();
    global.fetch = original;
  }
});

test('saving explicit titles sends one group with the reviewed keys and accepted prompt', async () => {
  const controller = new PreservationController(host());
  controller.titles.reset([title('one'), title('two')], 'Preserve family movies');
  const original = global.fetch;
  let payload;
  global.fetch = async (url, init) => {
    assert.equal(url, '/api/v1/exceptions/title-group');
    payload = JSON.parse(init.body);
    return new Response(null, { status: 200 });
  };
  try {
    await controller.saveProtection({
      id: 'title-group',
      name: 'Family favourites',
      mode: 'item',
      expiresAt: '',
    });
    assert.deepEqual(payload.itemKeys, ['one', 'two']);
    assert.equal(payload.itemKey, null);
    assert.equal(payload.rule, null);
    assert.equal(payload.prompt, 'Preserve family movies');
  } finally {
    controller.titles.cancelPending();
    global.fetch = original;
  }
});

test('legacy single-title rules open as editable title sets even beyond the first search page', async () => {
  const controller = new PreservationController(host());
  const original = global.fetch;
  global.fetch = async (url, init) => {
    if (url.endsWith('/resolve')) {
      assert.deepEqual(JSON.parse(init.body).itemKeys, ['legacy']);
      return response([title('legacy', 'A previously selected movie')]);
    }
    return response({ genres: [], tags: [], collections: [], ratings: [], libraryIds: [] });
  };
  try {
    await controller.editProtection({
      id: 'old',
      name: 'Legacy rule',
      itemKey: 'legacy',
      rule: null,
      expiresAt: null,
      prompt: null,
    });
    await flush();
    assert.equal(controller.state.formProtection.mode, 'item');
    assert.equal(controller.titles.state.selected[0].title, 'A previously selected movie');
  } finally {
    controller.titles.cancelPending();
    global.fetch = original;
  }
});
