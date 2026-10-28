const {
  expect,
} = require("../../src/DavidHome.Lensarr/Frontend/node_modules/@playwright/test");

module.exports = async function verifySmtpSettings(page) {
  const tests = [];
  const saves = [];
  let fail = false;
  let release;
  const pending = new Promise((resolve) => {
    release = resolve;
  });
  const testRoute = async (route) => {
    tests.push(route.request().postDataJSON());
    await pending;
    await route.fulfill({
      status: fail ? 502 : 200,
      json: fail
        ? { error: "SMTP connection, authentication or submission failed." }
        : {
            message:
              "The SMTP server accepted the test email. Check the recipient's inbox.",
          },
    });
  };
  const settingsRoute = async (route) => {
    if (route.request().method() !== "PUT") return route.continue();
    const settings = route.request().postDataJSON();
    saves.push(settings);
    const { password, ...smtp } = settings.smtp;
    await route.fulfill({
      json: {
        ...settings,
        smtp: { ...smtp, hasPassword: !!password || smtp.hasPassword },
      },
    });
  };
  await page.route("**/api/v1/settings/smtp/test", testRoute);
  await page.route("**/api/v1/settings", settingsRoute);
  try {
    await page
      .getByRole("button", { name: "Reporting & email", exact: true })
      .click();
    await expect(
      page.getByRole("heading", { name: "Test email delivery", exact: true }),
    ).toBeVisible();
    await page
      .getByLabel("SMTP host", { exact: true })
      .fill("smtp.draft.example.test");
    await page.getByLabel("SMTP port", { exact: true }).fill("465");
    await page
      .getByLabel("Transport security", { exact: true })
      .selectOption("ssl");
    await page.getByLabel("SMTP username", { exact: true }).fill("draft-user");
    await page
      .getByLabel("SMTP password", { exact: true })
      .fill("draft-password");
    await page
      .getByLabel("Sender email", { exact: true })
      .fill("sender@example.test");
    await page.getByLabel("Sender name", { exact: true }).fill("Draft sender");
    const recipient = page.getByLabel("Test recipient email", { exact: true });
    const send = page.getByRole("button", {
      name: "Send test email",
      exact: true,
    });
    await send.click();
    expect(tests).toHaveLength(0);
    await recipient.fill("invalid-email");
    await send.click();
    expect(tests).toHaveLength(0);
    await recipient.fill("recipient@example.test");
    await expect(page.getByLabel("SMTP password", { exact: true })).toHaveValue(
      "draft-password",
    );
    await send.click();
    await expect(
      page.getByRole("button", { name: "Sending test email…", exact: true }),
    ).toBeDisabled();
    await expect(
      page.getByRole("button", {
        name: "Save reporting settings",
        exact: true,
      }),
    ).toBeDisabled();
    expect(tests).toHaveLength(1);
    expect(tests[0]).toMatchObject({
      recipient: "recipient@example.test",
      smtp: {
        host: "smtp.draft.example.test",
        port: 465,
        security: "ssl",
        username: "draft-user",
        password: "draft-password",
        fromAddress: "sender@example.test",
        fromName: "Draft sender",
      },
    });
    expect(saves).toHaveLength(0);
    release();
    await expect(
      page.getByText(
        "The SMTP server accepted the test email. Check the recipient's inbox.",
        { exact: true },
      ),
    ).toBeVisible();
    await expect(send).toBeEnabled();
    fail = true;
    await send.click();
    await expect(page.getByRole("alert")).toContainText(
      "SMTP connection, authentication or submission failed.",
    );
    await expect(send).toBeEnabled();
    await expect(page.getByLabel("SMTP password", { exact: true })).toHaveValue(
      "draft-password",
    );
    await expect(recipient).toHaveValue("recipient@example.test");
    expect(saves).toHaveLength(0);

    await recipient.fill("");
    await page
      .getByRole("button", { name: "Save reporting settings", exact: true })
      .click();
    await expect(
      page.getByText("Workspace preferences saved.", { exact: true }),
    ).toBeVisible();
    expect(saves).toHaveLength(1);
    expect(saves[0]).not.toHaveProperty("recipient");
    expect(saves[0]).not.toHaveProperty("smtpTestRecipient");
    await expect(page.getByLabel("SMTP password", { exact: true })).toHaveValue(
      "",
    );
  } finally {
    release();
    await page.unroute("**/api/v1/settings/smtp/test", testRoute);
    await page.unroute("**/api/v1/settings", settingsRoute);
    await page.reload();
    await expect(
      page.getByRole("heading", { name: "Platform connections", exact: true }),
    ).toBeVisible();
  }
};
