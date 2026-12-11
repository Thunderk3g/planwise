import { expect, test } from "@playwright/test";

import { signIn } from "./helpers";

test("admin screens: people, adoption, status, and the project dashboard", async ({ page }) => {
  await signIn(page, "admin", "/admin");
  await expect(page.getByRole("heading", { name: "Invite someone" })).toBeVisible();
  await expect(page.getByText("e2e-viewer@example.com")).toBeVisible();
  await page.getByRole("link", { name: "Adoption", exact: true }).click();
  await expect(page.getByRole("main").getByRole("link", { name: "E2E Team" })).toBeVisible();
  await page.getByRole("link", { name: "Status", exact: true }).click();
  await expect(page.getByRole("heading", { name: "Backups" })).toBeVisible();
  await page.goto("/p/E2E/dashboard");
  await expect(page.getByText("Open items", { exact: true })).toBeVisible();
  const csv = await page.request.get("/api/v1/projects/E2E/export.csv");
  expect(csv.status()).toBe(200);
  expect((await csv.body()).subarray(0, 3)).toEqual(Buffer.from([0xef, 0xbb, 0xbf]));
});
