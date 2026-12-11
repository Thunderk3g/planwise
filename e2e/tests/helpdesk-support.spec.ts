import { expect, test } from "@playwright/test";

import { choose, signIn } from "./helpers";

/** The API path of a request ("/support/desks"), or "" for a request that is not to the API. */
const apiPath = (url: string) => {
  const path = new URL(url).pathname;
  return path.startsWith("/api/v1/") ? path.slice("/api/v1".length) : "";
};

/**
 * The support reports keep their filters in the address, as the lists, the queue and the main
 * Reports pages do: a filtered report can be sent as a link, and a reload does not lose it.
 */
test("the SLA report's filters are in the address and survive a reload", async ({ page }) => {
  const asked: string[] = [];
  page.on("request", (request) => asked.push(apiPath(request.url())));
  await signIn(page, "admin", "/support?tab=sla");
  await expect(page.getByText("L1 targets crossed")).toBeVisible();

  // Without a date in the address the report starts 30 days back.
  const dueFrom = page.getByLabel("Due from");
  await expect(dueFrom).not.toHaveValue("");
  await expect(page).toHaveURL(/\/support\?tab=sla$/);
  // The desk names come from their own short list, not from an all-time overview.
  await expect(page.getByLabel("Desk").getByRole("option", { name: "E2E Help desk" })).toBeAttached();
  expect(asked).toContain("/support/desks");
  expect(asked).not.toContain("/support/overview");

  // Level is a short list (a Select that reads "Level: L1"); the desks are a plain <select>.
  const level = page.getByRole("combobox", { name: "Level" });
  await choose(page, level, "L1");
  await expect(page).toHaveURL(/[?&]level=L1(&|$)/);
  await page.getByLabel("Desk").selectOption({ label: "E2E Help desk" });
  await expect(page).toHaveURL(/[?&]project_key=DESK(&|$)/);
  // "All time" is a choice too: it must not turn back into 30 days on a reload.
  await dueFrom.fill("");
  await expect(page).toHaveURL(/[?&]from=all(&|$)/);

  await page.reload();
  await expect(page.getByText("L1 targets crossed")).toBeVisible();
  await expect(level).toContainText("L1");
  await expect(page.getByLabel("Desk")).toHaveValue("DESK");
  await expect(page.getByLabel("Due from")).toHaveValue("");

  await page.getByRole("button", { name: "Clear filters" }).click();
  await expect(page).toHaveURL(/\/support\?tab=sla$/);
  await expect(level).toContainText("All levels");
  await expect(page.getByLabel("Due from")).not.toHaveValue("");
});

test("a link to a week of the time report opens that week", async ({ page }) => {
  const report = page.waitForRequest((request) => apiPath(request.url()) === "/support/time-report");
  await signIn(page, "admin", "/support?tab=time&from=2026-11-02&to=2026-11-08");
  await expect(page.getByLabel("From")).toHaveValue("2026-11-02");
  await expect(page.getByLabel("To", { exact: true })).toHaveValue("2026-11-08");
  const query = new URL((await report).url()).searchParams;
  expect([query.get("from"), query.get("to")]).toEqual(["2026-11-02", "2026-11-08"]);
  // The page shows totals only: it does not download the detail rows behind them.
  expect(query.get("include_rows")).toBe("false");

  await page.getByRole("button", { name: "Next week" }).click();
  await expect(page).toHaveURL(/[?&]from=2026-11-09&to=2026-11-15(&|$)/);
  await expect(page.getByLabel("From")).toHaveValue("2026-11-09");
  await page.reload();
  await expect(page.getByLabel("To", { exact: true })).toHaveValue("2026-11-15");

  // "This week" is the address without dates, so a link to it stays on the current week.
  await page.getByRole("button", { name: "This week" }).click();
  await expect(page).toHaveURL(/\/support\?tab=time$/);
  await expect(page.getByLabel("From")).not.toHaveValue("2026-11-09");
});

/** Opening a client used to send one queue request per service desk. */
test("a client's open tickets on every desk come with one request", async ({ page }) => {
  await signIn(page, "admin", "/support");
  const clients = page.getByRole("table", { name: "Tickets by client, most open first" });
  // Most open tickets first, and seed-e2e leaves one ticket open: the first client has some,
  // on whichever desk (with demo data that is not the E2E desk).
  const first = clients.getByRole("button").first();
  await expect(first).toBeVisible();

  const asked: string[] = [];
  page.on("request", (request) => asked.push(apiPath(request.url())));
  await first.click();
  const desk = page.getByRole("region", { name: / tickets$/ }).first();
  await expect(desk.getByRole("listitem").first()).toBeVisible();
  await expect(desk.getByRole("link", { name: /in the queue$/ })).toBeVisible();

  expect(asked.filter((path) => path === "/support/client-tickets")).toHaveLength(1);
  expect(asked.filter((path) => path.endsWith("/queue"))).toEqual([]);
});
