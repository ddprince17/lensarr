const fs = require("fs");
const path = require("path");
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
    const cookies = JSON.parse(process.env.LENSARR_TEST_COOKIES || "[]");
    if (cookies.length) await context.addCookies(cookies);
    const page = await context.newPage();
    const errors = [];
    page.on("pageerror", (error) => errors.push(error.message));
    await page.goto(process.env.LENSARR_TEST_URL);
    if (!cookies.length) {
      await page.getByLabel("Username", { exact: true }).fill("admin");
      await page
        .getByLabel("Password", { exact: true })
        .fill(process.env.LENSARR_TEST_PASSWORD);
      await page.getByRole("button", { name: "Sign in", exact: true }).click();
    }
    await expect(
      page.getByRole("heading", { name: "A clearer view of your library" }),
    ).toBeVisible();
    const artifactPath = process.env.LENSARR_BROWSER_ARTIFACTS || path.resolve("artifacts/browser");
    fs.mkdirSync(artifactPath, { recursive: true });
    const nav = (label) =>
      page.getByRole("navigation", { name: label + " pages", exact: true });
    const check = async (label) => {
      const controls = nav(label);
      await expect(controls).toBeVisible();
      expect(
        await controls
          .getByRole("combobox")
          .locator("option")
          .evaluateAll((options) => options.map((option) => option.value)),
      ).toEqual(["12", "24", "48", "96"]);
      await expect(controls).toContainText(/Page \d+/);
      await expect(controls).not.toContainText(/ of \d+/);
    };
    await page
      .getByRole("link", { name: "Media library", exact: true })
      .click();
    await check("Titles");
    await expect(
      nav("Titles").getByLabel("Titles per page", { exact: true }),
    ).toHaveValue("24");
    const rows = page.locator(
      "library-page tv-browse-list > .tv-row-list > .tv-row-group",
    );
    await expect(rows).toHaveCount(24);
    const first = await rows.locator(".tv-title-button").allTextContents();
    const response = page.waitForResponse(
      (r) =>
        new URL(r.url()).pathname === "/api/v1/tv/discover" &&
        new URL(r.url()).searchParams.has("cursor"),
    );
    await nav("Titles")
      .getByRole("button", { name: "Next", exact: true })
      .click();
    const result = await (await response).json();
    expect(result.items.length).toBeLessThanOrEqual(24);
    expect("total" in result).toBe(false);
    await expect(nav("Titles")).toContainText("Page 2");
    expect(
      (await rows.locator(".tv-title-button").allTextContents()).some((title) =>
        first.includes(title),
      ),
    ).toBe(false);
    await nav("Titles")
      .getByRole("button", { name: "Previous", exact: true })
      .click();
    await nav("Titles")
      .getByLabel("Titles per page", { exact: true })
      .selectOption("12");
    await expect(rows).toHaveCount(12);
    await expect(nav("Titles")).toHaveAttribute("aria-busy", "false");
    const next = nav("Titles").getByRole("button", {
      name: "Next",
      exact: true,
    });
    await expect(next).toBeEnabled();
    const keyboardPageResponse = page.waitForResponse((response) => {
      const address = new URL(response.url());
      return (
        address.pathname === "/api/v1/tv/discover" &&
        address.searchParams.get("pageSize") === "12" &&
        address.searchParams.has("cursor")
      );
    });
    await next.focus();
    await next.press("Enter");
    await keyboardPageResponse;
    await expect(nav("Titles")).toContainText("Page 2");
    await expect(next).toBeFocused();
    await page
      .getByLabel("Search library", { exact: true })
      .fill("no-matching-title-for-pagination-check");
    await expect(
      page.getByText("No matching titles for these filters.", { exact: true }),
    ).toBeVisible();
    await expect(next).toBeDisabled();
    await page.getByLabel("Search library", { exact: true }).clear();
    await expect(rows).toHaveCount(12);
    await page.screenshot({
      path: path.join(artifactPath, "shared-listing-library-desktop.png"),
      fullPage: true,
    });
    await rows.first().locator(".tv-title-button").click();
    const dialog = page.getByRole("dialog");
    await dialog.locator('[data-evidence="viewers"] > summary').click();
    await expect(
      dialog.getByRole("navigation", { name: "Viewers pages", exact: true }),
    ).toBeVisible();
    await dialog.locator('[data-evidence="files"] > summary').click();
    await expect(
      dialog
        .getByRole("navigation", { name: "Files pages", exact: true })
        .first(),
    ).toBeVisible();
    await page
      .getByRole("button", { name: "Close dialog", exact: true })
      .click();
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(page.locator(".sidebar")).not.toBeInViewport();
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    ).toBe(true);
    await page.screenshot({
      path: path.join(artifactPath, "shared-listing-library-mobile.png"),
      fullPage: true,
    });
    await page.setViewportSize({ width: 1440, height: 1000 });
    await page.goto(new URL("/#people", process.env.LENSARR_TEST_URL).href);
    await check("People");
    await page
      .locator(".person-card")
      .first()
      .getByRole("button", { name: "View activity", exact: true })
      .click();
    await expect(
      dialog.getByRole("navigation", { name: "Watches pages", exact: true }),
    ).toBeVisible();
    await page
      .getByRole("button", { name: "Close dialog", exact: true })
      .click();
    await page.goto(new URL("/#exceptions", process.env.LENSARR_TEST_URL).href);
    await check("Rules");
    await page.goto(new URL("/#sync", process.env.LENSARR_TEST_URL).href);
    await check("Imports");
    await page.goto(new URL("/#settings", process.env.LENSARR_TEST_URL).href);
    await page
      .getByRole("button", { name: "Activity log", exact: true })
      .click();
    await check("Events");
    await page
      .getByRole("button", { name: "Access & accounts", exact: true })
      .click();
    await check("Accounts");
    await page.goto(new URL("/#cleanup", process.env.LENSARR_TEST_URL).href);
    await check("Titles");
    await page.getByRole("button", { name: /Active plans/ }).click();
    await check("Plans");
    await page.getByRole("button", { name: /Keep requests/ }).click();
    await check("Requests");
    let unexpectedPreview = false;
    const emptyPlans = async (route) => {
      const url = new URL(route.request().url());
      if (url.searchParams.get("activity") !== "active")
        return route.continue();
      return route.fulfill({
        json: {
          items: [],
          hasMore: false,
          nextCursor: null,
          pageSize: Number(url.searchParams.get("pageSize")),
        },
      });
    };
    const preview = async (route) => {
      unexpectedPreview = true;
      return route.abort();
    };
    await page.route("**/api/v1/cleanup/batches?*", emptyPlans);
    await page.route("**/api/v1/reports/*/preview?*", preview);
    const reportChunks = [];
    const isChunk = url => /\/dist\/\d+\.[a-f0-9]+\.js$/.test(new URL(url).pathname);
    const collectChunk = request => { if (isChunk(request.url())) reportChunks.push(request.url()); };
    page.on("request", collectChunk);
    const reportsNavigationStart = await page.evaluate(() => ({ timeOrigin: performance.timeOrigin, absolute: performance.timeOrigin + performance.now(), url: location.href }));
    const coldResponse = await page.goto(new URL("/?reports-cold-test=1#reports", process.env.LENSARR_TEST_URL).href);
    expect(coldResponse.status()).toBe(200);
    await expect(
      page.getByRole("heading", { name: "No active cleanup plans", exact: true }),
    ).toBeVisible();
    await expect(
      page.getByRole("link", { name: "View cleanup plans", exact: true }),
    ).toHaveAttribute("href", "#cleanup");
    await expect(nav("Plans")).toHaveCount(0);
    await expect(nav("Recipients")).toHaveCount(0);
    await expect(nav("Deliveries")).toHaveCount(0);
    await expect(nav("Requests")).toHaveCount(0);
    await expect(page.locator(".report-paper")).toHaveCount(0);
    await expect(
      page.getByRole("button", { name: "Send notices", exact: true }),
    ).toHaveCount(0);
    expect(unexpectedPreview).toBe(false);
    expect(reportChunks).toHaveLength(1);
    const reportsChunk = reportChunks[0];
    const coldReports = await page.evaluate(async startedAt => {
      await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve)));
      return { ms: performance.timeOrigin + performance.now() - startedAt.absolute,
        previousTimeOrigin: startedAt.timeOrigin, timeOrigin: performance.timeOrigin,
        viewRegistered: !!customElements.get("reports-page"), url: location.href,
        resources: performance.getEntriesByType("resource").filter(entry => /\/dist\/.*\.js$/.test(new URL(entry.name).pathname) || new URL(entry.name).pathname.startsWith("/api/"))
          .map(entry => ({ path: new URL(entry.name).pathname, start: entry.startTime, ms: entry.duration,
            wait: entry.responseStart - entry.requestStart, transfer: entry.responseEnd - entry.responseStart,
            bytes: entry.encodedBodySize, serverTiming: entry.serverTiming.map(timing => ({ name: timing.name, ms: timing.duration })) })) };
    }, reportsNavigationStart);
    expect(coldReports.timeOrigin).not.toBe(coldReports.previousTimeOrigin);
    expect(coldReports.viewRegistered).toBe(true);
    console.log("Cold Reports navigation including lazy chunk: " + JSON.stringify({ ...coldReports, chunkRequests: reportChunks.length }));
    if (process.env.LENSARR_CLEANUP_STRICT_LATENCY === "1") expect(coldReports.ms).toBeLessThan(1000);
    await page.evaluate(() => { location.hash = "people"; });
    await expect(page.getByRole("heading", { name: "The people behind the plays", exact: true })).toBeVisible();
    await page.goBack();
    await expect(page.getByRole("heading", { name: "No active cleanup plans", exact: true })).toBeVisible();
    await page.goForward();
    await expect(page.getByRole("heading", { name: "The people behind the plays", exact: true })).toBeVisible();
    await page.evaluate(() => { location.hash = "reports"; });
    await expect(page.getByRole("heading", { name: "No active cleanup plans", exact: true })).toBeVisible();
    expect(reportChunks).toHaveLength(1);
    page.off("request", collectChunk);

    // A cold view import may finish after navigation cancelled its original intent.
    const leaving = await context.newPage();
    let releaseChunk;
    const heldChunk = new Promise(resolve => { releaseChunk = resolve; });
    let chunkEntered = false;
    const stalePlanReads = [];
    await leaving.route(reportsChunk, async route => {
      chunkEntered = true;
      await heldChunk;
      await route.continue();
    });
    await leaving.route("**/api/v1/cleanup/batches?*", async route => {
      stalePlanReads.push(route.request().url());
      await emptyPlans(route);
    });
    try {
      await leaving.goto(new URL("/#people", process.env.LENSARR_TEST_URL).href);
      await expect(leaving.getByRole("heading", { name: "The people behind the plays", exact: true })).toBeVisible();
      await leaving.evaluate(() => { location.hash = "reports"; });
      await expect.poll(() => chunkEntered).toBe(true);
      await leaving.evaluate(() => { location.hash = "people"; });
      await expect(leaving.getByRole("heading", { name: "The people behind the plays", exact: true })).toBeVisible();
      expect(stalePlanReads).toHaveLength(0);
      releaseChunk();
      await leaving.waitForFunction(() => !!customElements.get("reports-page"));
      await leaving.evaluate(async () => { await new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))); });
      expect(stalePlanReads).toHaveLength(0);
      await leaving.evaluate(() => { location.hash = "reports"; });
      await expect(leaving.getByRole("heading", { name: "No active cleanup plans", exact: true })).toBeVisible();
      expect(stalePlanReads).toHaveLength(1);
    } finally {
      releaseChunk();
      await leaving.close();
    }
    await page.unroute("**/api/v1/cleanup/batches?*", emptyPlans);
    await page.unroute("**/api/v1/reports/*/preview?*", preview);
    await page.goto(new URL("/#people", process.env.LENSARR_TEST_URL).href);
    await expect(page.getByRole("heading", { name: "The people behind the plays", exact: true })).toBeVisible();
    await require("./reports-recipient-ui.cjs")(page);
    await require("./responsive-tables.cjs")(page, artifactPath);
    await require("./artwork-pagination.cjs")(page);
    expect(errors).toEqual([]);
    console.log(
      "Shared cursor navigation, page sizes, keyboard focus, bounded real responses, file loading, mobile layout and every listing footer passed.",
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error.name + ": " + error.message);
  process.exitCode = 1;
});
