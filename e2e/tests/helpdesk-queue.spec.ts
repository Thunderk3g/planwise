import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { signIn } from "./helpers";

// seed-e2e leaves one open ticket on the DESK help desk (see helpdesk.spec.ts).
const OLD_TICKET = "Printer on the second floor is offline";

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
 * A short outage (an API restart during a deploy) must not empty a queue that an agent has on
 * screen, and the queue must go on refreshing by itself once the server answers again.
 */
test("the queue keeps its tickets through a failed refresh and goes on refreshing", async ({ page }) => {
  await signIn(page, "agent");
  // The page's timers are driven from here, so minutes of polling take no real time.
  await page.clock.install();
  await page.goto("/p/DESK/queue");
  const ticket = page.getByRole("link", { name: OLD_TICKET });
  await expect(ticket).toBeVisible();
  // The views are tabs; each carries its count.
  const openCount = await page.getByRole("tab", { name: /^All open/ }).textContent();

  // The server starts failing. The next refresh of the queue (they come by themselves) fails.
  const isQueue = (url: string) => new URL(url).pathname.endsWith("/projects/DESK/queue");
  await page.route(
    (url) => isQueue(url.toString()),
    (route) => route.fulfill({ status: 502, contentType: "text/plain", body: "Bad gateway" }),
  );
  await runClockUntil(page, page.waitForResponse((response) => isQueue(response.url()) && response.status() === 502), 2 * 60_000);
  await expect(page.getByText("Can't refresh the queue right now")).toBeVisible();
  await expect(ticket).toBeVisible();
  await expect(page.getByRole("tab", { name: /^All open/ })).toHaveText(openCount ?? "");

  // The server is back. Nobody touches the page: the queue asks again by itself.
  await page.unrouteAll({ behavior: "ignoreErrors" });
  // (It asks less often after a failure, so this can be some minutes of the page's time.)
  const answered = await runClockUntil(page, page.waitForResponse((response) => isQueue(response.url()) && response.status() !== 502), 6 * 60_000);
  expect(answered.status()).toBe(200);
  await expect(page.getByText("Can't refresh the queue right now")).toHaveCount(0);
  await expect(ticket).toBeVisible();
});
