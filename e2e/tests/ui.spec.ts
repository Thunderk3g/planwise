import { expect, test } from "@playwright/test";

test("the sign-in page loads, shows a working system status, and stays on this server", async ({
  page,
  baseURL,
}) => {
  const origin = new URL(baseURL!).origin;
  const outside: string[] = [];
  page.on("request", (request) => {
    const url = request.url();
    if (!url.startsWith(origin) && !url.startsWith("data:")) outside.push(url);
  });
  const problems: string[] = [];
  page.on("console", (message) => {
    if (message.type() === "error") problems.push(message.text());
  });

  await page.goto("/");
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole("heading", { name: "Sign in" })).toBeVisible();
  await expect(page.getByTestId("system-status")).toHaveText("Everything is working.");

  // No CDNs, fonts, analytics or link previews: every request goes to Planwise itself.
  expect(outside).toEqual([]);
  // Scripts run under the CSP nonce, so the browser blocks nothing.
  expect(problems.filter((text) => /Content Security Policy|Refused to/i.test(text))).toEqual([]);
});
