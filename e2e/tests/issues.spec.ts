import { expect, test } from "@playwright/test";

import { choose, createButton, signIn, unique } from "./helpers";

test("create an issue from a template, change its status, find it in the list", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const title = unique("Print the flyers");

  await createButton(page).click();
  const dialog = page.getByRole("dialog", { name: "Create" });
  await dialog.getByRole("button", { name: /Request/ }).click();
  await dialog.getByLabel("Title").fill(title);
  await expect(dialog.getByLabel("Description", { exact: true })).toHaveValue(/What do you need\?/);
  await dialog.getByRole("button", { name: "More details (optional)" }).click();
  await choose(page, dialog.getByLabel("Priority"), "High");
  await dialog.getByRole("button", { name: "Create", exact: true }).click();

  await expect(page).toHaveURL(/\/i\/E2E-\d+$/);
  await expect(page.getByRole("heading", { level: 1 })).toContainText(title);
  await choose(page, page.getByLabel("Status"), "In Progress");
  // Every inline save is confirmed.
  await expect(page.getByText("Status saved.")).toBeVisible();
  await page.getByRole("tab", { name: "History" }).click();
  await expect(page.getByText("changed the status from To Do to In Progress")).toBeVisible();

  await page.goto("/p/E2E/list?open_only=true");
  await expect(page.getByRole("link", { name: title }).first()).toBeVisible();
});

test("a typed description survives a reload as a draft", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  await createButton(page).click();
  const dialog = page.getByRole("dialog", { name: "Create" });
  await dialog.getByRole("button", { name: /Blank/ }).click();
  const title = unique("Draft check");
  await dialog.getByLabel("Title").fill(title);
  await page.reload();
  await createButton(page).click();
  await expect(page.getByText("We kept what you started earlier.")).toBeVisible();
  await expect(page.getByRole("dialog", { name: "Create" }).getByLabel("Title")).toHaveValue(title);
  await page.getByRole("button", { name: "Discard" }).click();
});
