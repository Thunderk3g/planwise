import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { signIn, unique } from "./helpers";

async function csrfOf(page: Page): Promise<string> {
  return (await (await page.request.get("/api/v1/auth/me")).json()).csrf_token as string;
}

async function addClient(page: Page, name: string): Promise<string> {
  const created = await page.request.post("/api/v1/admin/clients", { data: { name }, headers: { "X-CSRF-Token": await csrfOf(page) } });
  expect(created.status()).toBe(201);
  return (await created.json()).id as string;
}

/** Start from "No client", whatever an earlier run left behind. */
async function clearClient(page: Page, email: string) {
  const people = (await (await page.request.get("/api/v1/admin/users")).json()).users as { id: string; email: string }[];
  const person = people.find((user) => user.email === email);
  expect(person).toBeTruthy();
  const cleared = await page.request.patch(`/api/v1/admin/users/${person!.id}`, {
    data: { client_id: null },
    headers: { "X-CSRF-Token": await csrfOf(page) },
  });
  expect(cleared.status()).toBe(200);
}

// The desktop and the phone run at the same time against one server: one person each.
const PERSON = {
  desktop: { name: "Oscar Outsider", email: "e2e-outsider@example.com" },
  phone: { name: "Vina Viewer", email: "e2e-viewer@example.com" },
};

/**
 * Moving an account to another client changes what a customer can see. It used to be a select
 * in the people table that saved on every change, so each arrow key on the way to a client
 * was a real move. It is now a dialog from the row's menu: choosing saves nothing, the dialog
 * says what Save will do, and Save sends one request.
 */
test("the people table asks before it changes someone's client, and saves once", async ({ page }, testInfo) => {
  const person = testInfo.project.name === "phone" ? PERSON.phone : PERSON.desktop;
  await signIn(page, "admin");
  await clearClient(page, person.email);
  // Two clients, so that the keyboard passes one on its way to the other.
  const first = unique("Aaa Client");
  const second = unique("Aab Client");
  await addClient(page, first);
  const secondId = await addClient(page, second);
  await page.goto("/admin");

  const saves: string[] = [];
  page.on("request", (request) => {
    if (request.method() === "PATCH" && /\/api\/v1\/admin\/users\//.test(request.url())) saves.push(request.postData() ?? "");
  });
  const menu = page.getByRole("button", { name: `Actions for ${person.name}` });
  const openDialog = async () => {
    await menu.click();
    await page.getByRole("menuitem", { name: "Change client" }).click();
    const dialog = page.getByRole("dialog", { name: `Client for ${person.name}` });
    await expect(dialog.getByLabel("Client").getByRole("option", { name: second })).toBeAttached();
    return dialog;
  };

  // Chosen, then "Cancel": the dialog said what Save would do, and nothing is saved.
  let dialog = await openDialog();
  await expect(dialog.getByRole("button", { name: "Save" })).toBeDisabled();
  await dialog.getByLabel("Client").selectOption({ label: second });
  await expect(dialog.getByText(`Put ${person.name} in ${second}?`)).toBeVisible();
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(dialog).toHaveCount(0);
  // The focus is back on the row's menu, where the dialog came from.
  await expect(menu).toBeFocused();
  expect(saves).toHaveLength(0);

  // With the keyboard: every arrow key lands on another client; nothing is saved on the way.
  dialog = await openDialog();
  const select = dialog.getByLabel("Client");
  await expect(select).toHaveValue("");
  await select.focus();
  const options = await select.getByRole("option").allTextContents();
  for (let i = 0; i < options.indexOf(second); i += 1) await select.press("ArrowDown");
  await expect(select).toHaveValue(secondId);
  await expect(dialog.getByText(`Put ${person.name} in ${second}?`)).toBeVisible();
  expect(saves).toHaveLength(0);
  await dialog.getByRole("button", { name: "Save" }).click();
  await expect(page.getByText(`Client saved for ${person.name}.`)).toBeVisible();
  await expect(dialog).toHaveCount(0);
  expect(saves).toEqual([JSON.stringify({ client_id: secondId })]);

  // Back to no client, so that the next run starts the same way.
  dialog = await openDialog();
  await expect(dialog.getByLabel("Client")).toHaveValue(secondId);
  await dialog.getByLabel("Client").selectOption({ label: "No client" });
  await expect(dialog.getByText(`Take ${person.name} out of ${second}?`)).toBeVisible();
  await dialog.getByRole("button", { name: "Save" }).click();
  await expect(dialog).toHaveCount(0);
  expect(saves).toHaveLength(2);
  expect(saves[1]).toBe(JSON.stringify({ client_id: null }));
});
