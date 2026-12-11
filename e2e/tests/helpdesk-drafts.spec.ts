import { expect, test } from "@playwright/test";

import type { Browser, Page } from "@playwright/test";

import { raiseTicket, signIn, unique } from "./helpers";

// seed-e2e sets up the help desk: project DESK with the agent Arjun Agent and the requester
// Rita Requester (see helpdesk.spec.ts).

async function newTicket(browser: Browser, title: string): Promise<string> {
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  const key = await raiseTicket(requester, title);
  await requester.close();
  return key;
}

/** Close the ticket, so that repeated runs don't fill the open queue. */
async function closeTicket(page: Page) {
  await page.getByLabel("Status").selectOption({ label: "Done" });
  await expect(page.getByRole("region", { name: "Help desk ticket" })).toContainText("Time to resolve");
}

/**
 * A note written for the team must never come back, after a reload, in the box that sends to
 * the customer: the choice between "Reply to requester" and "Internal note" is part of the draft.
 */
test("an internal note that was not sent is still an internal note after a reload", async ({ browser, page }) => {
  const key = await newTicket(browser, unique("Projector shows no picture"));
  await signIn(page, "agent", `/i/${key}`);

  const note = unique("Internal: the lamp is out of warranty, do not promise a repair");
  await page.getByText("Internal note", { exact: true }).click();
  await page.getByLabel("Add an internal note", { exact: true }).fill(note);
  await page.reload();

  // The text is back, and it is still for the team only.
  await expect(page.getByLabel("Add an internal note", { exact: true })).toHaveValue(note);
  await expect(page.getByRole("radio", { name: "Internal note" })).toBeChecked();
  await expect(page.getByRole("radio", { name: "Reply to requester" })).not.toBeChecked();
  await expect(page.getByText("It is an internal note: Rita Requester will not see it.")).toBeVisible();
  await expect(page.getByLabel("Reply to Rita Requester", { exact: true })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Send reply" })).toHaveCount(0);

  // Sending it saves an internal note: the requester's side of the ticket does not have it.
  await page.getByRole("button", { name: "Add internal note" }).click();
  await expect(page.getByRole("tabpanel").getByText(note)).toBeVisible();
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  expect(await (await requester.request.get(`/api/v1/portal/tickets/${key}`)).text()).not.toContain(note);
  await requester.close();

  await closeTicket(page);
});

test("a reply that was not sent comes back as a reply, and says so", async ({ browser, page }) => {
  const key = await newTicket(browser, unique("Keyboard types the wrong letters"));
  await signIn(page, "agent", `/i/${key}`);

  const reply = unique("Please check the keyboard layout in Settings");
  await page.getByLabel("Reply to Rita Requester", { exact: true }).fill(reply);
  await page.reload();

  await expect(page.getByLabel("Reply to Rita Requester", { exact: true })).toHaveValue(reply);
  await expect(page.getByRole("radio", { name: "Reply to requester" })).toBeChecked();
  await expect(page.getByText("It is a reply to Rita Requester.")).toBeVisible();
  await page.getByRole("button", { name: "Send reply" }).click();
  await expect(page.getByRole("tabpanel").getByText(reply)).toBeVisible();
  // Nothing is left over for the next comment.
  await expect(page.getByLabel("Reply to Rita Requester", { exact: true })).toHaveValue("");
  await expect(page.getByText("This is a draft you had not sent.")).toHaveCount(0);

  await closeTicket(page);
});

test("a draft saved before the choice was kept with it comes back as an internal note", async ({ browser, page }) => {
  const key = await newTicket(browser, unique("Badge reader at the door is slow"));
  await signIn(page, "agent", `/i/${key}`);
  await expect(page.getByLabel("Reply to Rita Requester", { exact: true })).toBeVisible();

  // What an earlier version left in the browser: the text alone, with nothing on who it was for.
  const me = await (await page.request.get("/api/v1/auth/me")).json();
  const issue = await (await page.request.get(`/api/v1/issues/${key}`)).json();
  const old = unique("Supplier says the reader is end of life");
  await page.evaluate(
    ([name, value]) => window.localStorage.setItem(name, value),
    [`planwise:draft:${me.user.id}:issue:${issue.id}:comment`, JSON.stringify({ value: old, saved: Date.now() })],
  );
  await page.reload();

  await expect(page.getByLabel("Add an internal note", { exact: true })).toHaveValue(old);
  await expect(page.getByRole("radio", { name: "Internal note" })).toBeChecked();
  await expect(page.getByText("Planwise does not know who it was for")).toBeVisible();
  await expect(page.getByRole("button", { name: "Send reply" })).toHaveCount(0);

  // The agent says it was a reply after all: one click, and the box is the reply box again.
  await page.getByText("Reply to requester", { exact: true }).click();
  await expect(page.getByLabel("Reply to Rita Requester", { exact: true })).toHaveValue(old);
  await expect(page.getByRole("button", { name: "Send reply" })).toBeVisible();
  await page.getByLabel("Reply to Rita Requester", { exact: true }).fill("");

  await closeTicket(page);
});

/**
 * A comment that is on its way to the server and the box below it: the answer used to empty
 * the box, whatever it held by then. An agent who sends a reply and goes straight on with a
 * note for the team lost the start of that note.
 */
test("a note started while the reply is still being sent is not wiped when the reply arrives", async ({ browser, page }) => {
  const key = await newTicket(browser, unique("Badge reader beeps twice"));
  await signIn(page, "agent", `/i/${key}`);

  // The server's answer to the reply is held back until the agent has gone on typing.
  let release = () => {};
  const held = new Promise<void>((resolve) => (release = resolve));
  await page.route(
    (url) => url.pathname.endsWith(`/issues/${key}/comments`),
    async (route) => {
      if (route.request().method() !== "POST") return route.fallback();
      const response = await route.fetch();
      await held;
      await route.fulfill({ response });
    },
  );

  const reply = unique("We are sending someone over");
  await page.getByLabel("Reply to Rita Requester", { exact: true }).fill(reply);
  const posted = page.waitForRequest((request) => request.method() === "POST" && request.url().endsWith(`/issues/${key}/comments`));
  await page.getByRole("button", { name: "Send reply" }).click();
  await posted;
  const note = unique("Internal: second reader this month, ask the supplier");
  await page.getByText("Internal note", { exact: true }).click();
  await page.getByLabel("Add an internal note", { exact: true }).fill(note);
  release();

  // The reply is in the conversation; the note is still in the box, still for the team only.
  await expect(page.getByRole("listitem").filter({ hasText: reply })).toBeVisible();
  await expect(page.getByLabel("Add an internal note", { exact: true })).toHaveValue(note);
  await expect(page.getByRole("radio", { name: "Internal note" })).toBeChecked();
  // It also survives a reload, as any draft does.
  await page.reload();
  await expect(page.getByLabel("Add an internal note", { exact: true })).toHaveValue(note);

  await page.getByRole("button", { name: "Add internal note" }).click();
  await expect(page.getByRole("listitem").filter({ hasText: note })).toBeVisible();
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  const seen = await (await requester.request.get(`/api/v1/portal/tickets/${key}`)).text();
  expect(seen).toContain(reply);
  expect(seen).not.toContain(note);
  await requester.close();

  await closeTicket(page);
});
