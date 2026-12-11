import { expect, type Locator, type Page } from "@playwright/test";

export const PASSWORD = "e2e password 123";
export const PEOPLE = {
  admin: "e2e-admin@example.com",
  member: "e2e-member@example.com",
  viewer: "e2e-viewer@example.com",
  outsider: "e2e-outsider@example.com",
  // The help desk (project DESK): one agent, and one requester who only uses the portal.
  agent: "e2e-agent@example.com",
  requester: "e2e-requester@example.com",
} as const;

export async function signIn(page: Page, who: keyof typeof PEOPLE, next = "/") {
  await page.goto(next === "/" ? "/login" : `/login?next=${encodeURIComponent(next)}`);
  await page.getByLabel("Email").fill(PEOPLE[who]);
  await page.getByLabel("Password").fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page).not.toHaveURL(/\/login/);
}

/** A title no other run has used, so repeated runs against one stack don't collide. */
export function unique(prefix: string) {
  return `${prefix} ${Date.now().toString(36)}${Math.floor(Math.random() * 1000)}`;
}

/** A real 1x1 PNG. */
export const PNG_1X1 = Buffer.from(
  "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==",
  "base64",
);

/** Create an issue through the API as the signed-in page's user; returns its key. */
export async function createIssue(page: Page, title: string, project = "E2E"): Promise<string> {
  const me = await page.request.get("/api/v1/auth/me");
  const csrf = (await me.json()).csrf_token as string;
  const response = await page.request.post(`/api/v1/projects/${project}/issues`, {
    data: { title },
    headers: { "X-CSRF-Token": csrf },
  });
  expect(response.status()).toBe(201);
  return (await response.json()).key as string;
}

/** Raise a ticket on the E2E help desk through the portal API as the signed-in requester; returns its key. */
export async function raiseTicket(page: Page, title: string, description = ""): Promise<string> {
  const me = await page.request.get("/api/v1/auth/me");
  const csrf = (await me.json()).csrf_token as string;
  const desks = (await (await page.request.get("/api/v1/portal/desks")).json()) as {
    key: string;
    request_types: { id: string; name: string }[];
  }[];
  const type = desks.find((d) => d.key === "DESK")?.request_types.find((t) => t.name === "IT problem");
  expect(type, "seed-e2e sets up the DESK help desk with the IT problem request type").toBeTruthy();
  const response = await page.request.post("/api/v1/portal/desks/DESK/tickets", {
    data: { request_type_id: type!.id, title, description },
    headers: { "X-CSRF-Token": csrf },
  });
  expect(response.status()).toBe(201);
  return (await response.json()).key as string;
}

/**
 * Choose from a shadcn (Radix) Select. It is not a <select>: the field is a button with the
 * role "combobox", and its options are in a listbox that opens over the page, outside any
 * dialog the field is in. So `selectOption` does not work; this does.
 *
 *   await choose(page, dialog.getByLabel("Priority"), "High");
 *
 * A plain <select> (NativeSelect: Assignee, Epic, the board's "Move to…") still takes
 * `selectOption`.
 */
export async function choose(page: Page, field: Locator, option: string) {
  await expect(field).toHaveRole("combobox");
  await field.click();
  await page.getByRole("listbox").getByRole("option", { name: option, exact: true }).click();
  await expect(field).toContainText(option);
}

/** The "Create" button in the top bar of every page (the dialog has a Create button too). */
export function createButton(page: Page) {
  return page.getByRole("banner").getByRole("button", { name: "Create", exact: true });
}

/**
 * On a phone, a long row of filters is folded behind one "Filters" button (FilterBar with
 * `collapsible`). This opens it; on a wide screen, where the filters are always in view, it
 * does nothing.
 */
export async function showFilters(page: Page) {
  const fold = page.getByRole("button", { name: /^Filters/ });
  if ((await fold.isVisible()) && (await fold.getAttribute("aria-expanded")) === "false") await fold.click();
}
