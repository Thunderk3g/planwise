import { expect, test } from "@playwright/test";

import { createIssue, signIn, unique } from "./helpers";

test("the menu is a sheet on a phone and a column that folds to icons on a wide screen", async ({ page }, testInfo) => {
  await signIn(page, "member", "/my-work");
  const toggle = page.getByRole("button", { name: "Menu", exact: true });

  if (testInfo.project.name === "phone") {
    await expect(toggle).toHaveAttribute("aria-expanded", "false");
    await toggle.click();
    const menu = page.getByRole("dialog", { name: "Menu" });
    await expect(menu.getByRole("link", { name: "My work" })).toHaveAttribute("aria-current", "page");
    await menu.getByRole("link", { name: "Projects", exact: true }).click();
    await expect(page).toHaveURL(/\/projects$/);
    // Going somewhere closes the sheet.
    await expect(menu).toBeHidden();
    return;
  }

  const sidebar = page.locator('[data-slot="sidebar"][data-state]');
  await expect(sidebar).toHaveAttribute("data-state", "expanded");
  await expect(page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "My work" })).toHaveAttribute("aria-current", "page");
  await toggle.click();
  await expect(sidebar).toHaveAttribute("data-state", "collapsed");
  // Folded, the links keep their names and still work.
  await page.getByRole("navigation", { name: "Main" }).getByRole("link", { name: "Projects", exact: true }).click();
  await expect(page).toHaveURL(/\/projects$/);
  // The choice is remembered across a reload.
  await page.reload();
  await expect(sidebar).toHaveAttribute("data-state", "collapsed");
  await toggle.click();
  await expect(sidebar).toHaveAttribute("data-state", "expanded");
});

test("deleting a comment asks first, and says so afterwards", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const key = await createIssue(page, unique("Comment to delete"));
  await page.goto(`/i/${key}`);
  const text = unique("Not needed after all");
  await page.getByLabel("Add a comment", { exact: true }).fill(text);
  await page.getByRole("button", { name: "Comment", exact: true }).click();
  await expect(page.getByText("Comment added.")).toBeVisible();
  const comment = page.locator("li").filter({ hasText: text });

  await comment.getByRole("button", { name: "Delete" }).click();
  const confirm = page.getByRole("alertdialog", { name: "Delete this comment?" });
  await confirm.getByRole("button", { name: "Cancel" }).click();
  await expect(comment).toBeVisible();

  await comment.getByRole("button", { name: "Delete" }).click();
  await confirm.getByRole("button", { name: "Delete" }).click();
  await expect(page.getByText(/Comment deleted by/)).toBeVisible();
  await expect(page.getByText(text)).toHaveCount(0);
});
