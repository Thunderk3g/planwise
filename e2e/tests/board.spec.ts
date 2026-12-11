import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { createIssue, signIn, unique } from "./helpers";

/** Earlier runs leave cards behind; put this one first in To Do so it is on screen. */
async function moveToTop(page: Page, key: string) {
  const csrf = (await (await page.request.get("/api/v1/auth/me")).json()).csrf_token as string;
  const board = await (await page.request.get("/api/v1/projects/E2E/board?column_limit=1")).json();
  const todo = board.columns[0];
  const first = todo.issue_ids[0] as string | undefined;
  const firstKey = board.issues.find((i: { id: string; key: string }) => i.id === first)?.key;
  if (!first || firstKey === key) return;
  const response = await page.request.post(`/api/v1/issues/${key}/move`, {
    data: { status_id: todo.id, before_id: first },
    headers: { "X-CSRF-Token": csrf },
  });
  expect(response.status()).toBe(200);
}

test("drag a card to another column", async ({ page }, testInfo) => {
  test.skip(testInfo.project.name === "phone", "phones use the column switcher and Move to…");
  await signIn(page, "member", "/p/E2E/list");
  const title = unique("Drag me");
  const key = await createIssue(page, title);
  await moveToTop(page, key);
  await page.goto("/p/E2E");

  const card = page.getByTestId(`card-${key}`);
  const target = page.getByTestId("column-In Progress");
  await expect(card).toBeVisible();
  const from = (await card.boundingBox())!;
  const to = (await target.boundingBox())!;
  await page.mouse.move(from.x + 12, from.y + from.height - 10);
  await page.mouse.down();
  await page.mouse.move(from.x + 40, from.y + from.height, { steps: 5 });
  await page.mouse.move(to.x + to.width / 2, to.y + 20, { steps: 15 });
  await page.mouse.move(to.x + to.width / 2, to.y + 24, { steps: 3 });
  await page.mouse.up();

  await expect(target.getByTestId(`card-${key}`)).toBeVisible();
  await expect(page.getByText("Saving…")).toHaveCount(0);
  await page.reload();
  await expect(page.getByTestId("column-In Progress").getByTestId(`card-${key}`)).toBeVisible();
});

test("move a card with the Move to… menu (phones and keyboards)", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const key = await createIssue(page, unique("Menu move"));
  await page.goto("/p/E2E");
  await page.getByLabel(`Move ${key} to…`).selectOption({ label: "Done" });
  await page.goto(`/i/${key}`);
  await expect(page.getByLabel("Status")).toContainText("Done");
  await page.getByRole("tab", { name: "History" }).click();
  await expect(page.getByText("changed the status from To Do to Done")).toBeVisible();
});

test("comment with a mention", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const key = await createIssue(page, unique("Needs a comment"));
  await page.goto(`/i/${key}`);
  const editor = page.getByLabel("Add a comment", { exact: true });
  await editor.fill("Looks good, @Vin");
  await page.getByRole("listbox", { name: "People to mention" }).getByRole("option", { name: "Vina Viewer" }).click();
  await editor.press("End");
  await editor.pressSequentially("please review");
  await page.getByRole("button", { name: "Comment", exact: true }).click();
  const posted = page.locator("li").filter({ hasText: "please review" });
  await expect(posted.locator(".mention")).toHaveText("@Vina Viewer");
});
