import { expect, test } from "@playwright/test";

import { choose, raiseTicket, signIn, unique } from "./helpers";

/**
 * Changing a ticket's level moves its SLA targets and writes history. With the keyboard, a
 * plain select saved every level the arrow keys passed on the way.
 */
test("a ticket's level is saved once when it is chosen with the keyboard", async ({ browser, page }) => {
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  const key = await raiseTicket(requester, unique("Shared drive is read-only"));
  await requester.close();

  await signIn(page, "agent", `/i/${key}`);
  const panel = page.getByRole("region", { name: "Help desk ticket" });
  // The level is a Select: a button that shows the level, with its list opening over the page.
  const level = panel.getByLabel("Level");
  await expect(level).toHaveRole("combobox");
  await expect(level).toContainText("L1");

  const saves: string[] = [];
  page.on("request", (request) => {
    if (request.method() === "PATCH" && request.url().endsWith(`/api/v1/issues/${key}/ticket`)) saves.push(request.postData() ?? "");
  });

  // Letters typed on the closed button jump from level to level: L1 to L3 passes L2. Nothing
  // is saved on the way; leaving the field saves where it stopped.
  await level.focus();
  await level.press("l");
  await expect(level).toContainText("L2");
  await level.press("l");
  await expect(level).toContainText("L3");
  expect(saves).toHaveLength(0);
  await level.press("Tab");
  await expect.poll(() => saves).toEqual([JSON.stringify({ level: "L3" })]);
  await expect(level).toContainText("L3");
  await expect(page.getByText("Level changed to L3.")).toBeVisible();

  // One change in the history, not two.
  await page.getByRole("tab", { name: "History" }).click();
  await expect(page.getByText("from L1 to L3")).toBeVisible();
  await expect(page.getByText("from L1 to L2")).toHaveCount(0);

  // Chosen from the open list, a level is one deliberate choice and is saved at once.
  await expect(level).toBeEnabled();
  await choose(page, level, "L2");
  await expect.poll(() => saves).toEqual([JSON.stringify({ level: "L3" }), JSON.stringify({ level: "L2" })]);

  // Close the ticket, so that repeated runs don't fill the open queue.
  await choose(page, page.getByLabel("Status"), "Done");
  await expect(panel).toContainText("Time to resolve");
});
