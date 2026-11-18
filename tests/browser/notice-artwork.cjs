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
    const images = [];
    const previews = [];
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("response", (response) => {
      if (new URL(response.url()).pathname.endsWith("/recipient-status"))
        previews.push(response.url());
      if (new URL(response.url()).pathname.includes("/artwork/cached/"))
        images.push({
          status: response.status(),
          method: response.request().method(),
          url: response.url(),
        });
    });
    const session = await (
      await context.request.get(`${origin}/api/v1/auth/session`)
    ).json();
    expect(
      (
        await context.request.post(`${origin}/api/v1/auth/login`, {
          headers: { "X-CSRF-TOKEN": session.csrf },
          data: {
            username: "notice-art-browser",
            password: "synthetic-history-password",
          },
        })
      ).status(),
    ).toBe(200);
    for (const initialWidth of [1440, 320, 390, 1440]) {
      await page.setViewportSize({ width: initialWidth, height: 1000 });
      images.length = 0;
      previews.length = 0;
      const start = Date.now();
      if (page.url() === `${origin}/#reports`) await page.reload();
      else await page.goto(`${origin}/#reports`);
      const picker = page.getByLabel("Report batch", { exact: true });
      await expect(picker.locator("option")).toHaveCount(2);
      await expect(picker.locator("option").nth(1)).toContainText(
        "Private reviewed plan",
      );
      await expect(picker).toHaveValue(
        await picker.locator("option").nth(1).getAttribute("value"),
      );
      const posters = page.locator(".report-item lens-poster");
      await expect(posters).toHaveCount(2);
      // Mobile stacks the preview below the recipient list; enter the lazy-load viewport.
      await posters.locator(".poster").first().scrollIntoViewIfNeeded();
      await expect(posters.locator("img")).toHaveCount(1);
      await expect(posters.locator("img")).toHaveJSProperty("naturalWidth", 1);
      expect(images).toHaveLength(1);
      expect(previews).toHaveLength(1);
      expect(images[0]).toMatchObject({ status: 200, method: "GET" });
      const elapsed = Date.now() - start;
      expect(elapsed).toBeLessThan(1000);
      if (initialWidth === 1440) {
        await page.locator(".report-select").first().click();
        await page.evaluate(async () => {
          const app = document.querySelector("lensarr-app");
          await app.updateComplete;
          await document.querySelector("reports-page").updateComplete;
        });
        expect(images).toHaveLength(1);
        expect(previews).toHaveLength(1);
      }
      for (const width of [1440, 320, 390]) {
        await page.setViewportSize({ width, height: 1000 });
        for (const colorScheme of ["light", "dark"]) {
          await page.emulateMedia({ colorScheme });
          const sizes = await posters.locator(".poster").evaluateAll((nodes) =>
            nodes.map((node) => {
              const rect = node.getBoundingClientRect();
              return [rect.width, rect.height];
            }),
          );
          expect(sizes).toEqual([
            [34, 46],
            [34, 46],
          ]);
          expect(
            await page.evaluate(
              () => document.documentElement.scrollWidth <= innerWidth,
            ),
          ).toBe(true);
        }
      }
      expect(errors).toEqual([]);
      console.log(
        JSON.stringify({
          initialWidth,
          navigationMs: elapsed,
          imageRequests: images.length,
          widths: [1440, 320, 390],
          conditions:
            "Release Kestrel loopback, two synthetic report items, headless Chrome, no debugger; mobile includes scroll to preview",
          requests: await page.evaluate(() =>
            performance
              .getEntriesByType("resource")
              .filter((entry) => entry.name.includes("/api/v1/"))
              .map((entry) => ({
                path: new URL(entry.name).pathname,
                totalMs: entry.duration,
                waitingMs: entry.responseStart - entry.requestStart,
                transferMs: entry.responseEnd - entry.responseStart,
                bytes: entry.decodedBodySize,
              })),
          ),
        }),
      );
    }
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
