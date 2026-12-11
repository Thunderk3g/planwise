import { expect, test } from "@playwright/test";

import { choose, raiseTicket, signIn, unique } from "./helpers";

// seed-e2e sets up the help desk: project DESK ("E2E Help desk") with the request type
// "IT problem", the agent Arjun Agent, the requester Rita Requester, and one old ticket.
const OLD_TICKET = "Printer on the second floor is offline";

test("a requester lands in the portal, raises a ticket, follows it and resolves it", async ({ page }) => {
  await signIn(page, "requester");
  await expect(page).toHaveURL(/\/portal$/);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("How can we help, Rita?");
  // The portal is all a requester gets: no projects, and the app's pages send them back.
  await expect(page.getByRole("link", { name: "Projects" })).toHaveCount(0);
  await page.goto("/projects");
  await expect(page).toHaveURL(/\/portal$/);

  const title = unique("Laptop won't charge");
  await page.getByRole("list", { name: "E2E Help desk" }).getByRole("link", { name: /IT problem/ }).click();
  await expect(page).toHaveURL(/\/portal\/new\?desk=DESK&type=/);
  await expect(page.getByText("Tell us which device it is")).toBeVisible();
  await page.getByLabel("Summary").fill(title);
  await page.getByLabel("Details", { exact: true }).fill("The light stays off when I plug it in.");
  await page.getByRole("button", { name: "Send request" }).click();

  await expect(page).toHaveURL(/\/portal\/t\/DESK-\d+$/);
  const ticketUrl = page.url();
  await expect(page.getByRole("heading", { level: 1 })).toContainText(title);
  await expect(page.getByText("No replies yet.")).toBeVisible();

  await page.goto("/portal/tickets");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("My tickets");
  await expect(page.getByRole("link", { name: title })).toBeVisible();
  await expect(page.getByRole("link", { name: OLD_TICKET })).toBeVisible();

  await page.getByRole("link", { name: title }).click();
  await expect(page).toHaveURL(ticketUrl);
  await page.getByRole("button", { name: "Mark as resolved" }).click();
  await page.getByRole("alertdialog").getByRole("button", { name: "Mark as resolved" }).click();
  await expect(page.getByText("How did we do?")).toBeVisible();
  await page.goto("/portal/tickets?state=closed");
  await expect(page.getByRole("link", { name: title })).toBeVisible();
  await page.goto("/portal/tickets?state=open");
  await expect(page.getByRole("link", { name: OLD_TICKET })).toBeVisible();
  await expect(page.getByRole("link", { name: title })).toHaveCount(0);
});

test("a requester has their own settings page in the portal", async ({ page }) => {
  await signIn(page, "requester");
  await page.getByRole("button", { name: /^Account:/ }).click();
  await page.getByRole("menuitem", { name: "Your settings" }).click();
  await expect(page).toHaveURL(/\/portal\/settings$/);
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Your settings");
  // It is a portal page: no way into the projects from it.
  await expect(page.getByRole("link", { name: "Projects" })).toHaveCount(0);
  await expect(page.getByLabel("Current password")).toBeVisible();
  await expect(page.getByLabel("New password")).toBeVisible();

  // A choice saves at once, with no Save button. Then put it back. (The desktop and phone runs
  // share this account, so the check is on what was sent and answered, not on a reload.)
  const emailMe = page.getByLabel("Email me");
  const saved = (mode: string) =>
    page.waitForResponse((r) => r.url().endsWith("/api/v1/me/preferences") && r.request().method() === "PUT" && r.request().postDataJSON().email_mode === mode);
  const daily = saved("daily");
  await choose(page, emailMe, "Once a day, as a summary at 08:00");
  expect((await daily).ok()).toBe(true);
  await expect(page.getByText("Notification settings saved.").first()).toBeVisible();
  const immediate = saved("immediate");
  await choose(page, emailMe, "Right away, for each update");
  expect((await immediate).ok()).toBe(true);
});

test("an agent answers from the queue; the requester sees the reply, not the internal note", async ({ browser }) => {
  test.slow(); // two people, two browsers, a dozen round trips
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  const title = unique("Wi-Fi drops in the meeting room");
  const key = await raiseTicket(requester, title, "It drops every few minutes.");

  const agent = await browser.newPage();
  await signIn(agent, "agent", "/p/DESK/queue");
  await agent.getByRole("link", { name: title }).click();
  await expect(agent).toHaveURL(new RegExp(`/i/${key}$`));
  const panel = agent.getByRole("region", { name: "Help desk ticket" });
  await expect(panel).toContainText("Rita Requester");
  await expect(panel).toContainText("IT problem");

  const reply = unique("Please restart the access point");
  await agent.getByLabel("Reply to Rita Requester", { exact: true }).fill(reply);
  await agent.getByRole("button", { name: "Send reply" }).click();
  await expect(agent.getByRole("tabpanel").getByText(reply)).toBeVisible();
  const note = unique("Internal: the access point is out of warranty");
  await agent.getByText("Internal note", { exact: true }).click();
  await agent.getByLabel("Add an internal note", { exact: true }).fill(note);
  await agent.getByRole("button", { name: "Add internal note" }).click();
  await expect(agent.getByRole("tabpanel").getByText(note)).toBeVisible();

  await requester.goto(`/portal/t/${key}`);
  await expect(requester.getByText(reply)).toBeVisible();
  await expect(requester.getByText("Support team", { exact: true })).toBeVisible();
  await expect(requester.getByText("The team is waiting for your reply.")).toBeVisible();
  await expect(requester.getByText(note)).toHaveCount(0);
  const api = await requester.request.get(`/api/v1/portal/tickets/${key}`);
  expect(await api.text()).not.toContain(note);
  // The reply is under the requester's bell; the note is not.
  const notices = await (await requester.request.get("/api/v1/notifications")).text();
  expect(notices).toContain(key);
  expect(notices).not.toContain(note);

  // The agent resolves it; the requester sees that and rates the help.
  await choose(agent, agent.getByLabel("Status"), "Done");
  await expect(panel).toContainText("Time to resolve");
  await requester.reload();
  await expect(requester.getByText("This request is resolved. Sending a reply opens it again.")).toBeVisible();
  await requester.locator("label", { hasText: "5 of 5" }).click();
  await requester.getByRole("button", { name: "Send rating" }).click();
  await expect(requester.getByText("Your rating")).toBeVisible();
  await agent.reload();
  await expect(agent.getByRole("region", { name: "Help desk ticket" })).toContainText("Satisfaction");
  // Resolved tickets leave the open queue and show under Resolved.
  await agent.goto("/p/DESK/queue?view=resolved");
  await expect(agent.getByRole("link", { name: title })).toBeVisible();
  await requester.close();
  await agent.close();
});

test("an admin adds a client and assigns it to a ticket", async ({ browser, page }) => {
  const requester = await browser.newPage();
  await signIn(requester, "requester");
  const title = unique("New monitor for the front desk");
  const key = await raiseTicket(requester, title);
  await requester.close();

  await signIn(page, "admin", "/admin/clients");
  const client = unique("Everest Trading");
  await page.getByRole("button", { name: "Add client" }).click();
  const dialog = page.getByRole("dialog", { name: "Add a client" });
  await dialog.getByLabel("Client name").fill(client);
  await dialog.getByRole("button", { name: "Add client" }).click();
  await expect(dialog).toBeHidden();
  // The name is the row's header cell; the cells after it are People, Projects, Open tickets
  // (a phone hides the first two, so count the cells in the markup, not the visible ones).
  const row = page.getByRole("row", { name: new RegExp(client) });
  await expect(row).toBeVisible();
  await expect(row.locator("td").nth(2)).toHaveText("0");

  await page.goto(`/i/${key}`);
  const panel = page.getByRole("region", { name: "Help desk ticket" });
  await panel.getByLabel("Client").selectOption({ label: client });
  await page.getByRole("tab", { name: "History" }).click();
  await expect(page.getByText(`changed the client from none to ${client}`)).toBeVisible();

  await page.goto("/admin/clients");
  await expect(page.getByRole("row", { name: new RegExp(client) }).locator("td").nth(2)).toHaveText("1");
  // The client picker for people offers it too.
  await page.goto("/admin");
  await page.getByRole("button", { name: "Invite someone" }).click();
  const invite = page.getByRole("dialog", { name: "Invite someone" });
  await expect(invite.getByLabel(/^Client/).getByRole("option", { name: client })).toBeAttached();
  await invite.getByRole("button", { name: "Cancel" }).click();

  // Close the ticket, so that repeated runs don't fill the open queue.
  await page.goto(`/i/${key}`);
  await choose(page, page.getByLabel("Status"), "Done");
  await expect(page.getByRole("region", { name: "Help desk ticket" })).toContainText("Time to resolve");
});

test("the support overview and the SLA report show the desk's tickets", async ({ page }) => {
  await signIn(page, "admin", "/support");
  await expect(page.getByRole("heading", { level: 1 })).toHaveText("Support");
  await expect(page.getByText("Missed an SLA target")).toBeVisible();
  await expect(page.getByRole("heading", { name: "By client" })).toBeVisible();
  await expect(page.getByRole("main").getByRole("link", { name: "E2E Help desk" })).toBeVisible();

  await page.getByRole("link", { name: "SLA report" }).click();
  await expect(page).toHaveURL(/\/support\?tab=sla$/);
  await expect(page.getByText("L1 targets crossed")).toBeVisible();
  // The seeded ticket was raised three days ago and never answered: both targets are breached.
  const rows = page.getByRole("row", { name: new RegExp(OLD_TICKET) });
  await expect(rows).toHaveCount(2);
  await expect(rows.first()).toContainText("Breached");
  await expect(rows.first()).toContainText("E2E Help desk");

  await page.getByRole("link", { name: "Time report" }).click();
  await expect(page.getByText("Hours logged on tickets count as support")).toBeVisible();
  await expect(page.getByText("Implementation", { exact: true }).first()).toBeVisible();
});
