const {
  chromium,
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");
(async () => {
  let input = "";
  for await (const chunk of process.stdin) input += chunk;
  const data = JSON.parse(input);
  const browser = await chromium.launch({
    executablePath: process.env.LENSARR_CHROME_PATH || "/usr/bin/google-chrome",
    headless: true,
    args: ["--no-sandbox"],
  });
  try {
    const context = await browser.newContext({
      viewport: { width: data.width, height: 1000 },
    });
    const session = await (
      await context.request.get(`${data.origin}/api/v1/auth/session`)
    ).json();
    const login = await context.request.post(
      `${data.origin}/api/v1/auth/login`,
      {
        headers: { "X-CSRF-TOKEN": session.csrf },
        data: {
          username: "notice-admin",
          password: "notice-test-password-123",
        },
      },
    );
    expect(login.status()).toBe(200);
    const page = await context.newPage();
    const errors = [];
    const deliveryRequests = [];
    const responses = [];
    let firstResponseFinished = null;
    const writes = [];
    page.on("pageerror", (error) => errors.push(error.name));
    page.on("request", (request) => {
      const url = new URL(request.url());
      if (url.pathname.endsWith("/reports/deliveries"))
        deliveryRequests.push(url);
      if (request.method() === "POST") writes.push(url.pathname);
    });
    page.on("response", (response) => {
      if (new URL(response.url()).pathname.endsWith("/reports/deliveries")) {
        responses.push(response);
        if (responses.length === 1)
          void response.finished().then(() => {
            firstResponseFinished = performance.now();
          });
      }
    });
    const start = performance.now();
    await page.goto(`${data.origin}/#reports`);
    const table = page.getByRole("table", {
      name: "Email acceptance",
      exact: true,
    });
    await expect(table).toContainText("Visible missing email person");
    await expect(table).toContainText("No email address");
    const initialMs = performance.now() - start;
    const initialRequests = deliveryRequests.length;
    const renderTailMs =
      firstResponseFinished === null
        ? null
        : performance.now() - firstResponseFinished;
    const firstResponse = responses[0];
    const payloadBytes = Buffer.byteLength(await firstResponse.body());
    expect(initialMs).toBeLessThan(1000);
    expect(initialRequests).toBe(1);
    expect(deliveryRequests[0].searchParams.has("batch")).toBe(true);
    await expect(page.getByLabel("Notice delivery progress")).toContainText(
      "1 uncertain",
    );
    await expect(
      page.getByRole("button", { name: "Retry notice", exact: true }),
    ).toHaveCount(0);
    const search = page.getByRole("searchbox", {
      name: "Search names, emails or status",
    });
    const beforeFilter = deliveryRequests.length;
    const filtered = performance.now();
    await search.fill("Visible missing");
    await expect(table.getByRole("row")).toHaveCount(2);
    const filterMs = performance.now() - filtered;
    expect(filterMs).toBeLessThan(1000);
    expect(deliveryRequests.length - beforeFilter).toBe(1);
    await expect(table).toContainText("No email address");
    const beforePoll = deliveryRequests.length;
    await search.focus();
    await page.evaluate(() =>
      document.querySelector("lensarr-app").reports.refreshDeliveries(),
    );
    await expect(search).toBeFocused();
    await expect(search).toHaveValue("Visible missing");
    expect(deliveryRequests.length).toBe(beforePoll + 1);
    await search.fill("");
    await expect(table.getByRole("row")).toHaveCount(6);
    await page
      .getByRole("button", { name: "Review failed notices", exact: true })
      .click();
    const review = page.getByRole("region", { name: "Failed notice review" });
    await expect(review).toContainText("1 eligible");
    await expect(review).toContainText("first@example.test");
    await expect(review).not.toContainText("second@example.test");
    await page
      .getByRole("button", {
        name: "Retry 1 eligible failed notices",
        exact: true,
      })
      .click();
    const dialog = page.getByRole("dialog");
    await expect(dialog).toBeVisible();
    expect(
      await dialog.evaluate((node) => node.contains(document.activeElement)),
    ).toBe(true);
    if (
      !(await dialog
        .getByRole("textbox")
        .evaluate((node) => node === document.activeElement))
    )
      await page.keyboard.press("Tab");
    await expect(dialog.getByRole("textbox")).toBeFocused();
    await dialog.getByRole("textbox").fill("RETRY FAILED NOTICES");
    const responsePromise = page.waitForResponse(
      (response) =>
        response.request().method() === "POST" &&
        new URL(response.url()).pathname.endsWith("/failed-retry"),
    );
    await dialog.getByRole("button", { name: /Confirm/, exact: false }).click();
    expect((await responsePromise).status()).toBe(202);
    await expect(dialog).toHaveCount(0);
    await expect(page.getByLabel("Notice delivery progress")).toContainText(
      "0 failed",
    );
    await expect(table).toContainText("Uncertain");
    expect(
      writes.filter((path) => path.endsWith("/failed-retry")),
    ).toHaveLength(1);
    const repeatRequestStart = deliveryRequests.length;
    const repeatStart = performance.now();
    await page.reload();
    await expect(table).toContainText("Visible missing email person");
    const repeatMs = performance.now() - repeatStart;
    expect(repeatMs).toBeLessThan(1000);
    expect(deliveryRequests.length - repeatRequestStart).toBe(1);
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth + 1,
      ),
    ).toBe(true);
    const beforeLeave = deliveryRequests.length;
    await page.goto(`${data.origin}/#people`);
    await page.evaluate(() =>
      document.querySelector("lensarr-app").reports.refreshDeliveries(),
    );
    expect(deliveryRequests.length).toBe(beforeLeave);
    expect(errors).toHaveLength(0);
    console.log(
      JSON.stringify({
        width: data.width,
        initialMs,
        repeatMs,
        filterMs,
        initialRequests,
        filterRequests: 1,
        payloadBytes,
        renderTailMs,
        serverTiming: firstResponse.headers()["server-timing"] || null,
        conditions:
          "small five-recipient synthetic Release Kestrel, normal admin auth, fake SMTP only; server and serialization not independently measured",
      }),
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error.stack || error);
  process.exitCode = 1;
});
