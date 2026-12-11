import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { createIssue, signIn, unique } from "./helpers";

/** Let the page's clock run on (in steps, with no real waiting) until `event` has happened. */
async function runClockUntil<T>(page: Page, event: Promise<T>, atMostMs: number): Promise<T> {
  let happened = false;
  void event.then(
    () => (happened = true),
    () => (happened = true),
  );
  for (let ran = 0; ran < atMostMs && !happened; ran += 5000) await page.clock.runFor(5000);
  return event;
}

/**
 * A short outage (an API restart during a deploy) must not empty a board that is on screen,
 * and the board must go on refreshing by itself once the server answers again.
 */
test("the board keeps its cards through a failed refresh and goes on refreshing", async ({ page }) => {
  await signIn(page, "member", "/p/E2E/list");
  const title = unique("Stays on the board");
  const key = await createIssue(page, title);
  // Put it first in its column, so it is on screen however many cards earlier runs left.
  const csrf = (await (await page.request.get("/api/v1/auth/me")).json()).csrf_token as string;
  const board = await (await page.request.get("/api/v1/projects/E2E/board?column_limit=1")).json();
  const top = board.columns[0].issue_ids[0] as string | undefined;
  const topKey = board.issues.find((issue: { id: string; key: string }) => issue.id === top)?.key;
  if (top && topKey !== key) {
    const moved = await page.request.post(`/api/v1/issues/${key}/move`, {
      data: { status_id: board.columns[0].id, before_id: top },
      headers: { "X-CSRF-Token": csrf },
    });
    expect(moved.status()).toBe(200);
  }
  // The page's timers are driven from here, so minutes of polling take no real time.
  await page.clock.install();
  await page.goto("/p/E2E");
  const card = page.getByTestId(`card-${key}`);
  await expect(card).toBeVisible();

  // The server starts failing. The next refresh of the board (they come by themselves) fails.
  const isBoard = (url: string) => new URL(url).pathname.endsWith("/projects/E2E/board");
  await page.route(
    (url) => isBoard(url.toString()),
    (route) => route.fulfill({ status: 502, contentType: "text/plain", body: "Bad gateway" }),
  );
  await runClockUntil(page, page.waitForResponse((response) => isBoard(response.url()) && response.status() === 502), 60_000);
  await expect(page.getByText("Can't refresh the board right now")).toBeVisible();
  await expect(card).toBeVisible();
  await expect(page.getByRole("button", { name: "Try again" })).toHaveCount(0);

  // The server is back. Nobody touches the page: the board asks again by itself.
  await page.unrouteAll({ behavior: "ignoreErrors" });
  // (It asks less often after a failure, so this can be some minutes of the page's time.)
  const answered = await runClockUntil(page, page.waitForResponse((response) => isBoard(response.url()) && response.status() !== 502), 6 * 60_000);
  expect([200, 304]).toContain(answered.status());
  await expect(page.getByText("Can't refresh the board right now")).toHaveCount(0);
  await expect(card).toBeVisible();
});
