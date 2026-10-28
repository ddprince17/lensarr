const path = require('path');
const { expect } = require('../../src/DavidHome.MediaLibrary.Reporting/Frontend/node_modules/@playwright/test');

module.exports = async function verifyPeopleDuplicates(page, artifactPath) {
  const origin = new URL(page.url()).origin;
  const viewport = page.viewportSize();
  let matches = Array.from({ length: 13 }, (_, index) => {
    const suffix = String(index).padStart(2, '0');
    const email = `viewer${suffix}@example.test`;
    return { email,
      first: { id: `review-profile-source-${suffix}`, name: `Viewer ${suffix}`, email, providers: ['jellyfin'], reportEnabled: false, libraryAccessConfirmed: false },
      second: { id: `review-profile-target-${suffix}`, name: `Viewer ${suffix} Plex`, email, providers: ['plex', 'tautulli'], reportEnabled: true, libraryAccessConfirmed: true }
    };
  });
  const reviewed = [], dismissed = [];
  let failList = true, failMerge = false;
  const browse = async route => {
    if (failList) return route.fulfill({ status: 503, json: { error: 'Matches temporarily unavailable.' } });
    const query = new URL(route.request().url()).searchParams;
    const search = (query.get('search') || '').trim().toLowerCase();
    const filtered = matches.filter(match => [match.email, match.first.name, match.second.name].some(value => value.toLowerCase().includes(search)));
    const offset = Number(query.get('cursor') || 0), size = Number(query.get('pageSize') || 12);
    await route.fulfill({ json: { items: filtered.slice(offset, offset + size), pageSize: size,
      hasMore: offset + size < filtered.length, nextCursor: offset + size < filtered.length ? String(offset + size) : null } });
  };
  const merge = async route => {
    if (failMerge) return route.fulfill({ status: 409, json: { error: 'The shared email changed. Refresh the matches and review them again.' } });
    const sourceId = new URL(route.request().url()).pathname.split('/').at(-2);
    const input = route.request().postDataJSON();
    reviewed.push({ sourceId, ...input });
    matches = matches.filter(match => ![match.first.id, match.second.id].includes(sourceId));
    await route.fulfill({ json: {} });
  };
  const separate = async route => {
    const input = route.request().postDataJSON();
    dismissed.push(input);
    matches = matches.filter(match => match.email !== input.email);
    await route.fulfill({ json: {} });
  };
  await page.route('**/api/v1/people/duplicates?*', browse);
  await page.route('**/api/v1/people/review-profile-*/merge', merge);
  await page.route('**/api/v1/people/duplicates/*/keep-separate', separate);
  const panel = page.locator('people-duplicates details');
  const rows = panel.locator('.duplicate-row');
  const search = panel.getByRole('searchbox', { name: 'Search duplicate matches', exact: true });
  const paging = panel.getByRole('navigation', { name: 'Duplicate matches pages', exact: true });
  const dialog = page.getByRole('dialog');
  try {
    await page.goto(origin + '/#people'); await page.reload();
    await expect(panel.getByRole('alert')).toContainText('Matches temporarily unavailable.');
    failList = false;
    await panel.getByRole('button', { name: 'Retry', exact: true }).click();
    await expect(rows).toHaveCount(12);
    await expect(panel).not.toHaveAttribute('open');
    await panel.locator('summary').click();
    await expect(rows.first()).toContainText('Shared email: viewer00@example.test');
    await paging.getByRole('button', { name: 'Next', exact: true }).click();
    await expect(rows).toHaveCount(1);
    await expect(rows).toContainText('Viewer 12');
    const lastMatch = matches.pop();
    await panel.getByRole('button', { name: 'Refresh matches', exact: true }).click();
    await expect(rows).toHaveCount(0);
    await expect(panel.getByText('No matches on this page. Choose Previous to review earlier matches.', { exact: true })).toBeVisible();
    await paging.getByRole('button', { name: 'Previous', exact: true }).click();
    await expect(rows).toHaveCount(12);
    matches.push(lastMatch);
    await search.fill('no-matching-viewer');
    await expect(rows).toHaveCount(0);
    await expect(panel.getByText('No matching duplicate profiles. Try another name or email.', { exact: true })).toBeVisible();
    await expect(search).toBeVisible();
    await search.fill('viewer12@');
    await expect(rows).toHaveCount(1);
    await expect(rows).toContainText('Viewer 12');
    await search.fill('');
    await expect(rows).toHaveCount(12);
    await page.evaluate(() => window.scrollTo(0, 0));
    await page.screenshot({ path: path.join(artifactPath, 'people-duplicate-suggestions.png'), animations: 'disabled' });
    await rows.first().getByRole('button', { name: 'Review profiles', exact: true }).click();
    await expect(dialog.getByRole('heading', { name: 'Review matching profiles', exact: true })).toBeVisible();
    await expect(dialog).toContainText('The selected profile keeps its name, email');
    await expect(dialog.getByRole('radio').first()).toBeChecked();
    const sourceChoice = dialog.locator('input[value="review-profile-source-00"]');
    await sourceChoice.check();
    expect(reviewed).toHaveLength(0);
    await page.screenshot({ path: path.join(artifactPath, 'people-duplicate-review.png') });
    await dialog.getByRole('button', { name: 'Combine profiles', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    expect(reviewed).toEqual([{ sourceId: 'review-profile-target-00', targetPersonId: 'review-profile-source-00', matchingEmail: 'viewer00@example.test' }]);
    await expect(rows).toHaveCount(12);

    await rows.first().getByRole('button', { name: 'Review profiles', exact: true }).click();
    failMerge = true;
    await dialog.getByRole('button', { name: 'Combine profiles', exact: true }).click();
    await expect(dialog.getByRole('alert')).toContainText('The shared email changed.');
    await expect(dialog.getByRole('radio').first()).toBeChecked();
    await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    failMerge = false;
    await panel.getByRole('button', { name: 'Refresh matches', exact: true }).click();
    await rows.first().getByRole('button', { name: 'Keep separate', exact: true }).click();
    await expect(rows).toHaveCount(11);
    expect(dismissed).toEqual([{ targetPersonId: 'review-profile-target-01', email: 'viewer01@example.test' }]);

    await page.getByLabel('Theme', { exact: true }).selectOption('dark');
    await page.setViewportSize({ width: 320, height: 844 });
    await page.evaluate(() => window.scrollTo(0, 0));
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'people-duplicate-suggestions-mobile.png'), animations: 'disabled' });
    await rows.first().getByRole('button', { name: 'Review profiles', exact: true }).click();
    await expect(dialog.getByRole('radio')).toHaveCount(2);
    expect(await dialog.evaluate(element => element.scrollWidth <= element.clientWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'people-duplicate-review-mobile.png') });
    await dialog.getByRole('button', { name: 'Cancel', exact: true }).click();

    await page.setViewportSize(viewport);
    await page.getByLabel('Theme', { exact: true }).selectOption('system');
    await page.locator('.person-card').first().getByRole('button', { name: 'Manage profile', exact: true }).click();
    await expect(dialog.getByRole('heading', { name: 'Linked accounts', exact: true })).toBeVisible();
    await expect(dialog.getByText('Merge duplicate profiles', { exact: true })).toHaveCount(0);
    await page.getByRole('button', { name: 'Close dialog', exact: true }).click();
  } finally {
    await page.unroute('**/api/v1/people/duplicates?*', browse);
    await page.unroute('**/api/v1/people/review-profile-*/merge', merge);
    await page.unroute('**/api/v1/people/duplicates/*/keep-separate', separate);
    await page.setViewportSize(viewport);
    await page.reload();
  }
};
