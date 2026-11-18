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
      viewport: { width: data.width, height: data.width <= 720 ? 844 : 1000 },
    });
    const session = await (
      await context.request.get(`${data.origin}/api/v1/auth/session`)
    ).json();
    expect(
      (
        await context.request.post(`${data.origin}/api/v1/auth/login`, {
          headers: { "X-CSRF-TOKEN": session.csrf },
          data: {
            username: "notice-admin",
            password: "notice-test-password-123",
          },
        })
      ).status(),
    ).toBe(200);
    const page = await context.newPage();
    const errors = [];
    const documents = [];
    const posts = [];
    page.on("pageerror", (error) => errors.push(error.name));
    page.on("request", (request) => {
      if (request.resourceType() === "document") documents.push(request.url());
    });
    await page.route(
      "**/api/v1/keep-requests/decisions/bulk",
      async (route) => {
        posts.push(JSON.parse(route.request().postData()));
        if (posts.length === 1) {
          await route.fulfill({
            status: 409,
            contentType: "application/json",
            body: JSON.stringify({
              error:
                "The selected requests changed. Review the current rows; nothing was changed.",
              traceId: "browser-conflict",
              keepDecision: {
                reason: "staleSelection",
                affectedIds: [data.secondId],
              },
            }),
          });
        } else {
          await route.continue();
        }
      },
    );

    await page.goto(`${data.origin}/#reports`);
    const firstRow = page.locator(`[data-keep-request="${data.firstId}"]`);
    const secondRow = page.locator(`[data-keep-request="${data.secondId}"]`);
    await expect(firstRow).toBeVisible();
    await firstRow.getByRole("checkbox").check();
    await page
      .getByRole("navigation", { name: "Requests pages" })
      .getByRole("button", { name: "Next", exact: false })
      .click();
    await expect(secondRow).toBeVisible();
    await secondRow.getByRole("checkbox").check();
    await page
      .getByRole("searchbox", { name: "Search keep requests", exact: true })
      .fill(data.secondTitle);
    await expect(secondRow).toBeVisible();
    await expect(secondRow.getByRole("checkbox")).toBeChecked();
    await expect(page.locator("[data-keep-selection-status]")).toContainText(
      "2 selected across pages",
    );
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    ).toBe(true);

    await page
      .getByRole("button", { name: "Decline selected", exact: true })
      .click();
    const dialog = page.getByRole("dialog", {
      name: "Review selected keep requests",
      exact: true,
    });
    await expect(dialog).toBeVisible();
    await expect(dialog).toContainText("Decline 2 selected requests?");
    const dialogBox = await dialog.boundingBox();
    expect(dialogBox.width).toBeLessThanOrEqual(data.width);
    await page.screenshot({ path: `/tmp/keep-bulk-${data.width}-light.png` });
    await page.evaluate(() => {
      document.documentElement.dataset.theme = "dark";
    });
    await page.screenshot({ path: `/tmp/keep-bulk-${data.width}-dark.png` });
    await page.evaluate(() => {
      document.documentElement.dataset.theme = "light";
    });
    const cancel = dialog.getByRole("button", { name: "Cancel", exact: true });
    const close = dialog.getByRole("button", {
      name: "Close dialog",
      exact: true,
    });
    const confirmButton = dialog.getByRole("button", {
      name: "Decline 2 requests",
      exact: true,
    });
    await cancel.focus();
    await page.keyboard.press("Tab");
    await expect(confirmButton).toBeFocused();
    await page.keyboard.press("Tab");
    await expect(close).toBeFocused();
    await page.keyboard.press("Shift+Tab");
    await expect(confirmButton).toBeFocused();
    await page.keyboard.press("Shift+Tab");
    await expect(cancel).toBeFocused();
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(
      page.getByRole("button", { name: "Decline selected", exact: true }),
    ).toBeFocused();

    await page
      .getByRole("button", { name: "Decline selected", exact: true })
      .click();
    const confirmed = page.getByRole("dialog", {
      name: "Review selected keep requests",
      exact: true,
    });
    await confirmed
      .getByRole("button", { name: "Decline 2 requests", exact: true })
      .click();
    await expect(confirmed.getByRole("alert")).toContainText(
      "nothing was changed",
    );
    await expect(confirmed).toContainText(
      "1 unaffected request remains selected",
    );
    expect(posts).toHaveLength(1);
    expect(posts[0].decision).toBe("declined");
    expect(posts[0].items.map((item) => item.id).sort()).toEqual(
      [data.firstId, data.secondId].sort(),
    );
    expect(
      posts[0].items.every(
        (item) =>
          item.expectedVersion >= 0 &&
          item.expectedPlanRevision > 0 &&
          item.expectedStatus === "pending",
      ),
    ).toBe(true);
    await confirmed
      .getByRole("button", { name: "Return to requests", exact: true })
      .click();
    await expect(secondRow.getByRole("checkbox")).not.toBeChecked();
    await expect(page.locator("[data-keep-selection-status]")).toContainText(
      "1 selected across pages",
    );
    await page
      .getByRole("button", { name: "Clear selection", exact: true })
      .click();
    await expect(page.locator("[data-keep-selection-status]")).toContainText(
      "0 selected across pages",
    );

    await secondRow.getByRole("checkbox").check();
    await page
      .getByRole("button", { name: "Decline selected", exact: true })
      .click();
    const finalDialog = page.getByRole("dialog", {
      name: "Review selected keep requests",
      exact: true,
    });
    await finalDialog
      .getByRole("button", { name: "Decline 1 request", exact: true })
      .click();
    await expect(finalDialog).toHaveCount(0);
    await expect(secondRow).toContainText("Declined");
    expect(posts).toHaveLength(2);
    expect(posts[1].items.map((item) => item.id)).toEqual([data.secondId]);
    expect(documents).toHaveLength(1);
    expect(errors).toHaveLength(0);
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    ).toBe(true);
    console.log(
      JSON.stringify({
        width: data.width,
        explicitIdsAcrossPagesAndSearch: true,
        versionedPayload: posts[0].items.every(
          (item) =>
            item.expectedVersion >= 0 &&
            item.expectedPlanRevision > 0 &&
            item.expectedStatus === "pending",
        ),
        conflictPosts: 1,
        explicitRetryPosts: 1,
        finalStatus: "declined",
        documentLoads: documents.length,
        conditions:
          "small synthetic Release Kestrel, normal admin login, light/dark modal captures; no SMTP/provider calls",
      }),
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error.stack || String(error));
  process.exitCode = 1;
});
