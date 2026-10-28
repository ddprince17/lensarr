// Terser leaves whitespace inside Lit's HTML template strings untouched.
module.exports = function minifyLitTemplates(source) {
  const done = this.async();
  import('minify-literals')
    .then(({ minifyHTMLLiterals }) =>
      minifyHTMLLiterals(source, {
        fileName: this.resourcePath,
        sourceMap: false,
        css: false,
        html: {
          collapseWhitespace: true,
          conservativeCollapse: true,
          caseSensitive: true,
          collapseBooleanAttributes: false,
          decodeEntities: false,
          removeEmptyAttributes: false,
          removeDefaultTypeAttributes: false,
          minifyJS: false,
        },
      }),
    )
    .then((result) => done(null, result?.code ?? source), done);
};
