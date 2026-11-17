const {
  chromium,
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");

(async () => {
  const browser = await chromium.launch({
    executablePath: process.env.LENSARR_CHROME_PATH || "/usr/bin/google-chrome",
    headless: true,
    args: ["--no-sandbox"],
  });
  try {
    const context = await browser.newContext({
      viewport: { width: 1440, height: 1000 },
    });
    const page = await context.newPage();
    const origin = process.env.LENSARR_TEST_URL;
    const errors = [];
    page.on("pageerror", (error) => errors.push(error.message));
    const session = await (
      await context.request.get(`${origin}/api/v1/auth/session`)
    ).json();
    const login = await context.request.post(`${origin}/api/v1/auth/login`, {
      headers: { "X-CSRF-TOKEN": session.csrf },
      data: {
        username: "access-browser",
        password: "synthetic-history-password",
      },
    });
    expect(login.status()).toBe(200);
    const start = Date.now();
    await page.goto(`${origin}/#people`);
    const card = page.locator("person-card").filter({ hasText: "Person" });
    await expect(card).toHaveCount(1);
    const navigationMs = Date.now() - start;
    expect(navigationMs).toBeLessThan(1000);
    const repeatStart = Date.now();
    await page.reload();
    await expect(card).toHaveCount(1);
    const repeatNavigationMs = Date.now() - repeatStart;
    expect(repeatNavigationMs).toBeLessThan(1000);
    const timings = [];
    for (const value of ["jellyfin", ""]) {
      await page.evaluate(() => performance.clearResourceTimings());
      const begin = Date.now();
      const response = page.waitForResponse((response) =>
        new URL(response.url()).pathname.endsWith("/people/browse"),
      );
      await page
        .getByLabel("Filter people by platform", { exact: true })
        .selectOption(value);
      await response;
      await expect(card).toHaveCount(1);
      await page.evaluate(
        () =>
          new Promise((resolve) =>
            requestAnimationFrame(() => requestAnimationFrame(resolve)),
          ),
      );
      const elapsed = Date.now() - begin;
      expect(elapsed).toBeLessThan(1000);
      const resources = await page.evaluate(() =>
        performance
          .getEntriesByType("resource")
          .filter((entry) => entry.name.includes("/api/"))
          .map((entry) => ({
            path: new URL(entry.name).pathname,
            duration: entry.duration,
            responseMs: entry.responseEnd - entry.responseStart,
            bytes: entry.encodedBodySize,
            end: entry.responseEnd,
          })),
      );
      const renderTailMs = await page.evaluate(
        (end) => performance.now() - end,
        Math.max(...resources.map((resource) => resource.end)),
      );
      timings.push({ value, elapsed, resources, renderTailMs });
    }
    const open = async () => {
      await card
        .getByRole("button", { name: "Manage profile", exact: true })
        .click();
      const dialog = page.getByRole("dialog");
      await expect(
        dialog
          .getByText("Automatic", { exact: true })
          .or(dialog.getByText("Manual", { exact: true })),
      ).toBeVisible();
      return dialog;
    };
    let dialog = await open();
    await expect(dialog.getByText(/Seerr \(Seerr\).*Does not provide library permissions/)).toBeVisible();
    await expect(dialog.getByText(/Tautulli \(Tautulli\).*Does not provide library permissions/)).toBeVisible();
    await expect(dialog.getByText('Library access is verified.', { exact: true })).toBeVisible();

    await expect(
      dialog.getByText("Home Plex (Plex)", { exact: true }),
    ).toBeVisible();
    await expect(
      dialog.getByText("Family Jellyfin (Jellyfin)", { exact: true }),
    ).toBeVisible();
    await expect(dialog.locator(".library-access-selected .tag")).toHaveCount(
      2,
    );
    await expect(
      dialog.getByLabel("Allowed library IDs", { exact: true }),
    ).toHaveCount(0);
    await dialog
      .getByRole("button", { name: "Edit library selection", exact: true })
      .click();
    const search = dialog.getByLabel("Search libraries", { exact: true });
    await search.fill("Movies");
    await expect(search).toBeFocused();
    await expect(
      dialog.locator("#library-options input[type=checkbox]"),
    ).toHaveCount(3);
    expect(
      await search.evaluate(
        (element) => element.selectionStart === element.value.length,
      ),
    ).toBe(true);
    await search.press("ArrowDown");
    const first = dialog
      .locator("#library-options input[type=checkbox]:not(:disabled)")
      .first();
    await expect(first).toBeFocused();
    const beforeEnter = await first.isChecked();
    await first.press("Enter");
    expect(await first.isChecked()).toBe(beforeEnter);
    const plex = dialog
      .getByRole("group", { name: "Home Plex (Plex)", exact: true })
      .getByRole("checkbox");
    await expect(plex).toBeChecked();
    await plex.focus();
    await plex.press("Space");
    await expect(plex).not.toBeChecked();
    await plex.press("Escape");
    await expect(search).toBeFocused();
    await expect(dialog.locator("#library-options")).toHaveCount(0);
    await dialog
      .getByRole("button", { name: "Save profile", exact: true })
      .click();
    await expect(dialog).toHaveCount(0);
    let access = await (
      await context.request.get(`${origin}/api/v1/people/person/library-access`)
    ).json();
    expect(access.mode).toBe("manual");
    expect(access.libraryIds).toHaveLength(1);
    dialog = await open();
    await dialog
      .getByRole("button", { name: "Clear selection", exact: true })
      .click();
    await dialog
      .getByRole("button", { name: "Save profile", exact: true })
      .click();
    await expect(dialog).toHaveCount(0);
    access = await (
      await context.request.get(`${origin}/api/v1/people/person/library-access`)
    ).json();
    expect(access.mode).toBe("manual");
    expect(access.libraryIds).toHaveLength(0);
    dialog = await open();
    await dialog
      .getByRole("button", { name: "Use synced access", exact: true })
      .click();
    await dialog
      .getByRole("button", { name: "Save profile", exact: true })
      .click();
    await expect(dialog).toHaveCount(0);
    access = await (
      await context.request.get(`${origin}/api/v1/people/person/library-access`)
    ).json();
    expect(access.mode).toBe("automatic");
    expect(access.libraryIds).toHaveLength(2);
    dialog = await open();
    await dialog
      .getByRole("button", { name: "Edit library selection", exact: true })
      .click();
    const conflictSearch = dialog.getByLabel("Search libraries", {
      exact: true,
    });
    await conflictSearch.fill("Movies");
    const conflictPlex = dialog
      .getByRole("group", { name: "Home Plex (Plex)", exact: true })
      .getByRole("checkbox");
    await expect(conflictPlex).toBeChecked();
    await conflictPlex.uncheck();
    const currentSession = await (
      await context.request.get(`${origin}/api/v1/auth/session`)
    ).json();
    const changed = await context.request.patch(
      `${origin}/api/v1/people/bulk`,
      {
        headers: { "X-CSRF-TOKEN": currentSession.csrf },
        data: { ids: ["person"], accessAction: null, reportEnabled: false },
      },
    );
    expect(changed.status()).toBe(200);
    await dialog
      .getByRole("button", { name: "Save profile", exact: true })
      .click();
    await expect(dialog.getByRole("alert")).toBeVisible();
    await expect(conflictPlex).not.toBeChecked();
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    const mobileTimings = [];
    for (const width of [320, 390]) {
      await page.setViewportSize({ width, height: 844 });
      const mobileNavigationStart = Date.now();
      await page.reload();
      await expect(card).toHaveCount(1);
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      const reloadMs = Date.now() - mobileNavigationStart;
      expect(reloadMs).toBeLessThan(1000);
      await page.evaluate(
        (theme) => {
          document.documentElement.dataset.theme = theme;
        },
        width === 320 ? "dark" : "light",
      );
      dialog = await open();
      await dialog
        .getByRole("button", { name: "Edit library selection", exact: true })
        .click();
      const mobileSearch = dialog.getByLabel("Search libraries", {
        exact: true,
      });
      const filterStart = Date.now();
      const libraryResponse = page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/people/libraries') && new URL(response.url()).searchParams.get('search') === 'Movies');
      await mobileSearch.fill("Movies");
      await libraryResponse;
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
      const filterMs = Date.now() - filterStart;
      expect(filterMs).toBeLessThan(1000);
      mobileTimings.push({ width, reloadMs, filterMs, conditions: 'warm authenticated mobile reload; filtered picker response and paint awaited' });
      await expect(mobileSearch).toBeFocused();
      await expect(
        dialog.getByRole("group", { name: "Home Plex (Plex)", exact: true }),
      ).toBeVisible();
      expect(
        await mobileSearch.evaluate(
          (element) => element.selectionStart === element.value.length,
        ),
      ).toBe(true);
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= innerWidth,
        ),
      ).toBe(true);
      await dialog
        .getByRole("button", { name: "Close dialog", exact: true })
        .click();
      await expect(dialog).toHaveCount(0);
    }
    await page.setViewportSize({ width: 1440, height: 1000 });
    await card.getByRole("checkbox").check();
    await page.getByRole("button", { name: /Edit selected/ }).click();
    dialog = page.getByRole("dialog");
    await dialog
      .getByLabel("Library access", { exact: true })
      .selectOption("noLibraries");
    await dialog
      .getByRole("button", { name: "Apply changes", exact: true })
      .click();
    await expect(dialog).toHaveCount(0);
    access = await (
      await context.request.get(`${origin}/api/v1/people/person/library-access`)
    ).json();
    expect(access.mode).toBe("manual");
    expect(access.libraryIds).toHaveLength(0);
    await card.getByRole("checkbox").check();
    await page.getByRole("button", { name: /Edit selected/ }).click();
    dialog = page.getByRole("dialog");
    await dialog
      .getByLabel("Library access", { exact: true })
      .selectOption("useSyncedAccess");
    await dialog
      .getByLabel("Include this person in removal notices", { exact: true })
      .selectOption("true");
    await dialog
      .getByRole("button", { name: "Apply changes", exact: true })
      .click();
    await expect(dialog).toHaveCount(0);
    access = await (
      await context.request.get(`${origin}/api/v1/people/person/library-access`)
    ).json();
    expect(access.mode).toBe("automatic");
    expect(access.libraryIds).toHaveLength(2);
    const people = await (
      await context.request.get(`${origin}/api/v1/people?pageSize=24`)
    ).json();
    expect(
      people.items.find((person) => person.id === "person").reportEnabled,
    ).toBe(true);
    const mixed = page
      .locator("person-card")
      .filter({ hasText: "Unknown Viewer" });
    await mixed
      .getByRole("button", { name: "Manage profile", exact: true })
      .click();
    dialog = page.getByRole("dialog");
    await expect(dialog.getByText(/Home Plex.*unknown/i)).toBeVisible();
    await expect(dialog.getByText(/The connection sync succeeded; account permission verification is a separate result/)).toBeVisible();
    await expect(dialog.getByText(/Plex returned conflicting policy views.*Policy fields: allLibraries/)).toBeVisible();
    for (const width of [320, 390]) {
      await page.setViewportSize({ width, height: 844 });
      await expect(dialog.getByText(/Plex returned conflicting policy views.*Policy fields: allLibraries/)).toBeVisible();
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    }
    await page.setViewportSize({ width: 1440, height: 1000 });

    await expect(dialog.getByText("Verified access is retained. Some media-server permissions still need verification.", { exact: true })).toBeVisible();
    await expect(
      dialog.getByText("Family Jellyfin (Jellyfin)", { exact: true }),
    ).toBeVisible();
    await expect(dialog.locator(".library-access-selected .tag")).toHaveCount(
      1,
    );
    await dialog
      .getByRole("button", { name: "Edit library selection", exact: true })
      .click();
    await expect(dialog.getByLabel(/Restricted Movies/)).toBeDisabled();
    await expect(
      dialog.getByText("No libraries", { exact: true }),
    ).toBeVisible();
    await page.keyboard.press("Escape");

    let failAccess = true;
    await page.route('**/api/v1/people/person/library-access', async route => {
      if (failAccess) await route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ error: 'Synthetic permission read unavailable.', traceId: 'synthetic-access-error' }) });
      else await route.continue();
    });
    await card.getByRole('button', { name: 'Manage profile', exact: true }).click();
    dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('alert')).toContainText('Synthetic permission read unavailable');
    await expect(dialog.getByRole('button', { name: 'Save profile', exact: true })).toBeEnabled();
    await dialog.getByLabel('Display name', { exact: true }).fill('Edited while unavailable');
    failAccess = false;
    await dialog.getByRole('button', { name: 'Retry library access', exact: true }).click();
    await expect(dialog.getByRole('alert')).toHaveCount(0);
    await expect(dialog.getByLabel('Display name', { exact: true })).toHaveValue('Edited while unavailable');
    await page.keyboard.press('Escape');
    failAccess = true;
    await card.getByRole('button', { name: 'Manage profile', exact: true }).click();
    dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('alert')).toBeVisible();
    await dialog.getByLabel('Display name', { exact: true }).fill('Independent profile edit');
    await dialog.getByLabel('Include this person in removal notices', { exact: true }).uncheck();
    const profileRequest = page.waitForRequest(request => request.method() === 'PUT' && new URL(request.url()).pathname.endsWith('/people/person'));
    await dialog.getByRole('button', { name: 'Save profile', exact: true }).click();
    const savedPayload = (await profileRequest).postDataJSON();
    expect(savedPayload.libraryAccess).toBeUndefined();
    expect(savedPayload.reportEnabled).toBe(false);
    await expect(dialog).toHaveCount(0);
    const retained = await (await context.request.get(`${origin}/api/v1/people/person/library-access`)).json();
    expect(retained.libraryIds).toHaveLength(2);
    expect(retained.mode).toBe('automatic');
    await page.unroute('**/api/v1/people/person/library-access');
    const reportStarted = Date.now();
    const reportPerformanceStart = await page.evaluate(() => performance.now());
    await page.goto(`${origin}/#reports`);
    const recipient = page.locator('.report-select').filter({ hasText: 'Unknown Viewer' });
    await expect(recipient).toContainText(/0 related items\s*·\s*1 other/);
    await recipient.click();
    await expect(page.getByText('Shared feature', { exact: true })).toBeVisible();
    await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    const reportPaintMs = Date.now() - reportStarted;
    const reportRequests = await page.evaluate(start => performance.getEntriesByType('resource').filter(entry => entry.startTime >= start && entry.name.includes('/api/v1/')).map(entry => ({ path: new URL(entry.name).pathname, duration: entry.duration, responseMs: entry.responseEnd - entry.responseStart, bytes: entry.encodedBodySize })), reportPerformanceStart);
    expect(reportPaintMs).toBeLessThan(1000);
    const unchangedPlans = await (await context.request.get(`${origin}/api/v1/cleanup/batches?pageSize=100`)).json();
    const unchangedPlan = unchangedPlans.items.find(plan => plan.id === 'shared-impact-plan');
    expect(unchangedPlan.status).toBe('notices');
    expect(unchangedPlan.targets[0].sourceItemIds).toEqual(['notice-plex']);
    expect(unchangedPlan.targets[0].libraryIds).toEqual(['plex:movies']);
    await page.getByRole('button', { name: 'Send notices', exact: true }).click();
    const confirmation = page.getByRole('dialog');
    await confirmation.getByLabel('Type SEND NOTICES to confirm', { exact: true }).fill('SEND NOTICES');
    await confirmation.getByRole('button', { name: 'Confirm', exact: true }).click();
    let reviewDialog = page.getByRole('dialog', { name: 'Review captured recipients', exact: true });
    await expect(reviewDialog).toBeVisible();
    await expect(reviewDialog).toContainText('Notice recipient');
    await expect(reviewDialog).toContainText('Access changed since preparation');
    await expect(reviewDialog).toContainText('No usable email');
    for (const width of [320, 390]) {
      await page.setViewportSize({ width, height: 844 });
      await expect(reviewDialog.getByRole('button', { name: 'Prepare new notice revision', exact: true })).toBeVisible();
      const overflow = await page.evaluate(() => [...document.querySelectorAll('*')].filter(element => element.getBoundingClientRect().right > innerWidth + 1).map(element => ({ tag: element.tagName, className: element.className, right: element.getBoundingClientRect().right })).slice(-8));
      if (overflow.length) console.log(JSON.stringify({ reviewOverflow: overflow }));
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    }
    await page.keyboard.press('Escape');
    await expect(reviewDialog).toHaveCount(0);
    const reviewTrigger = page.getByRole('button', { name: 'Review recipients', exact: true });
    await reviewTrigger.click();
    reviewDialog = page.getByRole('dialog', { name: 'Review captured recipients', exact: true });
    await reviewDialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(reviewTrigger).toBeFocused();
    const reviewStarted = Date.now();
    await reviewTrigger.click();
    await expect(reviewDialog.getByRole('button', { name: 'Prepare new notice revision', exact: true })).toBeVisible();
    const reviewPaintMs = Date.now() - reviewStarted;
    expect(reviewPaintMs).toBeLessThan(1000);
    const reviewRoute = '**/api/v1/reports/shared-impact-plan/recipient-review';
    await page.route(reviewRoute, route => route.request().method() === 'POST'
      ? route.fulfill({ status: 409, contentType: 'application/json', body: JSON.stringify({ error: 'The plan or recipient facts changed. Open Review recipients again; your plan was not changed.' }) })
      : route.continue());
    await reviewDialog.getByRole('button', { name: 'Prepare new notice revision', exact: true }).click();
    await expect(reviewDialog.getByRole('alert')).toContainText('recipient facts changed');
    await expect(reviewDialog).toContainText('Notice recipient');
    await expect(reviewDialog).toContainText('1 of 1 planned items currently authorized');
    await page.unroute(reviewRoute);
    await reviewDialog.getByRole('button', { name: 'Prepare new notice revision', exact: true }).click();
    await expect(reviewDialog).toHaveCount(0);
    const reviewedPlans = await (await context.request.get(`${origin}/api/v1/cleanup/batches?pageSize=100`)).json();
    const reviewedPlan = reviewedPlans.items.find(plan => plan.id === 'shared-impact-plan');
    expect(reviewedPlan.revision).toBe(unchangedPlan.revision + 1);
    expect(reviewedPlan.noticeRecipientIds).toEqual(unchangedPlan.noticeRecipientIds);
    expect(reviewedPlan.targets).toEqual(unchangedPlan.targets);
    expect(reviewedPlan.noticeDays).toBe(unchangedPlan.noticeDays);
    expect((await (await context.request.get(`${origin}/api/v1/reports/deliveries?pageSize=24`)).json()).items).toHaveLength(0);
    console.log(JSON.stringify({ recipientReviewPaintMs: reviewPaintMs, conditions: 'small synthetic Release Kestrel, 2 captured recipients, 1 frozen shared movie; no SMTP or providers' }));
    await page.getByRole('button', { name: 'Send notices', exact: true }).click();
    await confirmation.getByLabel('Type SEND NOTICES to confirm', { exact: true }).fill('SEND NOTICES');
    await confirmation.getByRole('button', { name: 'Confirm', exact: true }).click();
    const summary = page.getByRole('status', { name: 'Notice preparation summary', exact: true });
    await expect(summary).toContainText('1 notices queued for SMTP');
    await expect(summary).toContainText('1 recipients without a usable email excluded');
    const queued = await (await context.request.get(`${origin}/api/v1/reports/deliveries?pageSize=24`)).json();
    expect(queued.items.filter(delivery => delivery.status === 'queued')).toHaveLength(1);
    expect(queued.items.filter(delivery => delivery.status === 'excluded' && delivery.exclusionReason === 'missingEmail')).toHaveLength(1);
    const afterQueue = await (await context.request.get(`${origin}/api/v1/cleanup/batches?pageSize=100`)).json();
    const stillNotices = afterQueue.items.find(plan => plan.id === 'shared-impact-plan');
    expect(stillNotices.status).toBe('notices');
    expect(stillNotices.noticesCompletedAt).toBeNull();
    expect(stillNotices.noticeRecipientIds).toEqual(['mixed', 'notice-human']);
    await reviewTrigger.click();
    await expect(reviewDialog).toContainText('already has delivery or private-link history');
    await expect(reviewDialog.getByRole('button', { name: 'Prepare new notice revision', exact: true })).toHaveCount(0);
    await reviewDialog.getByRole('button', { name: 'Cancel', exact: true }).click();
    const audit = await (await context.request.get(`${origin}/api/v1/audit?pageSize=100`)).json();
    expect(audit.items.some(entry => entry.action === 'notice.recipient.excluded' && entry.detail.includes('missingEmail'))).toBe(true);
    for (const width of [320, 390]) {
      await page.setViewportSize({ width, height: 844 });
      await expect(summary).toBeVisible();
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
    }
    const dismissMutations = [];
    const recordMutation = request => {
      if (['POST', 'PUT', 'PATCH', 'DELETE'].includes(request.method())) dismissMutations.push(new URL(request.url()).pathname);
    };
    page.on('request', recordMutation);
    await summary.getByRole('button', { name: 'Dismiss notice summary', exact: true }).click();
    await expect(summary).toHaveCount(0);
    expect(dismissMutations).toEqual([]);
    page.off('request', recordMutation);

    expect(errors).toEqual([]);
    console.log(
      JSON.stringify({
        navigationMs,
        repeatNavigationMs,
        timings,
        mobileTimings,
        reportPaintMs,
        reportRequests,
        serverSerialization: "not separately exposed in this fixture",
        conditions:
          "Release Kestrel, small synthetic catalog, normal Identity, no debugger",
      }),
    );
    console.log(
      "Real API access union, manual selection, deny, synced reset, bulk and mobile checks passed.",
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
