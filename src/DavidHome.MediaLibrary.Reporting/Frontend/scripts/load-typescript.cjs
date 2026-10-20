const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const ts = require('typescript');

// Exercise the actual controller modules with Node's test runner and the existing TS compiler.
const modules = new Map();
module.exports = function loadTypeScript(file) {
  const filename = path.resolve(file);
  if (modules.has(filename)) return modules.get(filename).exports;
  const loaded = { exports: {} };
  modules.set(filename, loaded);
  const { outputText } = ts.transpileModule(fs.readFileSync(filename, 'utf8'), {
    compilerOptions: {
      target: ts.ScriptTarget.ES2022,
      module: ts.ModuleKind.CommonJS,
      useDefineForClassFields: false,
    },
    fileName: filename,
  });
  const run = vm.runInThisContext(`(function (require, module, exports) {${outputText}\n})`, {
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
