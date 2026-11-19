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
      viewport: { width: 1440, height: 900 },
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
    const ownerRequests = [];
    let documents = 0;
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("request", (request) => {
      if (request.resourceType() === "document") documents++;
      if (new URL(request.url()).pathname.endsWith("/cleanup/ownership/plans"))
        ownerRequests.push(request.url());
    });
    await page.goto(`${data.origin}/#cleanup`);
    const candidates = page.getByRole("region", {
      name: "Cleanup candidates",
      exact: true,
    });
    await page
      .getByRole("checkbox", {
        name: "Include never-played titles",
        exact: true,
      })
      .check();
    await page
      .getByRole("button", { name: "Refresh preview", exact: true })
      .click();
    await candidates
      .getByLabel("Show ineligible titles", { exact: true })
      .check();
    const search = candidates.getByLabel("Search cleanup titles", {
      exact: true,
    });
    await search.fill(data.itemTitle);
    const row = candidates.locator(`[data-scope="${data.itemKey}"]`);
    await expect(row).toContainText("Already in 2 active plans");
    await expect(
      row.getByRole("link", {
        name: "Open plan: Current plan one",
        exact: true,
      }),
    ).toBeVisible();
    await expect(
      row.locator(':scope > .tv-browser-row input[type="checkbox"]'),
    ).toBeDisabled();
    const ownerList = row.locator("cleanup-plan-owners");
    await expect(
      ownerList.getByText("View all 2 active plans", { exact: true }),
    ).toBeVisible();
    const ownerPage = page.waitForResponse(
      (response) =>
        new URL(response.url()).pathname.endsWith("/cleanup/ownership/plans") &&
        response.status() === 200,
    );
    await ownerList
      .getByText("View all 2 active plans", { exact: true })
      .click();
    const response = await ownerPage;
    const request = new URL(response.url());
    expect(request.searchParams.get("itemKey")).toBe(data.itemKey);
    expect(request.searchParams.get("pageSize")).toBe("25");
    expect(request.searchParams.has("libraryIds")).toBe(false);
    await expect(
      ownerList.getByRole("link", { name: "Current plan one", exact: true }),
    ).toBeVisible();
    await expect(
      ownerList.getByRole("link", { name: "Current plan two", exact: true }),
    ).toBeVisible();

    for (const width of [1440, 390, 320]) {
      await page.setViewportSize({ width, height: 844 });
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= innerWidth,
        ),
      ).toBe(true);
      await expect(row).toContainText("Already in 2 active plans");
      await expect(
        ownerList.getByRole("link", { name: "Current plan one", exact: true }),
      ).toBeVisible();
    }

    await row
      .getByRole("link", { name: "Open plan: Current plan one", exact: true })
      .click();
    await expect(page.getByLabel("Search active plans")).toHaveValue(
      "Current plan one",
    );
    await expect(
      page.getByRole("article").filter({ hasText: "Current plan one" }),
    ).toBeVisible();
    expect(documents).toBe(1);
    expect(ownerRequests).toHaveLength(1);
    expect(errors).toEqual([]);
    console.log(
      JSON.stringify({
        renderedOwnerCount: 2,
        pageSize: 25,
        ownerRequests: ownerRequests.length,
        documentNavigations: documents,
        widths: [1440, 390, 320],
        noHorizontalOverflow: true,
      }),
    );
    await context.close();
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(
    String(error.stack || error).replace(/[A-Za-z0-9_-]{43}/g, "[private]"),
  );
  process.exitCode = 1;
});
