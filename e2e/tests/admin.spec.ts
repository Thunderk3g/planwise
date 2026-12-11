import { expect, test } from "@playwright/test";

import { signIn } from "./helpers";

test("admin screens: people, adoption, status, and the project dashboard", async ({ page }) => {
  await signIn(page, "admin", "/admin");
  await expect(page.getByRole("button", { name: "Invite someone" })).toBeVisible();
  const viewer = page.getByRole("row", { name: /e2e-viewer@example\.com/ });
  await expect(viewer).toBeVisible();
  // Everything an admin can do to a person is in the menu at the end of the row.
  await viewer.getByRole("button", { name: /^Actions for/ }).click();
  await expect(page.getByRole("menuitem", { name: "Password reset link" })).toBeVisible();
  await expect(page.getByRole("menuitem", { name: "Change client" })).toBeVisible();
  // Deactivating asks first; cancelling changes nothing.
  await page.getByRole("menuitem", { name: "Deactivate" }).click();
  const sure = page.getByRole("alertdialog", { name: /^Deactivate / });
  await expect(sure).toBeVisible();
  await sure.getByRole("button", { name: "Cancel" }).click();
  await expect(sure).toBeHidden();
  await expect(viewer.getByText("Deactivated")).toHaveCount(0);
  // The invite form is a dialog; staff can be added to a project, a portal-only account cannot.
  await page.getByRole("button", { name: "Invite someone" }).click();
  const invite = page.getByRole("dialog", { name: "Invite someone" });
  await expect(invite.getByLabel("Email")).toBeFocused();
  await expect(invite.getByLabel(/^Add to project/)).toBeVisible();
  await invite.getByRole("radio", { name: /Portal only/ }).click();
  await expect(invite.getByLabel(/^Add to project/)).toHaveCount(0);
  await invite.getByRole("button", { name: "Cancel" }).click();
  await expect(invite).toBeHidden();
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
