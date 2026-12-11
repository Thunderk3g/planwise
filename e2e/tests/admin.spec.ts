import { expect, test } from "@playwright/test";

import { showFilters, signIn, unique } from "./helpers";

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

test("an admin creates a team, changes it and deletes it", async ({ page }) => {
  await signIn(page, "admin", "/admin/teams");
  const name = unique("Night shift");
  await page.getByRole("button", { name: "New team" }).first().click();
  const dialog = page.getByRole("dialog", { name: "New team" });
  await dialog.getByLabel("Name").fill(name);
  await dialog.getByRole("checkbox", { name: /e2e-member@example\.com/ }).click();
  await dialog.getByRole("checkbox", { name: /e2e-viewer@example\.com/ }).click();
  await expect(dialog.getByText("2 chosen")).toBeVisible();
  await dialog.getByRole("button", { name: "Create team" }).click();
  await expect(page.getByText(`Team ${name} created.`)).toBeVisible();

  const card = page.getByRole("listitem").filter({ has: page.getByRole("heading", { name }) });
  await expect(card.getByText("2 people")).toBeVisible();
  await card.getByRole("button", { name: `Actions for ${name}` }).click();
  await page.getByRole("menuitem", { name: "Edit" }).click();
  const edit = page.getByRole("dialog", { name: "Edit team" });
  await edit.getByRole("checkbox", { name: /e2e-viewer@example\.com/ }).click();
  await edit.getByRole("button", { name: "Save" }).click();
  await expect(card.getByText("1 person")).toBeVisible();
  // The dialog was opened from the card's menu; the keyboard focus goes back to it.
  await expect(card.getByRole("button", { name: `Actions for ${name}` })).toBeFocused();

  // Deleting asks first.
  await card.getByRole("button", { name: `Actions for ${name}` }).click();
  await page.getByRole("menuitem", { name: "Delete" }).click();
  const sure = page.getByRole("alertdialog", { name: `Delete the team ${name}?` });
  await sure.getByRole("button", { name: "Delete" }).click();
  await expect(page.getByRole("heading", { name })).toHaveCount(0);
});

test("the activity log filters, and the timesheet and approvals open", async ({ page }) => {
  await signIn(page, "admin", "/admin/activity");
  await expect(page.getByRole("table")).toBeVisible();
  // The default filter (the last 30 days) can be cleared; a date in the future leaves nothing.
  await showFilters(page);
  await page.getByRole("button", { name: "Clear filters" }).click();
  await expect(page.getByRole("button", { name: "Clear filters" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Download CSV" })).toHaveAttribute("href", "/api/v1/admin/activity.csv");
  await page.getByLabel("From").fill("2099-01-01");
  await expect(page.getByText("No activity for these filters")).toBeVisible();

  await page.goto("/timesheet");
  await expect(page.getByRole("heading", { name: "Timesheet" })).toBeVisible();
  // The week's dates, announced when they change.
  const week = page.locator("h2[aria-live]");
  await expect(week).not.toHaveText("…");
  const thisWeek = await week.innerText();
  await page.getByRole("button", { name: "Previous week" }).click();
  await expect(week).not.toHaveText(thisWeek);
  await page.getByRole("button", { name: "This week" }).click();
  await expect(week).toHaveText(thisWeek);

  await page.getByRole("link", { name: "Approvals" }).click();
  await expect(page.getByRole("tab", { name: "Waiting" })).toHaveAttribute("aria-selected", "true");
  await page.getByRole("tab", { name: "Rejected" }).click();
  await expect(page.getByRole("tab", { name: "Rejected" })).toHaveAttribute("aria-selected", "true");
  await expect(page.getByRole("tabpanel")).toBeVisible();
});
