import { expect, test } from "@playwright/test";

import { signIn, unique } from "./helpers";

test("assigning someone puts it under their bell", async ({ browser }) => {
  const member = await browser.newPage();
  await signIn(member, "member", "/my-work");
  const me = await (await member.request.get("/api/v1/auth/me")).json();
  const people = await (await member.request.get("/api/v1/projects/E2E/members")).json();
  const viewer = people.find((m: { user: { email: string } }) => m.user.email === "e2e-viewer@example.com");
  const title = unique("Please look");
  const created = await member.request.post("/api/v1/projects/E2E/issues", {
    data: { title, assignee_id: viewer.user.id },
    headers: { "X-CSRF-Token": me.csrf_token },
  });
  expect(created.status()).toBe(201);
  const key = (await created.json()).key as string;

  const page = await browser.newPage();
  await signIn(page, "viewer", "/my-work");
  const bell = page.getByRole("button", { name: /Notifications, \d+ unread/ });
  await expect(bell).toBeVisible();
  await bell.click();
  await page.getByRole("button", { name: new RegExp(`assigned you ${key}`) }).click();
  await expect(page).toHaveURL(new RegExp(`/i/${key}$`));
  await member.close();
  await page.close();
});
