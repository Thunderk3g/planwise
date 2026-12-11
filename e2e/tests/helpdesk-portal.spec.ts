import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { choose, raiseTicket, signIn, unique } from "./helpers";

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

async function csrfOf(page: Page): Promise<string> {
  return (await (await page.request.get("/api/v1/auth/me")).json()).csrf_token as string;
}

test("a requester sees the team's reply on the open ticket without going anywhere", async ({ browser, page }) => {
  await signIn(page, "requester");
  const key = await raiseTicket(page, unique("Monitor flickers after lunch"));
  // The page's timers are driven from here, so a minute of waiting takes no real time.
  await page.clock.install();
  await page.goto(`/portal/t/${key}`);
  await expect(page.getByText("No replies yet.")).toBeVisible();
  // The requester has started to write: a refresh must leave that alone.
  await page.getByLabel("Reply", { exact: true }).fill("One more thing: it");

  const agent = await browser.newPage();
  await signIn(agent, "agent");
  const reply = unique("Please try the other cable");
  const sent = await agent.request.post(`/api/v1/issues/${key}/comments`, {
    data: { body_md: reply, is_internal: false },
    headers: { "X-CSRF-Token": await csrfOf(agent) },
  });
  expect(sent.status()).toBe(201);

  // Nobody touches the requester's page: the ticket asks again by itself.
  const isTicket = (url: string) => new URL(url).pathname.endsWith(`/portal/tickets/${key}`);
  await runClockUntil(page, page.waitForResponse((response) => isTicket(response.url()) && response.status() === 200), 2 * 60_000);
  await expect(page.getByText(reply)).toBeVisible();
  await expect(page.getByText("The team is waiting for your reply.")).toBeVisible();
  await expect(page.getByLabel("Reply", { exact: true })).toHaveValue("One more thing: it");

  // Close the ticket, so that repeated runs don't fill the open queue.
  const statuses = (await (await agent.request.get("/api/v1/projects/DESK/statuses")).json()) as { id: string; category: string }[];
  const done = statuses.find((status) => status.category === "done");
  const closed = await agent.request.patch(`/api/v1/issues/${key}`, {
    data: { status_id: done!.id },
    headers: { "X-CSRF-Token": await csrfOf(agent) },
  });
  expect(closed.status()).toBe(200);
  await agent.close();
});

test("a request sent again after its answer was lost is still one ticket", async ({ page }) => {
  await signIn(page, "requester");
  const title = unique("Headset has no sound");
  await page.getByRole("list", { name: "E2E Help desk" }).getByRole("link", { name: /IT problem/ }).click();
  await page.getByLabel("Summary").fill(title);
  await page.getByLabel("Details", { exact: true }).fill("Since this morning.");

  // The server gets the first request and creates the ticket; the answer never reaches the page.
  const isCreate = (url: URL) => url.pathname.endsWith("/portal/desks/DESK/tickets");
  let lost = 0;
  await page.route(isCreate, async (route) => {
    if (lost > 0) return route.continue();
    lost += 1;
    await route.fetch();
    await route.abort("connectionreset");
  });
  await page.getByRole("button", { name: "Send request" }).click();
  await expect(page.getByText("Can't reach Planwise")).toBeVisible();

  // The person presses the button again, as anyone would.
  await page.getByRole("button", { name: "Send request" }).click();
  await expect(page).toHaveURL(/\/portal\/t\/DESK-\d+$/);
  await expect(page.getByRole("heading", { level: 1 })).toContainText(title);
  const mine = (await (await page.request.get("/api/v1/portal/tickets?state=all")).json()) as { title: string }[];
  expect(mine.filter((ticket) => ticket.title === title)).toHaveLength(1);

  await page.getByRole("button", { name: "Mark as resolved" }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Mark as resolved" }).click();
  await expect(page.getByText("How did we do?")).toBeVisible();
});

test("a portal account has a settings page for its password and its emails", async ({ page }) => {
  await signIn(page, "requester");
  await page.getByRole("button", { name: /^Account/ }).click();
  await page.getByRole("menuitem", { name: "Your settings" }).click();
  await expect(page).toHaveURL(/\/portal\/settings$/);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Your settings");
  await expect(page.getByLabel("Email me", { exact: true })).toBeVisible();
  await expect(page.getByLabel("Current password", { exact: true })).toBeVisible();
  // It is the portal's page: the staff app's menu is not there, and nothing sends them away.
  await expect(page.getByRole("link", { name: "Projects" })).toHaveCount(0);
  await expect(page).toHaveURL(/\/portal\/settings$/);

  // A setting really saves from here (the API answers a portal account, it does not refuse it).
  const saved = page.waitForResponse((response) => response.url().endsWith("/api/v1/me/preferences") && response.request().method() === "PUT");
  const emailMe = page.getByLabel("Email me", { exact: true });
  await choose(page, emailMe, "Once a day, as a summary at 08:00");
  expect((await saved).status()).toBe(200);
  expect((await (await saved).json()).email_mode).toBe("daily");
  await expect(page.getByText("Notification settings saved.")).toBeVisible();
  // Back to how it was, for the next run (the field is off while the first save is on its way).
  await expect(emailMe).toBeEnabled();
  const back = page.waitForResponse((response) => response.url().endsWith("/api/v1/me/preferences") && response.request().method() === "PUT");
  await choose(page, emailMe, "Right away, for each update");
  expect((await (await back).json()).email_mode).toBe("immediate");
});
