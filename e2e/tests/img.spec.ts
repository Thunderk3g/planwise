import { expect, test } from "@playwright/test";

import { PNG_1X1, createIssue, signIn, unique } from "./helpers";

test("an attached image shows inline although it is served as a download", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const key = await createIssue(page, unique("Screenshot"));
  await page.goto(`/i/${key}`);
  await page.locator('input[type="file"]').first().setInputFiles({ name: "screen.png", mimeType: "image/png", buffer: PNG_1X1 });
  const image = page.getByRole("img", { name: "screen.png" });
  await expect(image).toBeVisible();
  await expect
    .poll(() => image.evaluate((el: HTMLImageElement) => el.complete && el.naturalWidth))
    .toBe(1);
  const response = await page.request.get((await image.getAttribute("src"))!);
  expect(response.headers()["content-disposition"]).toMatch(/^attachment;/);
  expect(response.headers()["content-security-policy"]).toBe("sandbox");
});
