const fs = require('node:fs');
const path = require('node:path');
const ts = require('typescript');

const sourceRoot = path.resolve(__dirname, '../src');
const failures = [];
let files = 0;
function check(directory) {
  for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
    const file = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      check(file);
      continue;
    }
    if (!file.endsWith('.ts')) continue;
    files++;
    const text = fs.readFileSync(file, 'utf8');
    const tree = ts.createSourceFile(file, text, ts.ScriptTarget.Latest, true);
    const declarations = [];
    function visit(node) {
      if (
        ts.isClassDeclaration(node) ||
        ts.isInterfaceDeclaration(node) ||
        ts.isTypeAliasDeclaration(node) ||
        ts.isEnumDeclaration(node)
      )
        declarations.push(node);
      ts.forEachChild(node, visit);
    }
    visit(tree);
    if (declarations.length > 1) failures.push(`${file}: keep each named type in its own file.`);
    for (const declaration of declarations) {
      const expected = declaration.name?.text.replace(/([a-z0-9])([A-Z])/g, '$1-$2').toLowerCase();
      if (expected !== path.basename(file, '.ts'))
        failures.push(`${file}: expected ${expected}.ts.`);
    }
    if (
      /(?:pages|dialogs|components)[/\\]/.test(path.relative(sourceRoot, file)) &&
      tree.statements.some(
        (statement) =>
          ts.isImportDeclaration(statement) &&
          statement.moduleSpecifier.text.endsWith('/api-client'),
      )
    ) {
      failures.push(`${file}: put HTTP operations in a controller or service.`);
    }
  }
}
check(sourceRoot);
if (failures.length) {
  console.error(failures.join('\n'));
  process.exitCode = 1;
} else {
  console.log(`Frontend organization passed for ${files} TypeScript files.`);
}
