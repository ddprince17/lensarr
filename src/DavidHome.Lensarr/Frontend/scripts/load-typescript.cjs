const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { transformSync } = require('@babel/core');

// Exercise the actual controller modules with Node's test runner using the same Babel presets as Webpack.
const modules = new Map();
module.exports = function loadTypeScript(file) {
  const filename = path.resolve(file);
  if (modules.has(filename)) return modules.get(filename).exports;
  const loaded = { exports: {} };
  modules.set(filename, loaded);
  const { code } = transformSync(fs.readFileSync(filename, 'utf8'), {
    filename,
    // The test harness resolves controller imports with its own CommonJS loader.
    caller: { name: 'lensarr-tests', supportsStaticESM: false, supportsDynamicImport: false },
  });
  const run = vm.runInThisContext(`(function (require, module, exports) {${code}\n})`, {
    filename,
  });
  run(
    (specifier) =>
      specifier.startsWith('.')
        ? module.exports(path.resolve(path.dirname(filename), `${specifier}.ts`))
        : require(specifier),
    loaded,
    loaded.exports,
  );
  return loaded.exports;
};
