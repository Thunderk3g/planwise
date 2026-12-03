import { expect, test } from "@playwright/test";

import { PASSWORD, PEOPLE, signIn } from "./helpers";

test("signing in, landing on projects, and signing out", async ({ page }) => {
  await page.goto("/projects");
  await expect(page).toHaveURL(/\/login\?next=%2Fprojects/);
  await page.getByLabel("Email").fill(PEOPLE.member);
  await page.getByLabel("Password").fill("not the password");
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByText("That email and password don't match")).toBeVisible();

  await page.getByLabel("Password").fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page).toHaveURL(/\/projects$/);
  await expect(page.getByRole("main").getByRole("link", { name: /E2E Team/ })).toBeVisible();

  await page.getByRole("button", { name: /Account:/ }).click();
  await page.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(page).toHaveURL(/\/login/);
  await page.goto("/projects");
  await expect(page).toHaveURL(/\/login/);
});

test("permission denial: viewers can't change settings and outsiders can't see the project", async ({
  browser,
}) => {
  const viewer = await browser.newPage();
  await signIn(viewer, "viewer", "/p/E2E");
  await expect(viewer.getByText("View only").first()).toBeVisible();
  await expect(viewer.getByRole("link", { name: "Settings" })).toHaveCount(0);
  await viewer.goto("/p/E2E/settings");
  await expect(viewer.getByText("Only project admins can change")).toBeVisible();

  const outsider = await browser.newPage();
  await signIn(outsider, "outsider", "/p/E2E");
  await expect(outsider.getByText("We can't show the project E2E")).toBeVisible();
  await viewer.close();
  await outsider.close();
});
