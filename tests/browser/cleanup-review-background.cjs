const {
  chromium,
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");
const fs = require("node:fs");
const path = require("node:path");

(async () => {
  const browser = await chromium.launch({
    executablePath: process.env.LENSARR_CHROME_PATH || "/usr/bin/google-chrome",
    headless: true,
    args: ["--no-sandbox"],
  });
  try {
    const page = await browser.newPage({
      viewport: { width: 1440, height: 1000 },
    });
    const errors = [];
    const reviewRequests = [];
    const reviewResponses = [];
    page.on("pageerror", (error) => errors.push(error.message));
    page.on("request", (request) => {
      const url = new URL(request.url());
      if (url.pathname.includes("/cleanup/batches/ready/review")) {
        reviewRequests.push({
          method: request.method(),
          path: url.pathname,
          body: request.method() === "POST" ? request.postDataJSON() : null,
        });
      }
    });
    page.on("response", async (response) => {
      const url = new URL(response.url());
      if (url.pathname.endsWith("/cleanup/batches/ready/review")) {
        try {
          reviewResponses.push(await response.json());
        } catch {
          reviewResponses.push(null);
        }
      }
    });

    const origin = process.env.LENSARR_TEST_URL;
    const screenshotDirectory =
      process.env.LENSARR_REVIEW_SCREENSHOT_DIR ||
      "/tmp/lensarr-cleanup-review";
    fs.mkdirSync(screenshotDirectory, { recursive: true });
    await page.goto(origin);
    await page.getByLabel("Username", { exact: true }).fill("notice-admin");
    await page
      .getByLabel("Password", { exact: true })
      .fill("notice-test-password-123");
    await page.getByRole("button", { name: "Sign in", exact: true }).click();
    await page.goto(origin + "/#cleanup");
    await page
      .getByRole("button", { name: "Active plans 1", exact: true })
      .click();
    const open = page.getByRole("button", {
      name: "Review deletion",
      exact: true,
    });
    await expect(open).toBeVisible();
    await open.click();

    const dialog = page.getByRole("dialog", {
      name: "Final cleanup review",
      exact: true,
    });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByText("30 of 30", { exact: false })).toBeVisible();
    await expect(
      dialog.getByText(
        "Confirmation applies to every eligible title across all pages of this plan.",
        { exact: false },
      ),
    ).toBeVisible();
    const rows = dialog.locator(".cleanup-review-row");
    await expect(rows).toHaveCount(25);
    await expect(
      dialog.getByRole("button", {
        name: "Delete all eligible titles",
        exact: true,
      }),
    ).toBeDisabled();

    await page.getByLabel("Theme", { exact: true }).selectOption("light");
    await page.screenshot({
      path: path.join(screenshotDirectory, "review-1440-light.png"),
    });
    await page.getByLabel("Theme", { exact: true }).selectOption("dark");
    await page.screenshot({
      path: path.join(screenshotDirectory, "review-1440-dark.png"),
    });

    const close = dialog.getByRole("button", {
      name: "Close dialog",
      exact: true,
    });
    await close.focus();
    await expect
      .poll(() =>
        close.evaluate((element) => document.activeElement === element),
      )
      .toBe(true);
    await page.keyboard.press("Shift+Tab");
    await expect(
      dialog.getByRole("button", { name: "Refresh checks", exact: true }),
    ).toBeFocused();
    await page.keyboard.press("Tab");
    await expect(close).toBeFocused();
    await page.keyboard.press("Shift+Tab");

    await dialog
      .getByRole("button", {
        name: "Review details for Synthetic 000",
        exact: true,
      })
      .click();
    await expect(dialog.getByText("through Plex")).toBeVisible();
    const fileButton = dialog.getByRole("button", {
      name: "Review 30 file paths",
      exact: true,
    });
    await fileButton.click();
    await expect(
      dialog.getByText("/movies/0-0-0.mkv", { exact: true }),
    ).toBeVisible();
    const fileRows = dialog.locator(".cleanup-review-files li");
    await expect(fileRows).toHaveCount(25);
    await dialog
      .getByLabel("Reviewed files pages")
      .getByRole("button", { name: "Next", exact: true })
      .click();
    await expect(fileRows).toHaveCount(5);

    await dialog
      .getByRole("navigation", { name: "Review title pages" })
      .getByRole("button", { name: "Next", exact: true })
      .click();
    await expect(rows).toHaveCount(5);
    await expect(rows.first()).toContainText("Synthetic 025");
    await dialog
      .getByRole("navigation", { name: "Review title pages" })
      .getByRole("button", { name: "Previous", exact: true })
      .click();
    await expect(rows).toHaveCount(25);

    await dialog.locator("#cleanup-delete-confirmation").fill("DELETE MEDIA");
    await expect(
      dialog.getByRole("button", {
        name: "Delete all eligible titles",
        exact: true,
      }),
    ).toBeEnabled();
    const footerSamples = [];
    const captureFooter = async (stateName, disabled) => {
      for (const viewport of [
        { width: 1440, height: 1000 },
        { width: 390, height: 844 },
        { width: 320, height: 720 },
      ]) {
        await page.setViewportSize(viewport);
        await page.mouse.move(0, 0);
        await page.evaluate(
          () =>
            new Promise((resolve) =>
              requestAnimationFrame(() => requestAnimationFrame(resolve)),
            ),
        );
        const sample = await dialog.evaluate((element) => {
          const buttons = [
            ...element.querySelectorAll(".cleanup-review-actions button"),
          ].map((button) => {
            const box = button.getBoundingClientRect();
            const style = getComputedStyle(button);
            const label =
              button.querySelector(
                ".cleanup-review-label > span:not([aria-hidden])",
              ) ?? button;
            const range = document.createRange();
            range.selectNodeContents(label);
            const text = range.getBoundingClientRect();
            return {
              textFits:
                text.left >= box.left - 0.5 && text.right <= box.right + 0.5,
              x: box.x,
              y: box.y,
              width: box.width,
              height: box.height,
              disabled: button.disabled,
              busy: button.getAttribute("aria-busy"),
              style: [
                style.fontSize,
                style.fontWeight,
                style.lineHeight,
                style.padding,
                style.borderWidth,
                style.borderRadius,
                style.display,
                style.color,
                style.backgroundColor,
                style.borderColor,
              ],
            };
          });
          const badge = element
            .querySelector(".cleanup-review-overview-heading > .tag")
            .getBoundingClientRect();
          return {
            buttons,
            badgeWidth: badge.width,
            overflow:
              element.scrollWidth > element.clientWidth ||
              document.documentElement.scrollWidth > innerWidth,
          };
        });
        expect(sample.buttons.map((button) => button.disabled)).toEqual(
          disabled,
        );
        expect(sample.buttons[1].busy).toBe(String(disabled[1]));
        expect(sample.overflow).toBe(false);
        for (let index = 0; index < sample.buttons.length; index++) {
          const button = sample.buttons[index];
          expect(button.textFits).toBe(true);
          expect(button.width).toBeGreaterThan(0);
          expect(button.height).toBeGreaterThanOrEqual(38);
          expect(button.x).toBeGreaterThanOrEqual(0);
          expect(button.x + button.width).toBeLessThanOrEqual(viewport.width);
          expect(button.y + button.height).toBeLessThanOrEqual(viewport.height);
          for (const other of sample.buttons.slice(index + 1)) {
            expect(
              button.x + button.width <= other.x + 0.5 ||
                other.x + other.width <= button.x + 0.5 ||
                button.y + button.height <= other.y + 0.5 ||
                other.y + other.height <= button.y + 0.5,
            ).toBe(true);
          }
        }
        const reference = footerSamples.find(
          (item) => item.width === viewport.width,
        );
        let maxMovement = 0;
        if (reference) {
          for (let index = 0; index < sample.buttons.length; index++) {
            const button = sample.buttons[index];
            const before = reference.buttons[index];
            maxMovement = Math.max(
              maxMovement,
              ...["x", "y", "width", "height"].map((key) =>
                Math.abs(button[key] - before[key]),
              ),
            );
            expect(button.style).toEqual(before.style);
          }
          maxMovement = Math.max(
            maxMovement,
            Math.abs(sample.badgeWidth - reference.badgeWidth),
          );
          expect(maxMovement).toBeLessThanOrEqual(0.5);
        }
        if (stateName.endsWith("-render")) {
          await expect(
            dialog.getByRole("button", { name: "Back to plan", exact: true }),
          ).toBeFocused();
        }
        footerSamples.push({
          state: stateName,
          width: viewport.width,
          ...sample,
          maxMovement,
        });
      }
      await page.setViewportSize({ width: 1440, height: 1000 });
    };
    await captureFooter("current", [false, false, false]);
    const reviewRoute = "**/api/v1/cleanup/batches/ready/review";
    let failNextRefresh = true;
    let holdNextRefresh = true;
    let releaseHeldRefresh;
    await page.route(reviewRoute, async (route) => {
      if (
        failNextRefresh &&
        route.request().method() === "POST" &&
        route.request().postDataJSON().refresh
      ) {
        failNextRefresh = false;
        await route.abort();
        return;
      }
      if (
        holdNextRefresh &&
        route.request().method() === "POST" &&
        route.request().postDataJSON().refresh
      ) {
        holdNextRefresh = false;
        await new Promise((resolve) => {
          releaseHeldRefresh = resolve;
        });
      }
      await route.continue();
    });
    const refresh = dialog.getByRole("button", {
      name: "Refresh checks",
      exact: true,
    });
    await refresh.click();
    await expect(dialog.getByRole("alert")).toBeVisible();
    await expect(dialog.getByText("Stale review", { exact: true })).toBeVisible();
    await expect(dialog.locator("#cleanup-delete-confirmation")).toBeDisabled();
    await expect(rows).toHaveCount(25);
    await expect(
      dialog.getByRole("button", {
        name: "Delete all eligible titles",
        exact: true,
      }),
    ).toBeDisabled();
    await captureFooter("stale", [false, false, true]);
    const retry = dialog.locator(".cleanup-review-actions button").nth(1);
    await retry.click();
    await expect(retry).toBeDisabled();
    await retry.evaluate((element) =>
      element.dispatchEvent(new MouseEvent("click", { bubbles: true })),
    );
    await expect.poll(() => releaseHeldRefresh !== undefined).toBe(true);
    await captureFooter("held-refresh", [false, true, true]);
    const heldStatus = await dialog
      .locator("cleanup-execution-review")
      .evaluate((element) => ({ ...element.controller.state.reviewStatus }));
    await dialog
      .getByRole("button", { name: "Back to plan", exact: true })
      .focus();
    // Render-only status/count probes reuse the held request; no worker or provider is invoked.
    for (const status of ["queued", "running", "current"]) {
      await dialog
        .locator("cleanup-execution-review")
        .evaluate((element, value) => {
          element.controller.state.reviewLoading = false;
          element.controller.state.reviewStatus = {
            ...element.controller.state.reviewStatus,
            status: value,
            stale: false,
            canConfirm: value === "current",
            eligibleCount: value === "current" ? 441 : 0,
            totalCount: 441,
          };
        }, status);
      await captureFooter(status + "-render", [
        false,
        status !== "current",
        true,
      ]);
    }
    await dialog
      .locator("cleanup-execution-review")
      .evaluate((element, status) => {
        element.controller.state.reviewStatus = status;
        element.controller.state.reviewLoading = true;
      }, heldStatus);
    releaseHeldRefresh();
    await expect(
      dialog.getByText("Checking…", { exact: true }),
    ).toBeVisible();
    await page.unroute(reviewRoute);
    await expect(rows).toHaveCount(25);
    await expect(rows.first()).toContainText("Previously eligible");
    await expect(dialog.locator("#cleanup-delete-confirmation")).toBeDisabled();
    await expect(
      dialog.getByRole("button", {
        name: "Delete all eligible titles",
        exact: true,
      }),
    ).toBeDisabled();
    await expect(dialog.locator("#cleanup-delete-confirmation")).toHaveValue(
      "",
    );
    const refreshRequest = reviewRequests.filter(
      (request) => request.method === "POST",
    );
    expect(refreshRequest).toHaveLength(3);
    expect(refreshRequest[0].body.refresh).toBe(false);
    expect(refreshRequest[1].body.refresh).toBe(true);
    expect(refreshRequest[2].body.refresh).toBe(true);
    expect(refreshRequest[2].body.lastSeenGeneration).toBeGreaterThan(0);

    for (const viewport of [
      { width: 390, height: 844 },
      { width: 320, height: 720 },
    ]) {
      await page.setViewportSize(viewport);
      const box = await dialog.boundingBox();
      expect(box.x).toBeGreaterThanOrEqual(0);
      expect(box.x + box.width).toBeLessThanOrEqual(viewport.width);
      expect(
        await page.evaluate(
          () => document.documentElement.scrollWidth <= innerWidth,
        ),
      ).toBe(true);
      await expect(
        dialog.getByRole("button", {
          name: "Delete all eligible titles",
          exact: true,
        }),
      ).toBeVisible();
      await expect(
        dialog.locator("#cleanup-delete-confirmation"),
      ).toBeVisible();
      await dialog.locator(".cleanup-review-items").evaluate((element) => {
        element.scrollTop = 0;
      });
      await page.screenshot({
        path: path.join(
          screenshotDirectory,
          `review-${viewport.width}-dark.png`,
        ),
      });
    }

    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    await expect(open).toBeFocused();
    const reusedGeneration = reviewResponses.at(-1)?.requestedGeneration;
    await open.click();
    await expect(dialog).toBeVisible();
    await expect(
      dialog.getByText("Checking…", { exact: true }),
    ).toBeVisible();
    await expect(rows.first()).toContainText("Previously eligible");
    await expect
      .poll(
        () =>
          reviewRequests.filter((request) => request.method === "POST").length,
      )
      .toBe(4);
    const reopened = reviewRequests.filter(
      (request) => request.method === "POST",
    )[3];
    expect(reopened.body.refresh).toBe(false);
    await expect(dialog.locator(".cleanup-review-items")).toBeVisible();
    expect(reviewResponses.at(-1)?.requestedGeneration).toBe(reusedGeneration);
    await page.keyboard.press("Escape");
    await expect(dialog).toHaveCount(0);
    expect(
      reviewRequests.filter((request) => request.method === "POST"),
    ).toHaveLength(4);
    expect(
      reviewRequests.filter((request) => request.path.endsWith("/actions")),
    ).toHaveLength(1);
    expect(
      reviewRequests.filter((request) => request.path.endsWith("/files")),
    ).toHaveLength(2);
    expect(
      reviewRequests.filter((request) => request.path.endsWith("/items")),
    ).toHaveLength(4);
    expect(
      reviewRequests.filter((request) => request.path.endsWith("/status"))
        .length,
    ).toBeLessThanOrEqual(1);
    expect(errors).toEqual([]);
    console.log(
      JSON.stringify({
        viewports: [1440, 390, 320],
        footerSamples,
        rowsPerPage: 25,
        staleRowsRetained: 25,
        reviewRequests: reviewRequests.length,
        reopenReusedGeneration: reusedGeneration,
      }),
    );
  } finally {
    await browser.close();
  }
})().catch((error) => {
  console.error(error);
  process.exitCode = 1;
});
