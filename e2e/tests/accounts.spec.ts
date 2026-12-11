import { expect, test } from "@playwright/test";

import { PASSWORD, PEOPLE, createIssue, signIn, unique } from "./helpers";

/**
 * One browser, two people. Whatever happens to the session behind an open tab, nothing may be
 * saved under the wrong name and nobody may be shown someone else's screens.
 */

test("signing in as someone else after the session ended shows only the new person", async ({ page, context }) => {
  await signIn(page, "admin");
  await expect(page.getByRole("heading", { name: "Hello, Erin" })).toBeVisible();
  const key = await createIssue(page, unique("Session ends here"));
  await page.goto(`/i/${key}`);
  const editor = page.getByLabel("Add a comment", { exact: true });
  await editor.fill("typed just before the session ended");

  // The session ends (as after an idle time-out). The next request asks to sign in again:
  // pressing Comment, unless a refresh in the background met the refusal first.
  await context.clearCookies();
  const askedToSignIn = page.getByRole("heading", { name: "Sign in to continue" });
  await expect(async () => {
    if (!(await askedToSignIn.isVisible())) await page.getByRole("button", { name: "Comment", exact: true }).click({ timeout: 1000 });
    await expect(askedToSignIn).toBeVisible({ timeout: 2000 });
  }).toPass();
  await page.getByRole("button", { name: "Sign in as someone else" }).click();
  await expect(page).toHaveURL(/\/login/);

  // Slow answers: whatever the tab still remembered of the first person would stay on screen
  // for this long.
  await page.route(
    (url) => url.pathname === "/api/v1/auth/me" || url.pathname === "/api/v1/home",
    async (route) => {
      await new Promise((resolve) => setTimeout(resolve, 1500));
      await route.fallback();
    },
  );
  await page.getByLabel("Email").fill(PEOPLE.member);
  await page.getByLabel("Password").fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page).not.toHaveURL(/\/login/);

  // While the new person's own data is on its way, nothing of the previous person shows.
  for (let look = 0; look < 12; look += 1) {
    expect(await page.getByRole("button", { name: /Account: Erin Admin/ }).count()).toBe(0);
    expect(await page.getByRole("heading", { name: "Hello, Erin" }).count()).toBe(0);
    expect(await page.getByRole("link", { name: "Admin", exact: true }).count()).toBe(0);
    await page.waitForTimeout(100);
  }
  await expect(page.getByRole("button", { name: /Account: Manish Member/ })).toBeVisible();
  await page.unrouteAll({ behavior: "ignoreErrors" });
  await page.goto("/");
  await expect(page.getByRole("heading", { name: "Hello, Manish" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Admin", exact: true })).toHaveCount(0);

  // The comment was never saved, under either name.
  const comments = await (await page.request.get(`/api/v1/issues/${key}/comments`)).json();
  expect(comments).toHaveLength(0);
});

test("a change made in a tab whose account was switched elsewhere is not saved as the other person", async ({ context }) => {
  const first = await context.newPage();
  await signIn(first, "admin");
  const key = await createIssue(first, unique("Two tabs"));
  await first.goto(`/i/${key}`);
  const marker = unique("written by Erin");
  await first.getByLabel("Add a comment", { exact: true }).fill(marker);

  // In a second tab of the same browser, someone signs out and another person signs in.
  const second = await context.newPage();
  await second.goto("/projects");
  await second.getByRole("button", { name: /Account:/ }).click();
  await second.getByRole("menuitem", { name: "Sign out" }).click();
  await expect(second).toHaveURL(/\/login/);
  await second.getByLabel("Email").fill(PEOPLE.member);
  await second.getByLabel("Password").fill(PASSWORD);
  await second.getByRole("button", { name: "Sign in" }).click();
  await expect(second).not.toHaveURL(/\/login/);

  // Back in the first tab, which still shows the first person's page, press Comment.
  const posted = first.waitForResponse((response) => response.request().method() === "POST" && response.url().includes(`/issues/${key}/comments`));
  await first.getByRole("button", { name: "Comment", exact: true }).click();
  expect((await posted).status()).toBe(403);

  // The tab says what happened and now belongs to the person who is signed in.
  await expect(first.getByRole("alert").filter({ hasText: "signed in as Manish Member" })).toBeVisible();
  await expect(first.getByRole("button", { name: /Account: Manish Member/ })).toBeVisible();

  // Nothing was saved under the second person's name (or at all).
  const comments = (await (await second.request.get(`/api/v1/issues/${key}/comments`)).json()) as { body_md?: string }[];
  expect(comments.filter((comment) => (comment.body_md ?? "").includes(marker))).toHaveLength(0);
  await first.close();
  await second.close();
});
