const fs = require("node:fs");
const path = require("node:path");
const {
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");

// Uses isolated demo data. Neither the destructive CTA nor real provider APIs are invoked.
module.exports = async function verifyTvScopes(
  page,
  artifactPath,
  options = {},
) {
  fs.mkdirSync(artifactPath, { recursive: true });
  const viewport = page.viewportSize(),
    origin = new URL(page.url()).origin,
    url = origin;
  expect(
    (await (await page.request.get(origin + "/api/v1/auth/session")).json())
      .demo,
  ).toBe(true);
  const library = await (
    await page.request.get(origin + "/api/v1/library?kind=series&pageSize=96")
  ).json();
  const root = options.rootName
    ? library.items.find((item) => item.title === options.rootName)
    : library.items.find(
        (item) => !item.protectedItem && item.recordedPlays > 0,
      );
  expect(root).toBeTruthy();
  const requests = [];
  const observe = (request) => {
    const address = new URL(request.url());
    if (address.origin === origin && address.pathname.startsWith("/api/v1/"))
      requests.push({
        path: address.pathname,
        query: address.searchParams,
        method: request.method(),
      });
  };
  page.on("request", observe);
  const certificates = () =>
    requests.filter((request) =>
      /\/scopes\/[^/]+\/preview$|\/cleanup\/selections\/preview$/.test(
        request.path,
      ),
    ).length;
  const selectedKeys = () =>
    page.evaluate(() => [
      ...document.querySelector("lensarr-app").cleanup.state.selected,
    ]);
  const selectLocally = async (action) => {
    await page.waitForLoadState("networkidle");
    const beforeClick = requests.length;
    await action();
    await page.evaluate(
      () =>
        new Promise((resolve) =>
          requestAnimationFrame(() => requestAnimationFrame(resolve)),
        ),
    );
    expect(requests.slice(beforeClick)).toEqual([]);
  };
  const take = async (name, target) => {
    if (target) await target.scrollIntoViewIfNeeded();
    await expect(page.locator(".toast")).not.toBeVisible();
    await page.screenshot({
      path: path.join(artifactPath, name + ".png"),
      fullPage: !name.includes("mobile"),
    });
  };
  const waitDiscovery = (view, search, titleKey) =>
    page.waitForResponse((response) => {
      const address = new URL(response.url());
      return (
        address.pathname.endsWith("/tv/discover/preview") &&
        address.searchParams.get("view") === view &&
        (search === undefined ||
          address.searchParams.get("search") === search) &&
        (titleKey === undefined ||
          address.searchParams.get("titleKey") === titleKey)
      );
    });
  await page
    .getByRole("checkbox", { name: "Include never-played titles", exact: true })
    .check();
  await page
    .getByRole("button", { name: "Refresh preview", exact: true })
    .click();
  const candidates = page.getByRole("region", {
    name: "Cleanup candidates",
    exact: true,
  });
  const view = candidates.getByRole("combobox", {
    name: "Cleanup view",
    exact: true,
  });
  const search = candidates.getByRole("searchbox", {
    name: "Search cleanup titles",
    exact: true,
  });
  const rootResponse = waitDiscovery("grouped", root.title);
  await search.fill(root.title);
  const rootPage = await (await rootResponse).json();
  const rootHit = rootPage.items.find((item) => item.key === root.key);
  expect(rootHit).toBeTruthy();
  const rootRow = candidates.locator(`[data-scope="${root.key}"]`).first();
  const expand = rootRow.getByRole("button", {
    name: "Expand seasons in " + root.title,
    exact: true,
  });
  await expect(expand).toBeVisible();
  await page.evaluate(() => {
    const app = document.querySelector("lensarr-app");
    clearTimeout(app.toastTimer);
    clearInterval(app.timer);
    app.toast = "";
  });
  const before = certificates(),
    childResponse = waitDiscovery("seasons", undefined, root.key);
  await expand.focus();
  await page.keyboard.press("Enter");
  const seasons = await (await childResponse).json();
  expect(seasons.pageSize).toBe(12);
  const season = seasons.items.find((row) => row.seasonNumber === 1);
  expect(season).toBeTruthy();
  const seasonRow = candidates.locator(`[data-scope="${season.key}"]`).first();
  await expect(seasonRow).toBeVisible();
  expect(certificates()).toBe(before);
  const episodesResponse = waitDiscovery("episodes", undefined, root.key);
  await seasonRow
    .getByRole("button", { name: "Expand " + season.title, exact: true })
    .click();
  const episodes = await (await episodesResponse).json();
  const episode = episodes.items[0];
  expect(episode).toBeTruthy();
  const episodeRow = candidates
    .locator(`[data-scope="${episode.key}"]`)
    .first();
  await expect(episodeRow).toBeVisible();
  expect(certificates()).toBe(before);
  await expect(candidates.getByRole("searchbox")).toHaveCount(1);
  await expect(
    candidates.getByRole("button", { name: /Filter (seasons|episodes)/ }),
  ).toHaveCount(0);
  // Checkbox rail precedes the disclosure at every depth, and leaves retain the same disclosure slot.
  const rails = await Promise.all(
    [rootRow, seasonRow, episodeRow].map((row) =>
      row.locator(":scope > .tv-browser-row").evaluate((element) => {
        const checkbox = element.querySelector(":scope > input"),
          disclosure = element.querySelector(
            ":scope > .tv-disclosure, :scope > .tv-disclosure-space",
          );
        return {
          check: checkbox.getBoundingClientRect().left,
          disclosure: disclosure.getBoundingClientRect().left,
        };
      }),
    ),
  );
  expect(
    Math.max(...rails.map((row) => row.check)) -
      Math.min(...rails.map((row) => row.check)),
  ).toBeLessThan(1);
  expect(rails.every((row) => row.check < row.disclosure)).toBe(true);
  const whole = rootRow.locator(":scope > .tv-browser-row > input");
  if (await whole.isEnabled()) {
    // Library summary DTOs do not calculate TV membership. Compare the exact prepared
    // scope with the complete revision-matched server inventory before interaction.
    const frozen = rootHit.preparedSelection;
    expect(frozen.complete && frozen.eligible).toBe(true);
    const inventoryKeys = [];
    let inventoryCursor = null;
    do {
      const query = new URLSearchParams({
        view: "episodes",
        titleKey: root.key,
        pageSize: "96",
      });
      if (inventoryCursor) query.set("cursor", inventoryCursor);
      const response = await page.request.get(
        origin + "/api/v1/tv/discover?" + query,
      );
      expect(response.ok()).toBe(true);
      const inventory = await response.json();
      expect(inventory.revision).toBe(rootPage.revision);
      expect(inventory.totalCount).toBe(rootHit.episodeCount);
      inventoryKeys.push(...inventory.items.map((item) => item.key));
      inventoryCursor = inventory.nextCursor;
    } while (inventoryCursor);
    expect(new Set(inventoryKeys).size).toBe(inventoryKeys.length);
    expect(frozen.episodeCount).toBe(inventoryKeys.length);
    expect([...frozen.episodeKeys].sort()).toEqual([...inventoryKeys].sort());
    expect(frozen.episodeKeys).toContain(episode.key);
    await whole.scrollIntoViewIfNeeded();
    await selectLocally(() => whole.click());
    await expect(whole).toBeChecked();
    expect(await selectedKeys()).toEqual([root.key]);
    await expect(
      candidates.locator(".cleanup-selection-summary"),
    ).toContainText(frozen.episodeCount + " episodes selected");
    await expect(
      episodeRow.locator(":scope > .tv-browser-row > input"),
    ).toBeChecked();
    await episodeRow
      .locator(":scope > .tv-browser-row > input")
      .scrollIntoViewIfNeeded();
    await selectLocally(() =>
      episodeRow.locator(":scope > .tv-browser-row > input").uncheck(),
    );
    const remaining = inventoryKeys.filter((key) => key !== episode.key);
    if (remaining.every((key) => frozen.episodeFingerprints[key])) {
      expect([...(await selectedKeys())].sort()).toEqual([...remaining].sort());
      const proofs = await page.evaluate(() =>
        [...document.querySelector("lensarr-app").cleanup.tvSelections].map(
          ([key, proof]) => [key, proof.fingerprint],
        ),
      );
      expect(Object.fromEntries(proofs)).toEqual(
        Object.fromEntries(
          remaining.map((key) => [key, frozen.episodeFingerprints[key]]),
        ),
      );
      await expect(
        candidates.locator(".cleanup-selection-summary"),
      ).toContainText(remaining.length + " episodes selected");
    } else {
      expect(await selectedKeys()).toEqual([root.key]);
      await expect(
        candidates.locator(".cleanup-selection-summary"),
      ).toContainText(frozen.episodeCount + " episodes selected");
      await expect(page.locator(".toast")).toContainText(
        "No selection was changed",
      );
    }
    console.log(
      JSON.stringify({
        frozenRootInventory: inventoryKeys.length,
        preparedCount: frozen.episodeCount,
        librarySummaryCount: root.episodeCount,
        exactNarrowingOrRollback: true,
        zeroClickApiRequests: true,
      }),
    );
    await candidates
      .getByRole("button", { name: "Clear selection", exact: true })
      .click();
  } else {
    // Large or unprovable parents remain navigable context for independently prepared children.
    await expect(whole).toBeDisabled();
  }
  expect(certificates()).toBe(before);
  const seasonCheck = seasonRow.locator(":scope > .tv-browser-row > input");
  await seasonCheck.focus();
  await selectLocally(() => page.keyboard.press("Space"));
  await expect(seasonCheck).toBeChecked();
  await expect(seasonCheck).toBeFocused();
  await expect(
    seasonRow.getByText("Checking season…", { exact: true }),
  ).toHaveCount(0);
  expect(certificates()).toBe(before);
  await episodeRow
    .locator(":scope > .tv-browser-row > input")
    .scrollIntoViewIfNeeded();
  await selectLocally(() =>
    episodeRow.locator(":scope > .tv-browser-row > input").uncheck(),
  );
  await expect
    .poll(() => seasonCheck.evaluate((element) => element.indeterminate))
    .toBe(true);
  const selected = await selectedKeys();
  expect(selected.length).toBe(season.episodeCount - 1);
  await expect(candidates.locator(".cleanup-selection-summary")).toContainText(
    selected.length + " episodes selected",
  );
  await take("discovery-grouped-desktop");
  for (const width of [390, 320]) {
    await page.setViewportSize({ width, height: 844 });
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    ).toBe(true);
    await take("discovery-grouped-mobile-" + width, seasonCheck);
  }
  await page.setViewportSize(viewport);
  if (episodes.hasMore) {
    const pager = seasonRow.getByRole("navigation", {
      name: "Episodes pages",
      exact: true,
    });
    await pager.getByRole("button", { name: "Next", exact: true }).click();
    await expect(pager).toContainText("Page 2");
    expect(await selectedKeys()).toEqual(selected);
    await pager.getByRole("button", { name: "Previous", exact: true }).click();
    await expect(episodeRow).toBeVisible();
  }
  for (const mode of ["seasons", "episodes"]) {
    await view.selectOption(mode);
    await expect(view).toHaveValue(mode);
    expect(await selectedKeys()).toEqual(selected);
    const title = candidates.locator(".tv-title-button").first();
    await expect(title).toContainText(root.title);
    await take("discovery-flat-" + mode + "-desktop");
    await page.setViewportSize({ width: 390, height: 844 });
    await take("discovery-flat-" + mode + "-mobile", candidates);
    await page.setViewportSize(viewport);
  }
  // Browse beyond 200 through real bounded flat cursors, without changing the finite selection.
  await search.clear();
  const flatPager = candidates.getByRole("navigation", {
    name: "Episodes pages",
    exact: true,
  });
  if (options.large)
    for (let index = 1; index < 10; index++) {
      await flatPager
        .getByRole("button", { name: "Next", exact: true })
        .click();
      await expect(flatPager).toContainText("Page " + (index + 1));
    }
  expect(await selectedKeys()).toEqual(selected);
  // A cursor invalidation is a scoped reload, never a silent selection replacement.
  const stale = async (route) =>
    new URL(route.request().url()).searchParams.has("cursor")
      ? route.fulfill({ status: 409, json: { error: "Library changed" } })
      : route.continue();
  await page.route("**/api/v1/tv/discover/preview?*", stale);
  await flatPager.getByRole("button", { name: "Next", exact: true }).click();
  await expect(candidates.getByRole("alert")).toContainText(
    "The library changed. Reload this list.",
  );
  await page.unroute("**/api/v1/tv/discover/preview?*", stale);
  await candidates
    .getByRole("button", { name: "Reload list", exact: true })
    .click();
  await expect(flatPager).toContainText("Page 1");
  expect(await selectedKeys()).toEqual(selected);
  // A held read must show pending status, then the actual empty result; a superseded read aborts.
  let releaseSearch, pendingStarted;
  const searchGate = new Promise((resolve) => {
    releaseSearch = resolve;
  });
  const searchStarted = new Promise((resolve) => {
    pendingStarted = resolve;
  });
  const holdSearch = async (route) => {
    if (
      new URL(route.request().url()).searchParams.get("search") !==
      "__pending_search__"
    )
      return route.continue();
    pendingStarted();
    await Promise.race([
      searchGate,
      new Promise((resolve) => setTimeout(resolve, 5000)),
    ]);
    await route.continue();
  };
  await page.route("**/api/v1/tv/discover/preview?*", holdSearch);
  const emptyResult = waitDiscovery("episodes", "__pending_search__");
  await search.fill("__pending_search__");
  await Promise.race([
    searchStarted,
    new Promise((_, reject) =>
      setTimeout(() => reject(new Error("Held search did not start")), 5000),
    ),
  ]);
  await expect(candidates.locator(".tv-browse-caption")).toContainText(
    "Searching…",
  );
  await expect(candidates.locator(".tv-browse-caption")).not.toContainText(
    "0 matches",
  );
  releaseSearch();
  expect((await (await emptyResult).json()).totalCount).toBe(0);
  await expect(candidates.locator(".tv-browse-caption")).toContainText(
    "0 matches",
  );
  await page.unroute("**/api/v1/tv/discover/preview?*", holdSearch);
  let releaseOld, oldStarted;
  const oldGate = new Promise((resolve) => {
      releaseOld = resolve;
    }),
    oldRequest = new Promise((resolve) => {
      oldStarted = resolve;
    });
  const obsolete = async (route) => {
    if (
      new URL(route.request().url()).searchParams.get("search") !==
      "__obsolete_search__"
    )
      return route.continue();
    oldStarted();
    await Promise.race([
      oldGate,
      new Promise((resolve) => setTimeout(resolve, 5000)),
    ]);
    if (!route.request().failure()) await route.continue();
  };
  await page.route("**/api/v1/tv/discover/preview?*", obsolete);
  await search.fill("__obsolete_search__");
  await Promise.race([
    oldRequest,
    new Promise((_, reject) =>
      setTimeout(
        () => reject(new Error("Obsolete search did not start")),
        5000,
      ),
    ),
  ]);
  const aborted = page.waitForEvent("requestfailed", {
    predicate: (request) =>
      new URL(request.url()).searchParams.get("search") ===
      "__obsolete_search__",
    timeout: 5000,
  });
  await search.fill(root.title);
  expect((await aborted).failure().errorText).toContain("ERR_ABORTED");
  releaseOld();
  await expect(candidates.locator(".tv-title-button").first()).toBeVisible();
  await expect(candidates.getByRole("alert")).toHaveCount(0);
  expect(await selectedKeys()).toEqual(selected);
  await page.unroute("**/api/v1/tv/discover/preview?*", obsolete);
  await view.selectOption("grouped");
  // Global search returns direct child paths in one request; no per-parent search/auto-expansion.
  const searchExamples = [
    `${root.title} season 1`,
    `season 1 ${root.title}`,
    "Season 1",
    `${root.title.split(" ")[0]} s1e3`,
  ];
  if (options.episodeSearch) searchExamples.push(options.episodeSearch);
  for (const term of searchExamples) {
    const requestCount = requests.length,
      response = waitDiscovery("grouped", term);
    await search.fill(term);
    const result = await (await response).json();
    expect(result.items.length).toBeGreaterThan(0);
    expect(result.items.every((row) => row.path.length <= 2)).toBe(true);
    await expect(candidates.locator("[data-scope]").first()).toBeVisible();
    const newReadRequests = requests
      .slice(requestCount)
      .filter((request) => request.path.startsWith("/api/v1/tv/"));
    expect(
      newReadRequests.filter((request) => request.path.includes("/discover"))
        .length,
    ).toBe(1);
    expect(
      newReadRequests.some((request) => request.query.has("titleKey")),
    ).toBe(false);
    expect(await selectedKeys()).toEqual(selected);
  }
  await take("discovery-search-path-desktop");
  await page.setViewportSize({ width: 390, height: 844 });
  await take("discovery-search-path-mobile", candidates);
  await page.setViewportSize(viewport);
  // Exact scoped overview has no browser tree, no eager evidence calls, and no child root actions.
  await view.selectOption("episodes");
  await search.fill(`${root.title} s1e1`);
  const detailButton = candidates.locator(".tv-title-button").first();
  await expect(detailButton).toBeVisible();
  const evidenceBefore = requests.filter((request) =>
    /\/(viewers|files|history|requesters)(\/|$)/.test(request.path),
  ).length;
  const overviewResponse = page.waitForResponse(
    (response) =>
      response.url().includes("/scopes/") &&
      response.url().includes("/overview"),
  );
  await detailButton.click();
  const overview = await (await overviewResponse).json();
  const dialog = page.getByRole("dialog");
  await expect(
    dialog.getByRole("button", { name: "Close dialog", exact: true }),
  ).toBeFocused();
  await expect(dialog.locator("tv-browse-list, tv-hierarchy")).toHaveCount(0);
  await expect(dialog.getByRole("combobox", { name: /view/i })).toHaveCount(0);
  expect(overview.scope.kind).toBe("episode");
  expect(overview.item.key).toBe(overview.scope.key);
  expect(overview.item.key).not.toBe(root.key);
  expect(
    await page.evaluate(
      () => document.querySelector("lensarr-app").media.state.overview.item.key,
    ),
  ).toBe(overview.scope.key);
  expect(
    requests.filter((request) =>
      /\/(viewers|files|history|requesters)(\/|$)/.test(request.path),
    ).length,
  ).toBe(evidenceBefore);
  await expect(
    dialog.getByRole("button", { name: "Preserve this title", exact: true }),
  ).toHaveCount(0);
  await take("discovery-episode-overview-desktop");
  await dialog.locator('[data-evidence="viewers"] > summary').click();
  await expect(
    dialog.getByRole("navigation", { name: "Viewers pages", exact: true }),
  ).toBeVisible();
  await dialog.locator('[data-evidence="history"] > summary').click();
  const records = dialog.locator("tv-playback-history");
  await expect(
    records.getByRole("searchbox", {
      name: "Filter by viewer name",
      exact: true,
    }),
  ).toBeVisible();
  await expect(records.locator(".tv-playback-row").first()).toBeVisible();
  expect(await records.locator(".tv-playback-row").count()).toBeLessThanOrEqual(
    4,
  );
  await expect(
    records.getByRole("combobox", { name: "Filter by season", exact: true }),
  ).toHaveCount(0);
  await expect(
    records.getByRole("combobox", {
      name: "Playback records per page",
      exact: true,
    }),
  ).toHaveCount(0);
  const retained = await (
    await page.request.get(
      `${origin}/api/v1/tv/${encodeURIComponent(root.key)}/scopes/${encodeURIComponent(overview.scope.key)}/history`,
    )
  ).json();
  expect(retained.items.every((record) => Boolean(record.personName))).toBe(
    true,
  );
  await expect(records.locator(".tv-playback-row")).toHaveCount(
    retained.items.length,
  );
  const viewerInput = records.getByRole("searchbox", {
    name: "Filter by viewer name",
    exact: true,
  });
  const emptyHistory = page.waitForResponse(
    (response) =>
      new URL(response.url()).pathname.endsWith("/history") &&
      new URL(response.url()).searchParams.get("viewer") ===
        "__no_matching_person__",
  );
  await viewerInput.fill("__no_matching_person__");
  await emptyHistory;
  await expect(records.locator(".tv-playback-row")).toHaveCount(0);
  await expect(
    records.getByText("No playback records found.", { exact: true }),
  ).toBeVisible();
  await viewerInput.fill("");
  await expect(records.locator(".tv-playback-row").first()).toBeVisible();
  await take("discovery-history-desktop");
  await page.setViewportSize({ width: 390, height: 844 });
  await take(
    "discovery-episode-overview-mobile",
    dialog.locator(".media-scope-overview h2"),
  );
  await take(
    "discovery-history-mobile",
    records.locator(".tv-playback-row").first(),
  );
  await page.setViewportSize(viewport);
  await dialog.locator('[data-evidence="files"] > summary').click();
  await expect(
    dialog.getByRole("navigation", { name: "Files pages", exact: true }),
  ).toBeVisible();
  await page.keyboard.press("Escape");
  await expect(detailButton).toBeFocused();
  // Preserve the existing lifecycle: selected episode -> notices -> ready -> fresh typed final review; do not execute.
  await candidates
    .getByRole("button", { name: "Clear selection", exact: true })
    .click();
  const first = candidates.locator("[data-scope] input[type=checkbox]").first();
  await first.click();
  await expect(first).toBeChecked();
  const createdResponse = page.waitForResponse(
    (response) =>
      response.request().method() === "POST" &&
      new URL(response.url()).pathname.endsWith("/cleanup/batches") &&
      response.status() === 200,
  );
  await candidates
    .getByRole("button", { name: "Create draft", exact: true })
    .click();
  const created = await (await createdResponse).json();
  const plan = page.locator(`[aria-labelledby="plan-${created.id}"]`);
  await plan
    .getByRole("button", { name: "Prepare notices", exact: true })
    .click();
  await dialog
    .getByLabel("Wait after notices (days)", { exact: true })
    .fill("0");
  await dialog
    .getByRole("button", { name: "Prepare notices", exact: true })
    .click();
  await expect(dialog).not.toBeVisible();
  // Force the selected batch off the bounded selector page; the populated notice must retain its exact context.
  let selectedOmitted = false;
  const otherBatch = async (route) => {
    const request = route.request();
    if (request.method() !== "GET" || new URL(page.url()).hash !== "#reports")
      return route.continue();
    const address = new URL(request.url());
    const cursor = address.searchParams.get("cursor");
    expect([null, "selector-page-2"]).toContain(cursor);
    expect(address.searchParams.get("activity")).toBe("active");
    const items = cursor
      ? [{ ...created, status: "notices" }]
      : [
          {
            ...created,
            id: "other-selector-plan",
            name: "Different plan",
            status: "notices",
          },
        ];
    if (!cursor)
      selectedOmitted = !items.some((batch) => batch.id === created.id);
    return route.fulfill({
      json: {
        items,
        hasMore: !cursor,
        nextCursor: cursor ? null : "selector-page-2",
        pageSize: Number(address.searchParams.get("pageSize")),
      },
    });
  };
  await page.route("**/api/v1/cleanup/batches?*", otherBatch);
  const noticeResponse = page.waitForResponse(
    (response) =>
      new URL(response.url()).pathname.endsWith(
        "/reports/" + created.id + "/recipient-status",
      ) && response.status() === 200,
  );
  await plan
    .getByRole("button", { name: "Review and export notices", exact: true })
    .click();
  const noticePage = await (await noticeResponse).json();
  noticePage.items = noticePage.items.map((item) => item.report);
  expect(
    noticePage.items.every(
      (report) =>
        report.batchId === created.id &&
        report.batchRevision === created.revision,
    ),
  ).toBe(true);
  await expect.poll(() => selectedOmitted).toBe(true);
  await expect(
    page.getByRole("combobox", { name: "Report batch", exact: true }),
  ).toHaveValue(created.id);
  await expect(
    page.getByText("Planned episodes (1)", { exact: true }).first(),
  ).toBeVisible();
  await page.getByText("Planned episodes (1)", { exact: true }).first().click();
  await expect(
    page
      .getByRole("combobox", { name: "Report batch", exact: true })
      .locator("option:checked"),
  ).toContainText(created.name);
  await expect(
    page.getByRole("heading", { name: /Related to your requests/ }),
  ).toBeVisible();
  await expect(
    page.getByText("These titles match your explicit requests in Seerr.", {
      exact: true,
    }),
  ).toHaveCount(0);
  const selectedReportKey = await page.evaluate(
    () => document.querySelector("lensarr-app").reports.state.selectedReport,
  );
  const selectedReport = noticePage.items.find(
    (report) => `${report.batchId}:${report.personId}` === selectedReportKey,
  );
  expect(selectedReport).toBeTruthy();
  const relatedCount = selectedReport.requested.length;
  await expect(page.locator(".report-select.active")).toContainText(
    `${relatedCount} related item${relatedCount === 1 ? "" : "s"}`,
  );
  if (options.fixture) expect(relatedCount).toBe(1);
  const exportUrl = new URL(
    await page
      .getByRole("link", { name: "HTML", exact: true })
      .getAttribute("href"),
    origin,
  ).href;
  const exported = await page.request.get(exportUrl);
  expect(exported.ok()).toBe(true);
  const exportedNotice = await exported.text();
  expect(exportedNotice).toContain("Related to your requests");
  expect(exportedNotice).not.toContain("Items you requested");
  if (options.fixture)
    expect(exportedNotice).toContain("no episode-specific request is inferred");
  await page.screenshot({
    path: path.join(artifactPath, "tv-notices-desktop.png"),
    fullPage: true,
  });
  await page.unroute("**/api/v1/cleanup/batches?*", otherBatch);
  await page.getByRole("link", { name: "Back to plans", exact: true }).click();
  await page.getByRole("button", { name: /^Active plans/ }).click();
  await plan
    .getByRole("button", { name: "Confirm external notices", exact: true })
    .click();
  await dialog
    .getByLabel("Type NOTICES SENT to confirm", { exact: true })
    .fill("NOTICES SENT");
  await dialog.getByRole("button", { name: "Confirm", exact: true }).click();
  await expect
    .poll(
      async () =>
        (await (await page.request.get(url + "/api/v1/cleanup/summary")).json())
          .counts.ready,
      { timeout: 15000 },
    )
    .toBeGreaterThan(0);
  await page.reload();
  await page.getByRole("button", { name: /^Active plans/ }).click();
  const ready = page.locator(`[aria-labelledby="plan-${created.id}"]`);
  const review = ready.getByRole("button", {
    name: "Review deletion",
    exact: true,
  });
  await review.click();
  await expect(dialog.getByLabel("Type DELETE MEDIA to confirm", { exact: true })).toBeEnabled({
    timeout: 15000,
  });
  await expect(
    dialog.getByText("Selected episode", { exact: false }).first(),
  ).toBeVisible();
  await expect(
    dialog.getByRole("button", {
      name: "Simulate reviewed cleanup",
      exact: true,
    }),
  ).toBeDisabled();
  await dialog
    .getByRole("button", { name: /^Review details for / })
    .first()
    .click();
  await dialog
    .getByRole("button", { name: /^Review \d+ file paths?$/ })
    .first()
    .click();
  await expect(dialog.locator(".tv-file-address").first()).toBeVisible();
  await page.screenshot({
    path: path.join(artifactPath, "tv-final-review-desktop.png"),
    fullPage: true,
  });
  await page.setViewportSize({ width: 390, height: 844 });
  await dialog
    .getByLabel("Type DELETE MEDIA to confirm", { exact: true })
    .scrollIntoViewIfNeeded();
  await page.screenshot({
    path: path.join(artifactPath, "tv-final-review-mobile.png"),
  });
  await dialog
    .getByRole("button", { name: "Back to plan", exact: true })
    .scrollIntoViewIfNeeded();
  await page.screenshot({
    path: path.join(artifactPath, "tv-final-review-mobile-bottom.png"),
  });
  await dialog
    .getByLabel("Type DELETE MEDIA to confirm", { exact: true })
    .fill("DELETE MEDIA");
  await expect(
    dialog.getByRole("button", {
      name: "Simulate reviewed cleanup",
      exact: true,
    }),
  ).toBeEnabled();
  await page.keyboard.press("Escape");
  await expect(review).toBeFocused();
  await ready.getByRole("button", { name: "Cancel plan", exact: true }).click();
  await dialog
    .getByRole("button", { name: "Cancel plan", exact: true })
    .click();
  await page.setViewportSize(viewport);
  await page.setViewportSize(viewport);
  await page.getByRole("link", { name: "Media library", exact: true }).click();
  const libraryView = page.getByRole("combobox", {
    name: "Media library view",
    exact: true,
  });
  for (const mode of ["seasons", "episodes"]) {
    await libraryView.selectOption(mode);
    await expect(libraryView).toHaveValue(mode);
    await expect(
      page.locator("library-page .tv-browser-row").first(),
    ).toBeVisible();
  }
  await page
    .getByRole("combobox", { name: "Media type", exact: true })
    .selectOption("movie");
  await expect(libraryView).toHaveValue("grouped");
  await expect(
    page.locator("library-page .tv-browser-row").first(),
  ).toBeVisible();
  const controls = await page
    .locator(
      "library-page .tv-filter-control input, library-page .tv-filter-control select",
    )
    .evaluateAll((elements) =>
      elements.map((element) => {
        const rect = element.getBoundingClientRect();
        return { top: rect.top, height: rect.height };
      }),
    );
  expect(controls.every((control) => Math.abs(control.height - 40) < 1)).toBe(
    true,
  );
  expect(
    Math.max(...controls.map((control) => control.top)) -
      Math.min(...controls.map((control) => control.top)),
  ).toBeLessThan(1);
  if (options.fixture)
    await require("./tv-rich-scopes.cjs")(page, artifactPath);
  page.off("request", observe);
  console.log(
    JSON.stringify({
      tvDiscovery: "passed",
      requests: requests.length,
      certificationRequests: certificates(),
    }),
  );
};
