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
 * The Client select in the people table moves an account to another client. It used to save
 * on every change of the select, so each arrow key on the way to a client was a real move.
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
  const select = page.getByLabel(`Client for ${person.name}`);
  await expect(select.getByRole("option", { name: second })).toBeAttached();

  const saves: string[] = [];
  page.on("request", (request) => {
    if (request.method() === "PATCH" && /\/api\/v1\/admin\/users\//.test(request.url())) saves.push(request.postData() ?? "");
  });
  const questions: string[] = [];
  let answer = false;
  page.on("dialog", (dialog) => {
    questions.push(dialog.message());
    void (answer ? dialog.accept() : dialog.dismiss());
  });

  // Chosen, then "Cancel": nothing is saved and the select shows the saved client again.
  await select.selectOption({ label: second });
  await expect.poll(() => questions.length).toBe(1);
  expect(questions[0]).toContain(`Put ${person.name} in ${second}?`);
  await expect(select).toHaveValue("");
  expect(saves).toHaveLength(0);

  // With the keyboard: every arrow key lands on another client; only where it stops is asked about.
  await select.focus();
  const options = await select.getByRole("option").allTextContents();
  for (let i = 0; i < options.indexOf(second); i += 1) await select.press("ArrowDown");
  expect(saves).toHaveLength(0);
  expect(questions).toHaveLength(1);
  answer = true;
  await select.press("Tab");
  await expect.poll(() => questions.length).toBe(2);
  await expect(select).toHaveValue(secondId);
  expect(saves).toEqual([JSON.stringify({ client_id: secondId })]);

  // Back to no client, so that the next run starts the same way.
  await select.selectOption({ label: "No client" });
  await expect.poll(() => questions.length).toBe(3);
  expect(questions[2]).toContain(`Take ${person.name} out of ${second}?`);
  await expect(select).toHaveValue("");
  expect(saves).toHaveLength(2);
});
