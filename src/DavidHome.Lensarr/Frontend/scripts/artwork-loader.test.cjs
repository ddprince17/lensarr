const assert = require('node:assert/strict');
const path = require('node:path');
const { test } = require('node:test');
const loadTypeScript = require('./load-typescript.cjs');
const { ArtworkLoader } = loadTypeScript(
  path.resolve(__dirname, '../src/services/artwork-loader.ts'),
);
const { ArtworkController } = loadTypeScript(
  path.resolve(__dirname, '../src/controllers/artwork-controller.ts'),
);
const settle = () => new Promise((resolve) => setImmediate(resolve));

test('96 artwork requests use at most two transfers, including response bodies', async () => {
  const original = global.fetch;
  const transfers = [];
  global.fetch = async (source, options) => {
    let finish;
    const body = new Promise((resolve, reject) => {
      finish = () => resolve(new Blob(['image']));
      options.signal.addEventListener('abort', () => reject(options.signal.reason), { once: true });
    });
    transfers.push({ source, options, finish });
    return { ok: true, blob: () => body };
  };
  const controllers = Array.from({ length: 96 }, () => new AbortController());
  const loader = new ArtworkLoader();
  const pending = Promise.allSettled(
    controllers.map((controller, index) => loader.load(`image-${index}`, controller.signal)),
  );
  try {
    await settle();
    assert.equal(transfers.length, 2);
    assert.ok(
      transfers.every(
        (item) => item.options.priority === 'low' && item.options.credentials === 'same-origin',
      ),
    );
    transfers[0].finish();
    await settle();
    assert.equal(transfers.length, 3);
    assert.equal(transfers[2].source, 'image-2');
  } finally {
    controllers.forEach((controller) => controller.abort());
    await pending;
    global.fetch = original;
  }
});

test('queued cancellations do not fetch obsolete artwork or block later jobs', async () => {
  const original = global.fetch;
  const transfers = [];
  global.fetch = (source, options) =>
    new Promise((resolve, reject) => {
      transfers.push({ source, resolve });
      options.signal.addEventListener('abort', () => reject(options.signal.reason), { once: true });
    });
  const loader = new ArtworkLoader();
  const controllers = Array.from({ length: 4 }, () => new AbortController());
  const pending = Promise.allSettled(
    controllers.map((controller, index) => loader.load(`image-${index}`, controller.signal)),
  );
  try {
    controllers[2].abort();
    controllers[0].abort();
    await settle();
    assert.deepEqual(
      transfers.map((item) => item.source),
      ['image-0', 'image-1', 'image-3'],
    );
  } finally {
    controllers.forEach((controller) => controller.abort());
    await pending;
    global.fetch = original;
  }
});

test('failed artwork frees its transfer slot and retains the HTTP failure', async () => {
  const original = global.fetch;
  global.fetch = async (source) =>
    source === 'missing'
      ? { ok: false, status: 404 }
      : { ok: true, blob: async () => new Blob(['image']) };
  try {
    const loader = new ArtworkLoader();
    const signal = new AbortController().signal;
    const result = await Promise.allSettled(
      ['missing', 'one', 'two'].map((source) => loader.load(source, signal)),
    );
    assert.equal(result[0].status, 'rejected');
    assert.match(result[0].reason.message, /404/);
    assert.ok(result.slice(1).every((item) => item.status === 'fulfilled'));
  } finally {
    global.fetch = original;
  }
});

test('artwork observes the visible box and rejects stale downloads without waiting for them', async () => {
  const originalFetch = global.fetch;
  const originalObserver = global.IntersectionObserver;
  const transfers = [];
  const observers = [];
  global.fetch = (source, options) =>
    new Promise((resolve) => {
      transfers.push({
        source,
        options,
        finish: () => resolve({ ok: true, blob: async () => new Blob([source]) }),
      });
    });
  global.IntersectionObserver = class {
    constructor(callback, options) {
      this.callback = callback;
      this.options = options;
      observers.push(this);
    }
    observe(target) {
      this.target = target;
    }
    disconnect() {}
  };
  const box = {};
  let source = 'old';
  let updates = 0;
  const host = {
    addController() {},
    requestUpdate() {
      updates++;
    },
    querySelector: () => box,
  };
  const controller = new ArtworkController(host, () => source, '.poster');
  try {
    controller.hostUpdate();
    controller.hostUpdated();
    assert.equal(observers[0].target, box);
    assert.equal(observers[0].options.rootMargin, '200px');
    assert.equal(transfers.length, 0);
    observers[0].callback([{ isIntersecting: true }]);
    source = 'current';
    controller.hostUpdate();
    controller.hostUpdated();
    assert.equal(transfers[0].options.signal.aborted, true);
    transfers[1].finish();
    await settle();
    const current = controller.url;
    assert.match(current, /^blob:/);
    transfers[0].finish();
    await settle();
    assert.equal(controller.url, current);
    observers[0].callback([{ isIntersecting: false }]);
    assert.equal(controller.url, '');
    await assert.rejects(originalFetch(current));
    assert.ok(updates > 0);
  } finally {
    controller.hostDisconnected();
    transfers.forEach((transfer) => transfer.finish());
    await settle();
    global.fetch = originalFetch;
    global.IntersectionObserver = originalObserver;
  }
});

test('HTTP and decoding failures retain fallback, and disconnection aborts pending artwork', async () => {
  const originalFetch = global.fetch;
  const originalWarning = console.warn;
  const warnings = [];
  let signal;
  let fail = false;
  global.fetch = async (_source, options) => {
    signal = options.signal;
    if (_source === 'pending')
      return new Promise((_resolve, reject) => {
        options.signal.addEventListener('abort', () => reject(options.signal.reason), {
          once: true,
        });
      });
    if (fail) return { ok: false, status: 503 };
    return { ok: true, blob: async () => new Blob(['image']) };
  };
  console.warn = (...message) => warnings.push(message);
  let source = 'one';
  const host = { addController() {}, requestUpdate() {}, querySelector: () => ({}) };
  const controller = new ArtworkController(host, () => source, '.avatar');
  try {
    controller.hostUpdate();
    controller.hostUpdated();
    await settle();
    assert.match(controller.url, /^blob:/);
    controller.rejectImage('blob:old');
    assert.ok(controller.url);
    controller.rejectImage(controller.url);
    assert.equal(controller.url, '');
    assert.equal(controller.failed, true);
    fail = true;
    source = 'two';
    controller.hostUpdate();
    controller.hostUpdated();
    await settle();
    assert.equal(controller.failed, true);
    assert.equal(warnings.length, 2);
    assert.match(warnings[1][1].message, /503/);
    source = 'pending';
    controller.hostUpdate();
    controller.hostUpdated();
    assert.equal(signal.aborted, false);
    controller.hostDisconnected();
    await settle();
    assert.equal(signal.aborted, true);
    assert.equal(controller.url, '');
  } finally {
    controller.hostDisconnected();
    global.fetch = originalFetch;
    console.warn = originalWarning;
  }
});

test('scope artwork falls through own and season failures without losing authenticated loading', async () => {
  const originalFetch = global.fetch,
    originalWarning = console.warn;
  const calls = [],
    warnings = [];
  global.fetch = async (source, options) => {
    calls.push({ source, options });
    return source === 'series'
      ? { ok: true, blob: async () => new Blob(['series']) }
      : { ok: false, status: 404 };
  };
  console.warn = (...args) => warnings.push(args);
  const box = {};
  let controller;
  const host = {
    addController() {},
    querySelector: () => box,
    requestUpdate() {
      queueMicrotask(() => {
        controller.hostUpdate();
        controller.hostUpdated();
      });
    },
  };
  controller = new ArtworkController(
    host,
    () => ['episode', 'episode', 'season', 'series'],
    '.poster',
  );
  try {
    controller.hostUpdate();
    controller.hostUpdated();
    for (let i = 0; i < 6; i++) await settle();
    assert.deepEqual(
      calls.map((call) => call.source),
      ['episode', 'season', 'series'],
    );
    assert.ok(
      calls.every(
        (call) => call.options.credentials === 'same-origin' && call.options.priority === 'low',
      ),
    );
    assert.match(controller.url, /^blob:/);
    assert.equal(controller.failed, false);
    assert.equal(warnings.length, 0);
    controller.hostDisconnected();
    await settle();
    assert.equal(calls.length, 3, 'queued renders cannot reload disconnected private artwork');
  } finally {
    controller.hostDisconnected();
    await settle();
    global.fetch = originalFetch;
    console.warn = originalWarning;
  }
});

test('scope artwork stops at six unique candidates and never loops after all fail', async () => {
  const originalFetch = global.fetch,
    originalWarning = console.warn;
  const calls = [],
    warnings = [];
  global.fetch = async (source) => {
    calls.push(source);
    return { ok: false, status: 404 };
  };
  console.warn = (...args) => warnings.push(args);
  const box = {};
  let controller;
  const host = {
    addController() {},
    querySelector: () => box,
    requestUpdate() {
      queueMicrotask(() => {
        controller.hostUpdate();
        controller.hostUpdated();
      });
    },
  };
  controller = new ArtworkController(
    host,
    () => Array.from({ length: 10 }, (_, i) => 'candidate-' + i),
    '.poster',
  );
  try {
    controller.hostUpdate();
    controller.hostUpdated();
    for (let i = 0; i < 12; i++) await settle();
    assert.equal(calls.length, 6);
    assert.equal(new Set(calls).size, 6);
    assert.equal(controller.failed, true);
    assert.equal(warnings.length, 1);
    controller.hostUpdated();
    await settle();
    assert.equal(calls.length, 6);
  } finally {
    controller.hostDisconnected();
    await settle();
    global.fetch = originalFetch;
    console.warn = originalWarning;
  }
});
