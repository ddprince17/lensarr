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
          username: "preservation-admin",
          password: "synthetic-history-password",
        },
      },
    );
    expect(login.status()).toBe(200);
    const page = await context.newPage();
    const requests = [];
    const responses = [];
    const errors = [];
    page.on("pageerror", (error) => errors.push(error.name));
    page.on("request", (request) => {
      if (new URL(request.url()).pathname.startsWith("/api/"))
        requests.push(request);
    });
    page.on("response", (response) => {
      if (new URL(response.url()).pathname.startsWith("/api/v1/exceptions"))
        responses.push(response);
    });
    const start = performance.now();
    await page.goto(`${data.origin}/#exceptions`);
    await expect(
      page.getByRole("table", { name: "Preservation rules" }),
    ).toBeVisible();
    await page.waitForFunction(
      () => !document.querySelector("lensarr-app").loading,
    );
    const initialMs = performance.now() - start;
    const initialRequests = requests.length;
    const filterStart = performance.now();
    const filtered = page.waitForResponse(
      (response) =>
        new URL(response.url()).searchParams.get("search") ===
        "Latency target exception",
    );
    await page
      .getByRole("searchbox", { name: "Search preservation rules" })
      .fill("Latency target exception");
    await filtered;
    const row = page
      .getByRole("row")
      .filter({ hasText: "Latency target exception" });
    await expect(row).toHaveCount(1);
    const filterMs = performance.now() - filterStart;
    await row.getByRole("button", { name: "Remove", exact: true }).click();
    const dialog = page.getByRole("dialog");
    await dialog.getByLabel("Type REMOVE RULE to confirm").fill("REMOVE RULE");
    const before = requests.length;
    const removalStart = performance.now();
    const deletedResponse = page.waitForResponse(
      (response) =>
        response.request().method() === "DELETE" && response.status() === 200,
    );
    await dialog.getByRole("button", { name: "Confirm", exact: true }).click();
    await deletedResponse;
    await page.waitForFunction(() => {
      const app = document.querySelector("lensarr-app");
      return !app.loading && !app.busy && !app.modal;
    });
    await expect(row).toHaveCount(0);
    const removalMs = performance.now() - removalStart;
    const removalRequests = requests
      .slice(before)
      .map((request) => ({
        method: request.method(),
        path: new URL(request.url()).pathname,
      }));
    expect(
      removalRequests.filter((request) => request.method === "DELETE"),
    ).toHaveLength(1);
    expect(
      removalRequests.filter(
        (request) => request.path === "/api/v1/exceptions",
      ),
    ).toHaveLength(1);
    expect(
      removalRequests.filter(
        (request) => request.path === "/api/v1/exceptions/vocabulary",
      ),
    ).toHaveLength(1);
    expect(errors).toEqual([]);
    expect(initialMs).toBeLessThan(1000);
    expect(filterMs).toBeLessThan(1000);
    expect(removalMs).toBeLessThan(1000);
    const deleted = responses.find(
      (response) => response.request().method() === "DELETE",
    );
    const timing = deleted.request().timing();
    console.log(
      JSON.stringify({
        width: data.width,
        cachedSyntheticInventory: data.cachedSyntheticInventory,
        initialMs,
        initialApiRequests: initialRequests,
        filterMs,
        removalMs,
        removalRequests,
        deleteRequestToResponseEndMs: timing.responseEnd - timing.requestStart,
        deleteResponseDecodedBytes: (await deleted.body()).length,
        serverAndSerializationNotSeparatelyMeasured: true,
      }),
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
