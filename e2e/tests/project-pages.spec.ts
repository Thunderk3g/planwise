import { expect, test } from "@playwright/test";

import { choose, signIn, unique } from "./helpers";

// Project settings, pages, the calendar's events and the reports: the flows that save,
// confirm and delete. Each test removes what it made, so repeated runs do not pile up.

test("project settings: the sections are links, and a label is added, recoloured and deleted after a confirmation", async ({ page }) => {
  await signIn(page, "admin", "/p/E2E/settings");
  const tabs = page.getByRole("navigation", { name: "Settings" });
  await expect(tabs.getByRole("link", { name: "General" })).toHaveAttribute("aria-current", "page");
  await tabs.getByRole("link", { name: "Labels" }).click();
  await expect(page).toHaveURL(/\/p\/E2E\/settings\?tab=labels$/);
  await expect(page.getByRole("heading", { name: "Labels", exact: true })).toBeVisible();

  const label = unique("Label");
  await page.getByLabel("New label").fill(label);
  await choose(page, page.getByLabel("Colour", { exact: true }), "Green");
  await page.getByRole("button", { name: "Add label" }).click();
  await expect(page.getByText("Label added.")).toBeVisible();
  await expect(page.getByLabel(`Name of label ${label}`)).toHaveValue(label);
  await expect(page.getByLabel(`Colour of ${label}`)).toContainText("Green");

  await choose(page, page.getByLabel(`Colour of ${label}`), "Purple");
  await expect(page.getByText("Colour saved.")).toBeVisible();

  await page.getByRole("button", { name: `Delete the label ${label}` }).click();
  const confirm = page.getByRole("alertdialog", { name: `Delete the label “${label}”?` });
  await confirm.getByRole("button", { name: "Cancel" }).click();
  await expect(page.getByLabel(`Name of label ${label}`)).toBeVisible();
  await page.getByRole("button", { name: `Delete the label ${label}` }).click();
  await confirm.getByRole("button", { name: "Delete" }).click();
  await expect(page.getByText("Label deleted.")).toBeVisible();
  await expect(page.getByLabel(`Name of label ${label}`)).toHaveCount(0);
});

test("project settings: archiving asks first, and each tab of the project has a switch", async ({ page }) => {
  await signIn(page, "admin", "/p/E2E/settings");
  await page.getByRole("button", { name: "Archive project" }).click();
  const confirm = page.getByRole("alertdialog", { name: /^Archive / });
  await expect(confirm).toContainText("no one can change anything");
  await confirm.getByRole("button", { name: "Cancel" }).click();
  await expect(confirm).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Archive project" })).toBeEnabled();

  // The switches change the project for everyone at once, and other tests use its tabs at
  // the same time, so this only checks that they are there and on.
  await page.getByRole("navigation", { name: "Settings" }).getByRole("link", { name: "Tabs" }).click();
  for (const name of ["Dashboard", "Gantt", "Calendar", "Documents", "Pages"]) {
    await expect(page.getByRole("switch", { name })).toBeChecked();
  }
});

test("a page is written, edited and deleted after a confirmation", async ({ page }) => {
  await signIn(page, "admin", "/p/E2E/pages");
  const title = unique("Plan");
  await page.getByRole("button", { name: /^(New page|Write the first page)$/ }).click();
  await page.getByLabel("Title").fill(title);
  await page.getByRole("textbox", { name: "Text" }).fill("First line of the plan.");
  await page.getByRole("button", { name: "Save page" }).click();
  await expect(page.getByText("Page created.")).toBeVisible();
  await expect(page.getByRole("heading", { name: title })).toBeVisible();
  await expect(page.getByText("First line of the plan.")).toBeVisible();

  await page.getByRole("button", { name: "Edit" }).click();
  await page.getByRole("textbox", { name: "Text" }).fill("Second version of the plan.");
  await page.getByRole("button", { name: "Save page" }).click();
  await expect(page.getByText("Page saved.")).toBeVisible();
  await expect(page.getByText("Second version of the plan.")).toBeVisible();

  await page.getByRole("button", { name: "Delete" }).click();
  await page.getByRole("alertdialog", { name: `Delete the page “${title}”?` }).getByRole("button", { name: "Delete" }).click();
  await expect(page.getByText("Page deleted.")).toBeVisible();
  await expect(page.getByRole("heading", { name: title })).toHaveCount(0);
});

test("the project calendar: a reminder is added, opened and deleted after a confirmation", async ({ page }) => {
  // As a member: the calendar lists events for the project's members.
  await signIn(page, "member", "/p/E2E/calendar");
  // A quiet day three months ahead, so the entry is never hidden behind "+N more".
  const now = new Date();
  const day = new Date(Date.UTC(now.getUTCFullYear(), now.getUTCMonth() + 3, 20)).toISOString().slice(0, 10);
  const title = unique("Renew licence");
  await page.getByRole("button", { name: "Add event or reminder" }).click();
  const dialog = page.getByRole("dialog", { name: "Add to the calendar" });
  await dialog.getByRole("radio", { name: /Reminder/ }).click();
  await dialog.getByLabel("Title").fill(title);
  await dialog.getByLabel("Date").fill(day);
  await dialog.getByLabel("Starts").fill("10:00");
  await dialog.getByLabel("Ends").fill("09:00");
  await expect(dialog.getByText("The end time must be after the start time.")).toBeVisible();
  await expect(dialog.getByRole("button", { name: "Add" })).toBeDisabled();
  await dialog.getByLabel("Ends").fill("11:00");
  await dialog.getByRole("button", { name: "Add" }).click();
  await expect(page.getByText("Reminder added.")).toBeVisible();
  await expect(dialog).toHaveCount(0);

  for (let i = 0; i < 3; i++) await page.getByRole("button", { name: "Next month" }).click();
  const entry = page.getByRole("button", { name: new RegExp(title) });
  // If earlier runs left entries on that day, the new one may sit behind "+N more".
  const more = page.getByRole("gridcell").filter({ has: page.getByRole("button", { name: /^Add an event or reminder on 20 / }) }).getByRole("button", { name: /more$/ });
  await expect(entry.or(more).first()).toBeVisible();
  if (!(await entry.count())) await more.click();
  await entry.click();
  const edit = page.getByRole("dialog", { name: "Edit reminder" });
  await expect(edit.getByLabel("Title")).toHaveValue(title);
  await edit.getByRole("button", { name: "Delete" }).click();
  await page.getByRole("alertdialog", { name: `Delete “${title}”?` }).getByRole("button", { name: "Delete" }).click();
  await expect(page.getByText("Reminder deleted.")).toBeVisible();
  await expect(page.getByRole("button", { name: new RegExp(title) })).toHaveCount(0);
});

test("reports: choose a project and a period, and the download and print actions are offered", async ({ page }) => {
  await signIn(page, "admin", "/reports");
  await page.getByRole("link", { name: /Project status/ }).click();
  await expect(page).toHaveURL(/\/reports\/status$/);
  await expect(page.getByRole("heading", { level: 1, name: "Project status" })).toBeVisible();
  await expect(page.getByText("Choose a project to see its status report.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Print or save as PDF" })).toBeDisabled();

  await page.getByLabel("Project", { exact: true }).selectOption("E2E");
  await expect(page).toHaveURL(/project=E2E/);
  await expect(page.getByRole("heading", { name: "How the figures are worked out" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Print or save as PDF" })).toBeEnabled();
  await expect(page.getByRole("link", { name: "Download CSV" })).toHaveAttribute("href", /\/api\/v1\/projects\/E2E\/reports\/status\.csv/);

  await page.getByRole("button", { name: "Last 7 days" }).click();
  await expect(page).toHaveURL(/start=\d{4}-\d{2}-\d{2}/);
  await expect(page.getByRole("button", { name: "Last 7 days" })).toHaveAttribute("aria-pressed", "true");
  await expect(page.getByRole("link", { name: "Download CSV" })).toHaveAttribute("href", /start_date=/);
  // Breadcrumb back to the list of reports.
  await page.getByRole("navigation", { name: "breadcrumb" }).getByRole("link", { name: "Reports" }).click();
  await expect(page).toHaveURL(/\/reports$/);
});
