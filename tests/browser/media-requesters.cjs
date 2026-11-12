const path = require('path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

module.exports = async function verifyMediaRequesters(page, artifactPath) {
  const viewport = page.viewportSize();
  const origin = new URL(page.url()).origin;
  const dialog = page.getByRole('dialog');
  const section = dialog.getByRole('region', { name: 'Requested by', exact: true });
  const pattern = '**/api/v1/tv/*/scopes/*/requesters*';
  const date = '2026-10-01T12:00:00Z';
  let mode = 'movie';
  let calls = 0;
  const person = { id: 'one', connectionId: 'first', personId: 'demo-alex', name: 'Alex Morgan', identity: 'linked',
    requestedAt: date, lastObservedAt: date, status: 'Approved', seasons: [], is4K: false };
  const sources = [
    { connectionId: 'first', name: 'Seerr · Home', lastSuccessfulSync: date, state: 'current' },
    { connectionId: 'second', name: 'Seerr · Family', lastSuccessfulSync: date, state: 'stale' },
    { connectionId: 'third', name: 'Seerr · Archive', lastSuccessfulSync: date, state: 'incomplete' },
  ];
  const handler = async route => {
    calls++;
    if (mode === 'failure') return route.fulfill({ status: 502, json: { error: 'Retained request information is temporarily unavailable.' } });
    const query = new URL(route.request().url()).searchParams;
    const items = mode === 'empty' || mode === 'none' || mode === 'no-ids' ? [] : query.has('cursor') ? [{ ...person, id: 'later', name: 'Another retained request' }] : [
      { ...person, seasons: mode === 'tv' ? [0, 2] : [] },
      { ...person, id: 'repeat', status: 'Completed', requestedAt: '2026-09-01T12:00:00Z', seasons: mode === 'tv' ? [3] : [], is4K: true },
      { ...person, id: 'another', connectionId: 'second', personId: 'demo-sam', name: 'Sam Patel', status: 'Pending' },
      { ...person, id: 'unmapped', connectionId: 'third', personId: null, name: 'Retained Seerr name without a linked profile', identity: 'unmapped', status: 'Declined' },
      { ...person, id: 'unknown', personId: null, name: null, identity: 'unavailable', requestedAt: null, lastObservedAt: null, status: 'Status unavailable' },
    ];
    const key = decodeURIComponent(new URL(route.request().url()).pathname.split('/').at(-2));
    return route.fulfill({ json: { titleKey: key, kind: mode === 'tv' ? 'series' : 'movie', hasProviderIds: mode !== 'no-ids', sources: mode === 'none' ? [] : sources,
      requests: { items, hasMore: items.length > 1, nextCursor: items.length > 1 ? 'next-request-page' : null, pageSize: Number(query.get('pageSize')) } } });
  };
  const open = async (title = 'Arrival') => {
    await page.goto(origin + '/#library');
    await page.getByLabel('Search library', { exact: true }).fill(title);
    const button = page.getByRole('button', { name: 'View details for ' + title, exact: true });
    await button.click();
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
    await dialog.locator('[data-evidence="requests"] > summary').click();
    return button;
  };
  const close = async () => {
    await page.keyboard.press('Escape');
    await expect(dialog).not.toBeVisible();
  };
  await page.route(pattern, handler);
  try {
    const title = await open();
    await expect(section.locator('.requester-row')).toHaveCount(5);
    await expect(section.getByRole('button', { name: 'View Alex Morgan in People' })).toHaveCount(2);
    await expect(section.getByText('Requester unavailable', { exact: true })).toBeVisible();
    await expect(section.getByText('Seerr name · No linked People profile', { exact: true })).toBeVisible();
    await expect(section.getByText(/Import is out of date/)).toBeVisible();
    await expect(section.getByText(/Import may be incomplete/)).toBeVisible();
    await section.scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(artifactPath, 'requesters-movie-desktop.png') });
    await close();
    await expect(title).toBeFocused();

    await open();
    await section.getByRole('button', { name: 'View Alex Morgan in People' }).first().click();
    await expect(dialog.getByRole('heading', { name: 'Alex Morgan', exact: true })).toBeVisible();
    await expect(dialog.getByRole('button', { name: 'Watch history', exact: true })).toBeVisible();
    await close();

    mode = 'tv';
    await open('Severance');
    await expect(section.getByText('Seasons 0 (specials), 2 requested', { exact: true })).toBeVisible();
    await expect(section.getByText('Season 3 requested · 4K', { exact: true })).toBeVisible();
    await expect(section.getByText('Series request · Season scope unavailable', { exact: true })).toHaveCount(3);
    await expect(section.getByText(/do not establish episode-level requests/)).toBeVisible();
    await section.scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(artifactPath, 'requesters-tv-desktop.png') });
    for (const width of [390, 320]) {
      await page.setViewportSize({ width, height: 844 });
      await section.scrollIntoViewIfNeeded();
      expect(await page.evaluate(() => document.body.scrollWidth <= innerWidth)).toBe(true);
      expect(await section.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
      await page.screenshot({ path: path.join(artifactPath, `requesters-tv-mobile-${width}.png`) });
    }
    const pages = section.getByRole('navigation', { name: 'Requests pages', exact: true });
    await pages.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(section.getByText('Another retained request', { exact: true })).toBeVisible();
    await expect(pages.getByRole('button', { name: 'Next', exact: true })).toBeDisabled();
    await pages.getByRole('button', { name: 'Previous', exact: true }).click();
    await expect(section.locator('.requester-row')).toHaveCount(5);
    await close();
    await page.setViewportSize(viewport);

    mode = 'empty';
    await open();
    await expect(section.getByText('No matching request is retained for this scope. This does not mean nobody requested it.', { exact: true })).toBeVisible();
    await close();
    mode = 'no-ids';
    await open();
    await expect(section.getByText(/no matching provider IDs/)).toBeVisible();
    await close();
    mode = 'none';
    const before = calls;
    await open();
    await expect.poll(() => calls).toBeGreaterThan(before);
    await expect(section).toHaveCount(0);
    await close();
    mode = 'failure';
    await open();
    await expect(section.getByRole('alert')).toContainText('Retained request information is temporarily unavailable.');
    await expect(dialog.getByText('First observed by this app', { exact: true })).toBeVisible();
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeEnabled();
    mode = 'empty';
    await section.getByRole('button', { name: 'Retry', exact: true }).click();
    await expect(section.getByRole('alert')).toHaveCount(0);
    await expect(section.getByText(/No matching request is retained/)).toBeVisible();
    await close();

    // The Cleanup entry uses the same root modal and independent request reader.
    mode = 'movie';
    await page.goto(origin + '/#cleanup');
    const candidates = page.getByRole('region', { name: 'Cleanup candidates', exact: true });
    await candidates.getByRole('checkbox', { name: 'Show ineligible titles', exact: true }).check();
    await candidates.getByRole('searchbox', { name: 'Search cleanup titles', exact: true }).fill('Arrival');
    await candidates.getByRole('button', { name: 'View details for Arrival', exact: true }).click();
    await dialog.locator('[data-evidence="requests"] > summary').click();
    await expect(section.locator('.requester-row')).toHaveCount(5);
    await close();
  } finally {
    await page.unroute(pattern, handler);
    await page.setViewportSize(viewport);
  }
};
