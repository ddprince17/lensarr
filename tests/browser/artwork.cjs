const { artwork } = require('./discovery-fixture.cjs');
const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyArtwork(page, artifactPath) {
  const image = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a1ioAAAAASUVORK5CYII=', 'base64');
  const imageRoute = '**/api/v1/artwork/browser-*';
  const libraryRoute = '**/api/v1/tv/discover?*';
  const peopleRoute = '**/api/v1/people/browse?*';
  const originalUrl = page.url();
  const images = route => route.fulfill(route.request().url().includes('missing') ? { status: 404 } : { status: 200, contentType: 'image/png', body: image });
  const library = async route => {
    const response = await route.fetch();
    const data = await response.json();
    data.items.forEach((row, index) => { const item = row.item; item.posterUrl = index === 0 ? '/api/v1/artwork/browser-poster' : index === 1 ? '/api/v1/artwork/browser-missing' : null; row.artwork = artwork(item); });
    await route.fulfill({ response, json: data });
  };
  const people = async route => {
    const response = await route.fetch();
    const data = await response.json();
    data.items.forEach((person, index) => { person.avatarUrl = index === 0 ? '/api/v1/artwork/browser-avatar' : index === 1 ? '/api/v1/artwork/browser-missing' : null; });
    await route.fulfill({ response, json: data });
  };
  await page.route(imageRoute, images);
  await page.route(libraryRoute, library);
  await page.route(peopleRoute, people);
  try {
    await page.goto(originalUrl.split('#')[0] + '#library');
    await page.reload();
    const posters = page.locator('library-page lens-poster');
    await posters.first().locator('.poster').scrollIntoViewIfNeeded();
    await expect(posters.first().locator('img')).toBeVisible();
    await expect.poll(() => posters.first().locator('img').evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
    await posters.nth(1).locator('.poster').scrollIntoViewIfNeeded();
    await expect(posters.nth(1).locator('.poster-mark')).toBeVisible();
    await expect(posters.nth(2).locator('.poster-mark')).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'library-artwork-and-fallback.png'), fullPage: true });
    await page.getByRole('link', { name: 'People', exact: true }).click();
    const avatars = page.locator('people-page lens-avatar');
    await expect(avatars.first().locator('img')).toBeVisible();
    await expect.poll(() => avatars.first().locator('img').evaluate(element => element.naturalWidth)).toBeGreaterThan(0);
    await expect(avatars.nth(1).locator('img')).toHaveCount(0);
    await expect(avatars.nth(1).locator('.avatar')).not.toBeEmpty();
    await page.screenshot({ path: path.join(artifactPath, 'people-artwork-and-fallback.png'), fullPage: true });
  } finally {
    await page.unroute(imageRoute, images);
    await page.unroute(libraryRoute, library);
    await page.unroute(peopleRoute, people);
    await page.goto(originalUrl);
    await page.reload();
  }
};
