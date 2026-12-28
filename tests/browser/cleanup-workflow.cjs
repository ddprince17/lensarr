const path = require('node:path');
const { expect } = require('../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test');

// UI fixtures exercise controls and request contracts; controlled-clock/provider tests own effects.
module.exports = async function verifyCleanupWorkflow(page, artifactPath) {
  const viewport = page.viewportSize();
  const now = new Date().toISOString();
  const later = days => new Date(Date.parse(now) + days * 86400000).toISOString();
  const action = (kind, name, provider) => ({ kind, connectionId: provider, connectionName: name, provider,
    sourceItemId: 'fixture-source', status: 'pending', attemptedAt: null, result: null });
  const target = title => ({ itemKey: title, title, estimatedBytes: 1024 ** 3, reason: 'Inactive title', status: 'pending', result: null, actions: [] });
  const batch = (id, name, status) => ({ id, name, status, revision: 1, createdAt: now, createdBy: 'admin', policy: {},
    targets: [target('Quiet whole TV series'), target('Preserved movie')], noticeDays: 7, requireNotices: true,
    noticesStartedAt: status === 'draft' ? null : now, noticesStartedBy: 'admin', noticesCompletedAt: null,
    deleteAfter: null, readyAt: status === 'ready' ? now : null, noticeRecipientIds: ['one', 'two'],
    readyEmail: '', notifyByEmail: false, readyEmailStatus: null, readyEmailError: null,
    noticeAccepted: 0, noticePending: 0, noticeFailed: 0, noticeUncertain: 0,
    executionConfirmedAt: null, executionConfirmedBy: null, cancellationRequestedAt: null, cancelledBy: null,
    finishedAt: null, workflowMessage: null });
  const plans = [batch('ui-draft', 'Draft workflow fixture', 'draft'), batch('ui-ready', 'Ready workflow fixture', 'ready'),
    batch('ui-cancelled', 'Cancelled workflow fixture', 'cancelled')];
  plans[1].noticesCompletedAt = now; plans[1].deleteAfter = now;
  plans[2].cancellationRequestedAt = now; plans[2].cancelledBy = 'admin';
  const terminal = plan => ['cancelled', 'completed'].includes(plan.status);
  const counts = () => ({ active: plans.filter(plan => !terminal(plan)).length, history: plans.filter(terminal).length,
    ready: plans.filter(plan => plan.status === 'ready').length, cancelled: plans.filter(plan => plan.status === 'cancelled').length,
    completed: plans.filter(plan => plan.status === 'completed').length,
    uncertain: plans.filter(plan => terminal(plan) && plan.targets.some(target => target.status === 'uncertain')).length, pendingKeepRequests: 0 });
  const patterns = { plans: '**/api/v1/cleanup/batches**', summary: '**/api/v1/cleanup/summary', status: '**/api/v1/status' };
  const submitted = [];
  const fulfill = (route, json, status = 200) => route.fulfill({ status, json });
  const plansHandler = async route => {
    const request = route.request(), url = new URL(request.url()), pieces = url.pathname.split('/');
    const id = pieces[5], command = pieces[6];
    if (!id) {
      const scope = url.searchParams.get('activity') || 'all';
      const search = (url.searchParams.get('search') || '').toLowerCase();
      let matching = plans.filter(plan => (scope === 'all' || scope === 'active' && !terminal(plan) || scope === 'history' && terminal(plan) ||
        scope === 'issues' && terminal(plan) && plan.targets.some(target => target.status === 'uncertain') || scope === plan.status) && plan.name.toLowerCase().includes(search));
      return fulfill(route, { items: matching, hasMore: false, nextCursor: null, pageSize: Number(url.searchParams.get('pageSize') || 24) });
    }
    const plan = plans.find(plan => plan.id === id);
    expect(plan, 'Only workflow fixture plans may be mutated').toBeTruthy();
    if (command === 'targets') {
      expect(url.searchParams.get('revision')).toBe('1');
      return fulfill(route, { items: plan.targets, hasMore: false, nextCursor: null, pageSize: 24 });
    }
    if (command === 'review' && request.method() === 'GET') {
      expect(url.searchParams.get('revision')).toBe('1');
      expect(url.searchParams.get('generation')).toBe('1');
      const page = { batchRevision: 1, generation: 1, stale: false, hasMore: false, nextCursor: null, pageSize: 25, totalCount: 2, eligibleCount: 1 };
      if (pieces[9] === 'actions') {
        return fulfill(route, { ...page, items: [action('unmonitor', 'Sonarr fixture', 'sonarr'), action('delete', 'Plex fixture', 'plex')] });
      }
      return fulfill(route, { ...page, items: [
        { position: 0, itemKey: 'Quiet whole TV series', title: 'Quiet whole TV series', kind: 'series', fileCount: 8, estimatedBytes: 1024 ** 3,
          eligible: true, reasons: [], actions: [], actionCount: 2, episodeCount: 0 },
        { position: 1, itemKey: 'Preserved movie', title: 'Preserved movie', kind: 'movie', fileCount: 1, estimatedBytes: 1024 ** 3,
          eligible: false, reasons: ['Protected by a preservation rule'], actions: [], actionCount: 0, episodeCount: 0 },
      ] });
    }
    const body = request.postDataJSON();
    submitted.push({ id, command, body });
    if (command === 'prepare-notices') {
      expect(body).toEqual({ expectedRevision: 1, noticeDays: 3, readyEmail: '', requireNotices: true, notifyByEmail: false });
      plan.status = 'notices'; plan.noticeDays = body.noticeDays; plan.noticesStartedAt = now;
    } else if (command === 'notices') {
      expect(body.confirmation).toBe('NOTICES SENT');
      plan.status = 'waiting'; plan.noticesCompletedAt = now; plan.deleteAfter = later(plan.noticeDays);
    } else if (command === 'review') {
      expect(body.expectedRevision).toBe(1);
      return fulfill(route, { reviewId: 'ui-exact-review', batchId: id, checkedAt: now, expiresAt: later(1), batchRevision: 1,
        requestedGeneration: 1, completedGeneration: 1, status: 'current', stale: false, canConfirm: true, totalCount: 2, eligibleCount: 1 }, 202);
    } else if (command === 'execute') {
      expect(body).toEqual({ confirmation: 'DELETE MEDIA', reviewId: 'ui-exact-review' });
      plan.status = 'queued'; plan.executionConfirmedAt = now; plan.executionConfirmedBy = 'admin';
    } else if (command === 'cancel') {
      plan.cancellationRequestedAt = now; plan.cancelledBy = 'admin';
      if (plan.status !== 'executing') plan.status = 'cancelled';
    } else {
      throw new Error('Unexpected workflow fixture operation: ' + command);
    }
    return fulfill(route, plan);
  };
  const summaryHandler = route => fulfill(route, { counts: counts(), noticeDays: 7, requireNotices: true, smtpConfigured: false });
  const statusHandler = async route => {
    const response = await route.fetch();
    await route.fulfill({ response, json: { ...await response.json(), cleanupCounts: counts() } });
  };
  await page.route(patterns.plans, plansHandler);
  await page.route(patterns.summary, summaryHandler);
  await page.route(patterns.status, statusHandler);
  const openActive = async () => {
    await page.getByRole('button', { name: /^Active plans/ }).click();
    await expect(page.getByRole('button', { name: /^Active plans/ })).toHaveAttribute('aria-pressed', 'true');
  };
  const card = name => page.locator('.cleanup-plan').filter({ has: page.getByRole('heading', { name, exact: true }) });
  const dialog = page.getByRole('dialog');
  try {
    await page.goto(new URL('/#cleanup', page.url()).href);
    await page.reload();
    await openActive();
    await expect(card('Cancelled workflow fixture')).toHaveCount(0);
    const draft = card('Draft workflow fixture');
    const prepare = draft.getByRole('button', { name: 'Prepare notices', exact: true });
    await prepare.focus(); await prepare.press('Enter');
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
    await page.keyboard.press('Shift+Tab');
    await expect(dialog.getByRole('button', { name: 'Prepare notices', exact: true })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
    await expect(dialog.getByLabel('Wait after notices (days)', { exact: true })).toHaveValue('7');
    await expect(dialog.getByLabel('Email when this plan is ready for review', { exact: true })).toBeDisabled();
    await expect(dialog.getByText('Email reminders are unavailable', { exact: false })).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'prepare-notices-desktop.png'), fullPage: true });
    await dialog.getByLabel('Wait after notices (days)', { exact: true }).fill('0');
    await expect(dialog).toContainText('No additional wait.');
    await page.setViewportSize({ width: 390, height: 844 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await page.screenshot({ path: path.join(artifactPath, 'prepare-notices-mobile.png') });
    await dialog.getByRole('button', { name: 'Prepare notices', exact: true }).scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(artifactPath, 'prepare-notices-mobile-bottom.png') });
    await page.keyboard.press('Escape'); await expect(prepare).toBeFocused();
    await page.setViewportSize(viewport);
    await prepare.click();
    await dialog.getByLabel('Wait after notices (days)', { exact: true }).fill('3');
    await dialog.getByRole('button', { name: 'Prepare notices', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    await expect(draft).toContainText('Waiting period has not started');
    await expect(draft.getByRole('button', { name: 'Review and export notices', exact: true })).toBeVisible();
    await draft.getByRole('button', { name: 'Confirm external notices', exact: true }).click();
    await dialog.getByLabel('Type NOTICES SENT to confirm', { exact: true }).fill('NOTICES SENT');
    await dialog.getByRole('button', { name: 'Confirm', exact: true }).click();
    await expect(draft).toContainText('3-day waiting period');
    await expect(draft.getByRole('button', { name: 'Review deletion', exact: true })).toHaveCount(0);
    const cancel = draft.getByRole('button', { name: 'Cancel plan', exact: true });
    await cancel.click(); await expect(dialog).toBeVisible(); await page.keyboard.press('Escape'); await expect(dialog).not.toBeVisible(); await expect(cancel).toBeFocused();
    expect(plans[0].status).toBe('waiting');
    await cancel.click();
    await dialog.getByRole('button', { name: 'Cancel plan', exact: true }).click();
    await expect(draft).toHaveCount(0);
    const ready = card('Ready workflow fixture');
    const reviewButton = ready.getByRole('button', { name: 'Review deletion', exact: true });
    await reviewButton.focus(); await reviewButton.press('Enter');
    await expect(dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true })).toBeVisible();
    await expect(dialog).toContainText('Demo mode simulates cleanup');
    await dialog.getByRole('button', { name: 'Review details for Quiet whole TV series', exact: true }).click();
    await expect(dialog).toContainText('Sonarr fixture'); await expect(dialog).toContainText('Plex fixture');
    await expect(dialog).toContainText('Whole TV series'); await expect(dialog).toContainText('Protected by a preservation rule');
    await expect(dialog.getByRole('button', { name: 'Simulate reviewed cleanup', exact: true })).toBeDisabled();
    await dialog.getByRole('button', { name: 'Close dialog', exact: true }).focus();
    await page.keyboard.press('Shift+Tab');
    await expect(dialog.getByRole('button', { name: 'Refresh checks', exact: true })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(dialog.getByRole('button', { name: 'Close dialog', exact: true })).toBeFocused();
    await page.keyboard.press('Escape'); await expect(reviewButton).toBeFocused();
    await reviewButton.click();
    await dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true }).fill('DELETE MEDIA');
    await dialog.getByRole('button', { name: 'Refresh checks', exact: true }).click();
    await expect(dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true })).toHaveValue('');
    await expect(page.locator('.toast')).not.toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'operations-review-desktop.png'), fullPage: true });
    await page.setViewportSize({ width: 390, height: 844 });
    await dialog.getByRole('button', { name: 'Back to plan', exact: true }).scrollIntoViewIfNeeded();
    await page.screenshot({ path: path.join(artifactPath, 'final-review-mobile-bottom.png') });
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    await dialog.getByLabel('Type DELETE MEDIA to confirm', { exact: true }).fill('DELETE MEDIA');
    await dialog.getByRole('button', { name: 'Simulate reviewed cleanup', exact: true }).click();
    await expect(dialog).not.toBeVisible();
    await expect(ready).toContainText('Queued after your final confirmation');
    expect(submitted.filter(item => item.command === 'execute')).toHaveLength(1);
    plans[1].status = 'executing';
    plans[1].targets[0].status = 'uncertain';
    plans[1].targets[0].actions = [
      { ...action('unmonitor', 'Sonarr fixture', 'sonarr'), status: 'succeeded', attemptedAt: now, result: 'Provider confirmed monitoring is off.' },
      { ...action('delete', 'Plex fixture', 'plex'), status: 'uncertain', attemptedAt: now, result: 'Provider operation is in progress.' },
    ];
    await page.reload(); await openActive();
    await ready.getByRole('button', { name: 'Stop remaining work', exact: true }).click();
    await expect(dialog).toContainText('An operation already started may finish');
    await dialog.getByRole('button', { name: 'Stop remaining work', exact: true }).click();
    await expect(ready).toContainText('Stopping after the current operation');
    await expect(ready.getByRole('button', { name: 'Stop remaining work', exact: true })).toBeDisabled();
    await ready.locator('summary').click();
    await expect(ready).toContainText('In progress');
    await page.screenshot({ path: path.join(artifactPath, 'cancellation-requested-mobile.png'), fullPage: true });
    plans[1].status = 'cancelled';
    plans[1].targets[0].status = 'uncertain';
    plans[1].targets[0].result = 'Monitoring was changed; file deletion needs independent verification.';
    plans[1].targets[0].actions = [
      { ...action('unmonitor', 'Sonarr fixture', 'sonarr'), status: 'succeeded', attemptedAt: now, result: 'Provider confirmed monitoring is off.' },
      { ...action('delete', 'Plex fixture', 'plex'), status: 'uncertain', attemptedAt: now, result: 'Deletion acceptance was not confirmed. Verify files before any new plan.' },
    ];
    await page.reload();
    const requests = page.getByRole('button', { name: /^Keep requests/ });
    await requests.focus();
    expect(await requests.evaluate(element => { const box = element.getBoundingClientRect(); return box.left >= 0 && box.right <= innerWidth; })).toBe(true);
    await page.getByRole('button', { name: /^History/ }).click();
    await expect(page.getByRole('button', { name: /^History/ })).toHaveAttribute('aria-pressed', 'true');
    await page.getByRole('combobox', { name: 'Filter cleanup history', exact: true }).selectOption('issues');
    await expect(page.locator('.cleanup-plan')).toHaveCount(1);
    await expect(page.getByText('1 plan on this page', { exact: true })).toBeVisible();
    await ready.locator('summary').click();
    await expect(ready).toContainText('Provider confirmed monitoring is off');
    await expect(ready).toContainText('Deletion acceptance was not confirmed');
    await expect(ready.getByRole('button', { name: 'Verified applied', exact: true })).toBeVisible();
    await page.screenshot({ path: path.join(artifactPath, 'independent-outcomes-mobile.png'), fullPage: true });
    await page.setViewportSize(viewport);
    await page.screenshot({ path: path.join(artifactPath, 'independent-outcomes-desktop.png'), fullPage: true });
    const search = page.getByRole('searchbox', { name: 'Search cleanup history', exact: true });
    await search.fill('no fixture matches');
    await expect(page.getByText('No plans match this search', { exact: true })).toBeVisible();
    await search.clear();
    await expect(page.getByRole('button', { name: /^History/ })).toContainText('3');
    console.log('Cleanup UI fixtures passed: staged consent, custom wait, exports, final action scope, focus trap/return, Escape, typed execution, in-flight stop, history filters and mobile section visibility.');
  } finally {
    await page.unroute(patterns.plans, plansHandler);
    await page.unroute(patterns.summary, summaryHandler);
    await page.unroute(patterns.status, statusHandler);
    await page.setViewportSize(viewport);
    await page.reload();
  }
};
