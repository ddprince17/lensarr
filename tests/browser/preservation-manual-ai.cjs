const {
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");

module.exports = async function verifyManualPreservationAi(page) {
  const dialog = page.getByRole("dialog");
  let providerCalls = 0;
  const connected = "**/api/v1/exceptions/**/ai-draft";
  await page.route(connected, (route) => {
    providerCalls++;
    return route.abort();
  });

  async function prepare() {
    await dialog
      .getByRole("button", { name: "Use another AI", exact: true })
      .click();
    await dialog
      .getByRole("button", { name: "Prepare prompt", exact: true })
      .click();
    await dialog.getByText("View prompt to copy", { exact: true }).click();
    const text = await dialog
      .getByRole("textbox", { name: "Complete AI prompt", exact: true })
      .inputValue();
    const schema = JSON.parse(
      text
        .split("Required response schema:\n")[1]
        .split("\n\nInput data:\n")[0],
    );
    const data = JSON.parse(text.split("\n\nInput data:\n")[1]);
    return {
      data,
      requestId: schema.properties.requestId.enum[0],
      part: schema.properties.part.enum[0],
    };
  }
  async function remove(name) {
    const row = page.getByRole("row").filter({ hasText: name });
    await row.getByRole("button", { name: "Remove", exact: true }).click();
    await page
      .getByLabel("Type REMOVE RULE to confirm", { exact: true })
      .fill("REMOVE RULE");
    await page.getByRole("button", { name: "Confirm", exact: true }).click();
    await expect(dialog).not.toBeVisible();
  }

  try {
    await page
      .getByRole("button", { name: "Add preservation rule", exact: true })
      .click();
    await dialog
      .getByLabel("Rule name", { exact: true })
      .fill("Copy paste metadata fixture");
    await dialog
      .getByRole("button", { name: "AI metadata rule", exact: true })
      .click();
    await dialog
      .getByLabel("What should be kept?", { exact: true })
      .fill("Preserve movies with Family metadata");
    const ruleContext = await prepare();
    const genre = ruleContext.data.vocabulary.genres.includes("Family")
      ? "Family"
      : ruleContext.data.vocabulary.genres[0];
    const aiResponse = dialog.getByRole("textbox", {
      name: "AI response",
      exact: true,
    });
    await aiResponse.fill("{}");
    await dialog
      .getByRole("button", { name: "Review response", exact: true })
      .click();
    await expect(dialog.getByRole("alert")).toContainText("requested format");
    const metadataReply = {
      requestId: ruleContext.requestId,
      part: ruleContext.part,
      result: {
        rule: {
          match: "all",
          genres: [genre],
          tags: [],
          collections: [],
          ratings: [],
          libraryIds: [],
          kinds: ["movie"],
        },
        explanation: "Imported genre metadata only.",
        unresolvedTerms: ["Audience suitability needs review."],
      },
    };
    await aiResponse.fill(
      "```json\n" + JSON.stringify(metadataReply) + "\n```",
    );
    await dialog
      .getByRole("button", { name: "Review response", exact: true })
      .click();
    await expect(dialog.locator(".rule-expression-summary")).toContainText(
      `Genre: ${genre}`,
    );
    await expect(
      dialog.getByText("Imported genre metadata only.", { exact: false }),
    ).toBeVisible();
    await expect(
      dialog.getByText(/Needs review: Audience suitability/),
    ).toBeVisible();
    await expect(
      dialog.getByText(/titles in the current preview/),
    ).not.toHaveText("0 titles in the current preview");
    await page.setViewportSize({ width: 390, height: 844 });
    const bounds = await dialog.evaluate((element) => ({
      width: element.scrollWidth,
      visible: element.clientWidth,
    }));
    expect(bounds.width).toBeLessThanOrEqual(bounds.visible + 1);
    await page.setViewportSize({ width: 1440, height: 1100 });
    await dialog
      .getByLabel("Expiration date", { exact: true })
      .fill("2027-12-01");
    await dialog
      .getByRole("button", { name: "Save reviewed exception", exact: true })
      .click();
    await expect(dialog).not.toBeVisible();
    await remove("Copy paste metadata fixture");

    await page
      .getByRole("button", { name: "Add preservation rule", exact: true })
      .click();
    await dialog
      .getByRole("button", { name: "Individual titles", exact: true })
      .click();
    await dialog
      .getByText("Suggest individual titles with AI", { exact: true })
      .click();
    await dialog
      .getByLabel("Which titles should be preserved?", { exact: true })
      .fill("Suggest family titles for review");
    const titleContext = await prepare();
    const choices = titleContext.data.catalog.slice(0, 3);
    const titleReply = {
      requestId: titleContext.requestId,
      part: titleContext.part,
      result: {
        selections: choices.map((title) => ({
          candidateIndex: title.candidateIndex,
          reason: "Review imported metadata.",
        })),
        explanation: "Title suggestions need review.",
        unresolvedTerms: ["Audience suitability needs review."],
      },
    };
    await dialog
      .getByRole("textbox", { name: "AI response", exact: true })
      .fill(JSON.stringify(titleReply));
    await dialog
      .getByRole("button", { name: "Review response", exact: true })
      .click();
    const proposal = dialog.getByRole("region", {
      name: "AI title suggestions",
      exact: true,
    });
    await expect(proposal).toContainText("3 suggested titles");
    await expect(
      dialog.getByRole("list", {
        name: "Selected preservation titles",
        exact: true,
      }),
    ).toHaveCount(0);
    await proposal
      .getByRole("checkbox", {
        name: `Add suggested title ${choices[1].title}`,
        exact: true,
      })
      .uncheck();
    await proposal
      .getByRole("button", {
        name: "Add selected suggestions (2)",
        exact: true,
      })
      .click();
    await expect(
      dialog
        .getByRole("list", {
          name: "Selected preservation titles",
          exact: true,
        })
        .locator("li"),
    ).toHaveCount(2);
    const saveTitles = dialog.getByRole("button", {
      name: "Save reviewed exception",
      exact: true,
    });
    const ruleName = dialog.getByLabel("Rule name", { exact: true });
    await expect(ruleName).toHaveValue("");
    await expect(saveTitles).toBeDisabled();
    await page.setViewportSize({ width: 390, height: 844 });
    await saveTitles.scrollIntoViewIfNeeded();
    await expect(dialog.locator("#preservation-save-help")).toContainText(
      "Enter a rule name before saving.",
    );
    await expect(saveTitles).toHaveAttribute(
      "aria-describedby",
      "preservation-save-help",
    );
    await dialog
      .getByRole("button", { name: "Enter rule name", exact: true })
      .click();
    await expect(ruleName).toBeFocused();
    await ruleName.fill("   ");
    await expect(saveTitles).toBeDisabled();
    await ruleName.fill("Copy paste titles fixture");
    await expect(saveTitles).toBeEnabled();
    await expect(dialog.locator("#preservation-save-help")).toHaveCount(0);
    await expect(
      dialog
        .getByRole("list", {
          name: "Selected preservation titles",
          exact: true,
        })
        .locator("li"),
    ).toHaveCount(2);
    await dialog
      .getByRole("button", { name: "Save reviewed exception", exact: true })
      .click();
    await expect(dialog).not.toBeVisible();
    await expect(
      page.getByRole("row").filter({ hasText: "Copy paste titles fixture" }),
    ).toContainText("2 individual titles");
    await remove("Copy paste titles fixture");
    await page.setViewportSize({ width: 1440, height: 1100 });

    const titles = (
      await (
        await page.request.get(
          new URL("/api/v1/exceptions/titles?pageSize=24", page.url()).href,
        )
      ).json()
    ).items;
    const exportParts = "**/api/v1/exceptions/titles/ai-prompts";
    const importPart = "**/api/v1/exceptions/titles/ai-import";
    await page.route(exportParts, (route) =>
      route.fulfill({
        status: 200,
        json: {
          requestId: "batch-fixture",
          prompts: ["Fixture prompt one", "Fixture prompt two"],
          catalogCount: titles.length,
        },
      }),
    );
    await page.route(importPart, (route) => {
      const input = route.request().postDataJSON();
      expect(input.requestId).toBe("batch-fixture");
      expect(input.part).toBeGreaterThanOrEqual(1);
      expect(input.part).toBeLessThanOrEqual(2);
      return route.fulfill({
        status: 200,
        json: {
          items: [
            {
              title: titles[input.part - 1],
              reason: "Review metadata for this part.",
            },
          ],
          explanation: `Reviewed part ${input.part}.`,
          unresolvedTerms: ["Audience needs review."],
          catalogCount: titles.length,
        },
      });
    });
    try {
      await page
        .getByRole("button", { name: "Add preservation rule", exact: true })
        .click();
      await dialog
        .getByRole("button", { name: "Individual titles", exact: true })
        .click();
      await dialog
        .getByText("Suggest individual titles with AI", { exact: true })
        .click();
      await dialog
        .getByLabel("Which titles should be preserved?", { exact: true })
        .fill("Review every catalogue part");
      await dialog
        .getByRole("button", { name: "Prepare prompt", exact: true })
        .click();
      await dialog
        .getByRole("textbox", { name: "AI response for part 1", exact: true })
        .fill("Fixture first reply");
      await dialog
        .getByRole("button", {
          name: "Validate reply for this part",
          exact: true,
        })
        .click();
      await expect(dialog.getByText(/1 of 2 replies validated/)).toBeVisible();
      await expect(
        dialog.getByRole("region", {
          name: "AI title suggestions",
          exact: true,
        }),
      ).toHaveCount(0);
      await dialog
        .getByRole("combobox", { name: "Prompt part", exact: true })
        .selectOption("1");
      await dialog
        .getByRole("textbox", { name: "AI response for part 2", exact: true })
        .fill("Fixture second reply");
      await dialog
        .getByRole("button", {
          name: "Validate reply for this part",
          exact: true,
        })
        .click();
      await expect(
        dialog.getByRole("region", {
          name: "AI title suggestions",
          exact: true,
        }),
      ).toContainText("2 suggested titles");
      await dialog
        .getByRole("button", { name: "Previous part", exact: true })
        .click();
      const firstReply = dialog.getByRole("textbox", {
        name: "AI response for part 1",
        exact: true,
      });
      await expect(firstReply).toHaveValue("Fixture first reply");
      await firstReply.fill("Edited first reply");
      await expect(
        dialog.getByRole("region", {
          name: "AI title suggestions",
          exact: true,
        }),
      ).toHaveCount(0);
      await expect(dialog.getByText(/1 of 2 replies validated/)).toBeVisible();
      await dialog
        .getByRole("button", {
          name: "Validate reply for this part",
          exact: true,
        })
        .click();
      await expect(
        dialog.getByRole("region", {
          name: "AI title suggestions",
          exact: true,
        }),
      ).toContainText("2 suggested titles");
      await dialog.getByRole("button", { name: "Cancel", exact: true }).click();
      await expect(dialog).not.toBeVisible();
    } finally {
      await page.unroute(exportParts);
      await page.unroute(importPart);
    }
    expect(providerCalls).toBe(0);
  } finally {
    await page.unroute(connected);
    await page.setViewportSize({ width: 1440, height: 1100 });
  }
};
