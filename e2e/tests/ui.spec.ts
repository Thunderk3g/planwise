import { expect, test } from "@playwright/test";

test("home page loads, shows a working system status, and stays on this server", async ({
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

  const response = await page.goto("/");
  expect(response?.status()).toBe(200);
  await expect(page.getByRole("heading", { name: "TaskHub" })).toBeVisible();
  await expect(page.getByTestId("system-status")).toHaveText("Everything is working.");

  // No CDNs, fonts, analytics or link previews: every request goes to TaskHub itself.
  expect(outside).toEqual([]);
  // Scripts run under the CSP nonce, so the browser blocks nothing.
  expect(problems.filter((text) => /Content Security Policy|Refused to/i.test(text))).toEqual([]);
});
