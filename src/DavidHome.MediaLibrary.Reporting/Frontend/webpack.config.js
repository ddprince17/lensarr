const path = require('path');
const CssMinimizerPlugin = require('css-minimizer-webpack-plugin');
const HtmlWebpackPlugin = require('html-webpack-plugin');
const MiniCssExtractPlugin = require('mini-css-extract-plugin');

module.exports = (_env, argv = {}) => {
  const mode = argv.mode ?? 'production';
  const production = mode === 'production';
  return {
    mode,
    entry: './src/app.ts',
    output: {
      path: path.resolve(__dirname, '../wwwroot/dist'),
      filename: 'app.[contenthash:12].js',
      publicPath: '/dist/',
      clean: true,
    },
    resolve: { extensions: ['.ts', '.js'] },
    devtool: false,
    module: {
      rules: [
        {
          test: /\.ts$/,
          exclude: /node_modules/,
          // Webpack runs loaders right to left: compact Lit templates before Babel.
          use: [
            'babel-loader',
            ...(production ? [path.resolve(__dirname, 'scripts/minify-lit-loader.cjs')] : []),
          ],
        },
        { test: /\.css$/, use: [MiniCssExtractPlugin.loader, 'css-loader', 'postcss-loader'] },
      ],
    },
    optimization: {
      minimize: production,
      // Retain Webpack's JavaScript minimizer when adding CSS minification.
      minimizer: ['...', new CssMinimizerPlugin()],
    },
    plugins: [
      new HtmlWebpackPlugin({ template: './src/index.html' }),
      new MiniCssExtractPlugin({ filename: 'app.[contenthash:12].css' }),
    ],
    performance: {
      hints: production ? 'error' : false,
      maxAssetSize: 250000,
      maxEntrypointSize: 300000,
    },
  };
};
