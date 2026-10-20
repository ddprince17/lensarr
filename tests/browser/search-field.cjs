const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifySearchSpacing(page, artifactPath) {
  const input = page.getByLabel('Search library', { exact: true });
  const preference = page.getByLabel('Theme', { exact: true });
  const previousTheme = await preference.inputValue();
  const viewport = page.viewportSize();
  for (const theme of ['light', 'dark']) {
    await preference.selectOption(theme);
    for (const width of [1440, 390]) {
      await page.setViewportSize({ width, height: 1100 });
      for (const text of ['', 'Arrival']) {
        await input.fill(text);
        const spacing = await input.evaluate(element => {
          const field = element.getBoundingClientRect();
          const lens = element.parentElement.querySelector('.icon').getBoundingClientRect();
          const style = getComputedStyle(element);
          return {
            gap: field.left + parseFloat(style.borderLeftWidth) + parseFloat(style.paddingLeft) - lens.right,
            alignment: Math.abs((field.top + field.bottom) / 2 - (lens.top + lens.bottom) / 2),
          };
        });
        expect(spacing.gap).toBeGreaterThanOrEqual(8);
        expect(spacing.alignment).toBeLessThan(1);
      }
    }
    await input.clear();
    await input.locator('..').screenshot({ path: path.join(artifactPath, `media-search-${theme}.png`) });
  }
  await preference.selectOption(previousTheme);
  await page.setViewportSize(viewport);
};
