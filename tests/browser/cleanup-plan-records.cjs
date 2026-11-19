const {
  chromium,
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");

(async () => {
  let input = "";
  for await (const chunk of process.stdin) input += chunk;
  const { origin } = JSON.parse(input);
  const browser = await chromium.launch({
    executablePath: process.env.LENSARR_CHROME_PATH || "/usr/bin/google-chrome",
    headless: true,
    args: ["--no-sandbox"],
  });
  try {
    const context = await browser.newContext({ reducedMotion: "reduce" });
    const session = await (
      await context.request.get(`${origin}/api/v1/auth/session`)
    ).json();
    expect(
      (
        await context.request.post(`${origin}/api/v1/auth/login`, {
          headers: { "X-CSRF-TOKEN": session.csrf },
          data: {
            username: "notice-admin",
            password: "notice-test-password-123",
          },
        })
      ).status(),
    ).toBe(200);
    const page = await context.newPage();
    await page.addInitScript(() => {
      window.__planParse = [];
      const parse = JSON.parse;
      JSON.parse = function (...args) {
        const start = performance.now();
        try {
          return parse.apply(this, args);
        } finally {
          window.__planParse.push({ start, end: performance.now() });
        }
      };
    });
    const errors = [],
      requests = [],
      responses = [],
      summaries = [];
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("request", (request) => {
      if (new URL(request.url()).pathname.startsWith("/api/"))
        requests.push(request);
    });
    page.on("response", (response) => {
      const url = new URL(response.url());
      if (url.pathname === "/api/v1/cleanup/batches")
        summaries.push(response.json());
      if (url.pathname.includes("/cleanup/batches")) responses.push(response);
    });
    const paint = () =>
      page.evaluate(
        () =>
          new Promise((resolve) =>
            requestAnimationFrame(() => requestAnimationFrame(resolve)),
          ),
      );
    async function measure(name, action, ready) {
      const index = requests.length,
        responseIndex = responses.length;
      await page.evaluate(() => {
        window.__planParse = [];
      });
      const start = performance.now();
      await action();
      await ready();
      await paint();
      const usableMs = performance.now() - start;
      const parsing = await page.evaluate(() => ({
        jsonParseMs: window.__planParse.reduce(
          (sum, item) => sum + item.end - item.start,
          0,
        ),
        lastParseToUsableMs: window.__planParse.length
          ? performance.now() - window.__planParse.at(-1).end
          : null,
      }));
      const api = [];
      for (const response of responses.slice(responseIndex)) {
        await response.finished();
        const timing = response.request().timing();
        const sizes = await response.request().sizes();
        api.push({
          bytes: sizes.responseBodySize,
          networkMs: timing.responseEnd - timing.requestStart,
        });
      }
      console.log(
        JSON.stringify({
          name,
          usableMs,
          requests: requests.length - index,
          api,
          parsing,
        }),
      );
      if (process.env.LENSARR_CLEANUP_STRICT_LATENCY === "1")
        expect(usableMs).toBeLessThan(1000);
    }
    for (const width of [1440, 390, 320]) {
      await page.setViewportSize({ width, height: 1000 });
      for (const temperature of ["cold", "repeat"]) {
        await measure(
          `${width}/${temperature}/initial`,
          async () => {
            if (page.url() === "about:blank")
              await page.goto(`${origin}/#cleanup`);
            else await page.reload();
            await page.getByRole("button", { name: /^Active plans/ }).click();
          },
          async () => {
            await expect(
              page.locator('[aria-labelledby="plan-frozen"]'),
            ).toBeVisible();
          },
        );
        expect(
          requests.filter((request) =>
            /\/cleanup\/batches\/[^/]+\/targets/.test(
              new URL(request.url()).pathname,
            ),
          ).length,
        ).toBe(0);
        const plan = page.locator('[aria-labelledby="plan-frozen"]');
        const records = plan.getByRole("region", {
          name: "Frozen plan titles",
          exact: true,
        });
        await measure(
          `${width}/${temperature}/open`,
          () => plan.locator(".cleanup-plan-details > summary").click(),
          async () => {
            await expect(records.locator(".cleanup-target")).toHaveCount(24);
          },
        );
        await expect(plan).toContainText("441 titles");
        await measure(
          `${width}/${temperature}/page`,
          () =>
            records.getByRole("button", { name: "Next", exact: true }).click(),
          async () => {
            await expect(
              records.locator(".cleanup-target").first(),
            ).toContainText("Frozen title 024");
          },
        );
        const search = records.getByRole("searchbox", {
          name: "Search plan titles",
          exact: true,
        });
        await measure(
          `${width}/${temperature}/search`,
          () => search.fill("title 440"),
          async () => {
            await expect(records.locator(".cleanup-target")).toHaveCount(1);
            await expect(records).toContainText("Original captured reason 440");
          },
        );
        await expect(records).toContainText("Retired source");
        await expect(records).toContainText(
          "Independently verify this original outcome",
        );
        await measure(
          `${width}/${temperature}/empty`,
          () => search.fill("not in this frozen plan"),
          async () => {
            await expect(records).toContainText(
              "No plan titles match this search",
            );
          },
        );
        await measure(
          `${width}/${temperature}/clear`,
          () => search.fill(""),
          async () => {
            await expect(records.locator(".cleanup-target")).toHaveCount(24);
            await expect(
              records.locator(".cleanup-target").first(),
            ).toContainText("Frozen title 000");
          },
        );
        await expect(
          records.getByRole("button", { name: "Previous", exact: true }),
        ).toBeDisabled();
        await plan.locator(".cleanup-plan-details > summary").click();
        await expect(records).toHaveCount(0);
        expect(
          await page.evaluate(
            () => document.documentElement.scrollWidth <= innerWidth,
          ),
        ).toBe(true);
        requests.length = 0;
      }
    }
    const plan = page.locator('[aria-labelledby="plan-frozen"]');
    await plan.locator(".cleanup-plan-details > summary").click();
    const records = plan.getByRole("region", {
      name: "Frozen plan titles",
      exact: true,
    });
    await expect(records.locator(".cleanup-target")).toHaveCount(24);
    await page.evaluate(() => {
      const original = window.fetch;
      window.__planFetch = original;
      window.fetch = async (url, options) => {
        if (
          String(url).includes("/batches/frozen/targets") &&
          new URL(url, location.href).searchParams.get("search") === "440"
        ) {
          const response = await original(url, { ...options, signal: null });
          window.__planHeld = true;
          await new Promise((resolve) => setTimeout(resolve, 200));
          return response;
        }
        return original(url, options);
      };
    });
    await records
      .getByRole("searchbox", { name: "Search plan titles", exact: true })
      .fill("440");
    await page.waitForFunction(() => window.__planHeld);
    await plan.locator(".cleanup-plan-details > summary").click();
    const other = page.locator('[aria-labelledby="plan-other"]');
    await other.locator(".cleanup-plan-details > summary").click();
    const otherRecords = other.getByRole("region", {
      name: "Frozen plan titles",
      exact: true,
    });
    await expect(otherRecords.locator(".cleanup-target")).toHaveCount(24);
    await expect(otherRecords.locator(".cleanup-target").first()).toContainText(
      "Other title 000",
    );
    await expect(
      otherRecords.getByRole("searchbox", {
        name: "Search plan titles",
        exact: true,
      }),
    ).toHaveValue("");
    await page.waitForTimeout(250);
    await expect(otherRecords.locator(".cleanup-target")).toHaveCount(24);
    await expect(otherRecords).not.toContainText("Frozen title 440");
    await page.evaluate(() => {
      window.fetch = window.__planFetch;
    });
    await other.locator("cleanup-plan-targets").evaluate((element) => {
      element.batch = {
        ...element.batch,
        recordsVersion: "obsolete-test-version",
      };
    });
    await expect(otherRecords).toContainText("The plan records changed");
    await otherRecords
      .getByRole("button", { name: "Refresh plan", exact: true })
      .click();
    await expect(otherRecords.locator(".cleanup-target")).toHaveCount(24);
    await expect(otherRecords.locator(".cleanup-target").first()).toContainText(
      "Other title 000",
    );
    await page.screenshot({
      path: "/tmp/lensarr-plan-records-mobile.png",
      fullPage: true,
    });
    await page.getByRole("button", { name: /^History/ }).click();
    const history = page.locator('[aria-labelledby="plan-history"]');
    await history.locator(".cleanup-plan-details > summary").click();
    const historical = history.getByRole("region", {
      name: "Frozen plan titles",
      exact: true,
    });
    await expect(historical.locator(".cleanup-target")).toHaveCount(24);
    await historical
      .getByRole("searchbox", { name: "Search plan titles", exact: true })
      .fill("440");
    await expect(historical).toContainText(
      "Independently verify this original outcome",
    );
    await expect(
      historical.getByRole("button", { name: "Verified applied", exact: true }),
    ).toBeVisible();
    for (const page of await Promise.all(summaries))
      expect(
        page.items.every(
          (plan) => plan.targets.length === 0 && plan.targetCount === 441,
        ),
      ).toBe(true);
    expect(errors).toEqual([]);
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
