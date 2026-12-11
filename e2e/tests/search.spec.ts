import { expect, test } from "@playwright/test";

import { createIssue, signIn, unique } from "./helpers";

test("search by words and jump by key", async ({ page }, testInfo) => {
  await signIn(page, "member", "/search");
  const word = `zebra${Date.now().toString(36)}`;
  const key = await createIssue(page, `Order ${word} banners`);
  await page.getByLabel("Search", { exact: true }).fill(word);
  await expect(page.getByRole("link", { name: `Order ${word} banners` }).first()).toBeVisible();

  if (testInfo.project.name === "desktop") {
    await page.getByLabel("Quick search").fill(key.toLowerCase());
    await page.getByLabel("Quick search").press("Enter");
    await expect(page).toHaveURL(new RegExp(`/i/${key}$`));
  }
});

test("My work and the calendar show an assigned item with a due date", async ({ page }, testInfo) => {
  await signIn(page, "member", "/my-work");
  const me = await (await page.request.get("/api/v1/auth/me")).json();
  const today = new Date();
  const due = new Date(today.getTime() - today.getTimezoneOffset() * 60_000 + 2 * 86_400_000).toISOString().slice(0, 10);
  const title = unique("Due soon");
  const created = await page.request.post("/api/v1/projects/E2E/issues", {
    data: { title, assignee_id: me.user.id, due_date: due },
    headers: { "X-CSRF-Token": me.csrf_token },
  });
  expect(created.status()).toBe(201);
  await page.reload();
  await expect(page.getByRole("region", { name: /Due in the next 7 days/ }).getByRole("link", { name: title })).toBeVisible();
  await page.goto("/calendar");
  if (due.slice(0, 7) !== new Date().toISOString().slice(0, 7)) {
    await page.getByRole("button", { name: "Next month" }).click();
  }
  if (testInfo.project.name === "desktop") {
    const label = new Intl.DateTimeFormat("en-GB", { day: "numeric", month: "short", year: "numeric", timeZone: "UTC" }).format(
      new Date(`${due}T00:00:00Z`),
    );
    const cell = page.getByRole("gridcell", { name: label });
    // A full day shows its first few entries and "+N more", which opens the whole day in a
    // dialog. Wait until the day has loaded before deciding where to look.
    const entry = cell.getByText(title);
    const more = cell.getByRole("button", { name: /more/ });
    await expect(entry.or(more).first()).toBeVisible();
    if (await entry.count()) {
      await expect(entry).toBeVisible();
    } else {
      await more.click();
      await expect(page.getByRole("dialog").getByText(title)).toBeVisible();
    }
  } else {
    await expect(page.getByText(title)).toBeVisible();
  }
});
