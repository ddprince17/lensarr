const assert = require('node:assert/strict');
const { test } = require('node:test');
const vm = require('node:vm');
const loader = require('./minify-lit-loader.cjs');

function transform(source) {
  return new Promise((resolve, reject) => {
    loader.call(
      {
        resourcePath: 'template.ts',
        async: () => (error, code) => (error ? reject(error) : resolve(code)),
      },
      source,
    );
  });
}

function evaluate(source, handler = () => {}) {
  const context = { html: (strings, ...values) => ({ strings, values }), handler };
  vm.runInNewContext(source, context);
  return context.result;
}

test('compacts Lit markup while preserving property case, bindings and inline word spacing', async () => {
  const source =
    'const name = "Lens"; globalThis.result = html`\n' +
    '  <sample-panel\n    .selectedPerson=${{ name }}\n    ?disabled=${false}\n    @click=${handler}\n  >\n' +
    '    <span>Hello</span> <strong>${name}</strong> &lt;code&gt;\n' +
    '  </sample-panel>\n`;';
  const output = await transform(source);
  assert.ok(output.length < source.length);
  assert.ok(!output.includes('\n'));
  const handler = () => {};
  const result = evaluate(output, handler);
  assert.equal(result.values[0].name, 'Lens');
  assert.equal(result.values[1], false);
  assert.equal(result.values[2], handler);
  assert.equal(result.values[3], 'Lens');
  const markup = result.strings.join('EXPRESSION');
  assert.match(markup, /\.selectedPerson=EXPRESSION/);
  assert.match(markup, /\?disabled=EXPRESSION/);
  assert.match(markup, /@click=EXPRESSION/);
  assert.match(markup, /<span>Hello<\/span> <strong>EXPRESSION<\/strong> &lt;code&gt;/);
});

test('preserves preformatted text and textarea contents', async () => {
  const source =
    'globalThis.result = html`\n  <pre> first\n  second </pre>\n' +
    '  <textarea> first\n  second </textarea>\n`;';
  const result = evaluate(await transform(source));
  assert.match(result.strings[0], /<pre> first\n  second <\/pre>/);
  assert.match(result.strings[0], /<textarea> first\n  second <\/textarea>/);
});

test('leaves ordinary JavaScript strings and unrelated templates untouched', async () => {
  const source =
    'const text = `\n  Keep this\n  exactly.\n`; const value = String.raw`\n  <p>Keep spaces</p>\n`;';
  assert.equal(await transform(source), source);
});

test('passes minification failures to Webpack instead of emitting an incomplete bundle', async () => {
  await assert.rejects(
    transform('globalThis.result = html`<input title="unfinished>`;'),
    /parse error/i,
  );
});
