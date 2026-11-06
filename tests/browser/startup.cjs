const fs = require("node:fs");
const path = require("node:path");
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
    const page = await browser.newPage({
      viewport: { width: 390, height: 844 },
      reducedMotion: "reduce",
    });
    const errors = [];
    const dependent = [];
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("request", (request) => {
      const pathname = new URL(request.url()).pathname;
      if (
        pathname.startsWith("/api/v1/") &&
        !pathname.endsWith("/startup") &&
        !pathname.includes("/auth/")
      )
        dependent.push(pathname);
    });
    const base = process.env.LENSARR_TEST_URL;
    const artifacts = process.env.LENSARR_STARTUP_ARTIFACT_PATH;
    fs.mkdirSync(artifacts, { recursive: true });
    await page.goto(base);
    await expect(
      page.getByRole("heading", { name: "Preparing Lensarr", exact: true }),
    ).toBeVisible();
    await expect(page.getByLabel("Username", { exact: true })).toHaveCount(0);
    expect(dependent).toEqual([]);
    expect((await page.request.get(base + "/health")).status()).toBe(200);
    expect((await page.request.get(base + "/ready")).status()).toBe(503);
    await page.screenshot({
      path: path.join(artifacts, "preparing-sign-in.png"),
      fullPage: true,
    });
    await page.request.post(base + "/_startup-test/release/identity");
    const username = page.getByLabel("Username", { exact: true });
    const password = page.getByLabel("Password", { exact: true });
    await expect(username).toBeVisible();
    await username.fill("startup-admin");
    await password.fill("synthetic-startup-password");
    await password.focus();
    await password.evaluate((element) => {
      element.dataset.startupDraft = "retained";
    });
    await page.request.post(base + "/_startup-test/release/reporting");
    if (process.env.LENSARR_STARTUP_OUTCOME === "failed") {
      await expect(
        page
          .getByRole("alert")
          .getByText("Preparation could not finish", { exact: true }),
      ).toBeVisible();
      await page
        .getByRole("button", { name: "Check again", exact: true })
        .click();
      await expect(username).toHaveValue("startup-admin");
      await expect(password).toHaveValue("synthetic-startup-password");
      await expect(page.locator("body")).not.toContainText(
        "synthetic-private-startup-sentinel",
      );
      expect((await page.request.get(base + "/ready")).status()).toBe(503);
      await page.screenshot({
        path: path.join(artifacts, "preparation-failed.png"),
        fullPage: true,
      });
    } else {
      await expect(
        page.getByText("Checking unfinished work", { exact: true }),
      ).toBeVisible();
      await expect(username).toHaveValue("startup-admin");
      await expect(password).toHaveValue("synthetic-startup-password");
      await expect(password).toHaveAttribute("data-startup-draft", "retained");
      await expect(password).toBeFocused();
      expect(dependent).toEqual([]);
      await page.screenshot({
        path: path.join(artifacts, "sign-in-during-preparation.png"),
        fullPage: true,
      });
      await page
        .getByRole("button", { name: "Create workspace", exact: true })
        .click();
      await expect(
        page.getByRole("heading", { name: "Preparing Lensarr", exact: true }),
      ).toBeVisible();
      expect(dependent).toEqual([]);
      await page.request.post(base + "/_startup-test/release/all");
      await expect(
        page.getByRole("heading", {
          name: "A clearer view of your library",
          exact: true,
        }),
      ).toBeVisible();
      expect((await page.request.get(base + "/ready")).status()).toBe(200);
    }
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth <= innerWidth,
      ),
    ).toBe(true);
    expect(errors).toEqual([]);
    console.log(
      "Startup browser passed: public preparation, early sign-in, retained inputs/focus, no premature feature requests, safe terminal state.",
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
