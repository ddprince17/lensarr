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

test('production CSS minimization preserves URL/content escapes, license text and source maps', async (context) => {
  const fs = require('node:fs/promises');
  const os = require('node:os');
  const path = require('node:path');
  const webpack = require('webpack');
  const postcss = require('postcss');
  const directory = await fs.mkdtemp(path.join(os.tmpdir(), 'lensarr-minifier-'));
  context.after(() => fs.rm(directory, { recursive: true, force: true }));
  const dataUrl = 'data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAAB#notice%20poster';
  const content = String.raw`Keep </script> & \"quoted\"`;
  await fs.writeFile(path.join(directory, 'entry.js'), "import './style.css';");
  await fs.writeFile(
    path.join(directory, 'style.css'),
    `/*! Lensarr fixture license */\n/* removable comment */\n.notice { background-image: url("${dataUrl}"); content: "${content}"; color: rgb(255, 0, 0); }`,
  );
  const config = require('../webpack.config.js')({}, { mode: 'production' });
  const compiler = webpack({
    ...config,
    context: path.resolve(__dirname, '..'),
    entry: { app: path.join(directory, 'entry.js'), notice: path.join(directory, 'entry.js') },
    output: { ...config.output, path: path.join(directory, 'dist') },
    devtool: 'source-map',
  });
  context.after(
    () =>
      new Promise((resolve, reject) =>
        compiler.close((error) => (error ? reject(error) : resolve())),
      ),
  );
  const stats = await new Promise((resolve, reject) =>
    compiler.run((error, result) => (error ? reject(error) : resolve(result))),
  );
  assert.equal(stats.hasErrors(), false, stats.toString({ all: false, errors: true }));
  const output = path.join(directory, 'dist');
  const files = await fs.readdir(output);
  const cssFile = files.find((file) => /^app\..*\.css$/.test(file));
  assert.ok(cssFile);
  const css = await fs.readFile(path.join(output, cssFile), 'utf8');
  const declarations = {};
  postcss.parse(css).walkDecls((declaration) => {
    declarations[declaration.prop] = declaration.value;
  });
  assert.ok(declarations['background-image'].includes(dataUrl));
  assert.equal(
    declarations.content.slice(1, -1).replace(/\\(["'])/g, '$1'),
    'Keep </script> & "quoted"',
  );
  assert.ok(!css.includes('removable comment'));
  const emitted = await Promise.all(
    files
      .filter((file) => !file.endsWith('.map'))
      .map((file) => fs.readFile(path.join(output, file), 'utf8')),
  );
  assert.ok(emitted.some((text) => text.includes('Lensarr fixture license')));
  const map = JSON.parse(await fs.readFile(path.join(output, cssFile + '.map'), 'utf8'));
  assert.ok(map.sources.some((source) => source.endsWith('style.css')));
  assert.ok(
    map.sourcesContent.some(
      (source) => source.includes(dataUrl) && source.includes('Keep </script> &'),
    ),
  );
});
