import { expect, type Page } from "@playwright/test";

export const PASSWORD = "e2e password 123";
export const PEOPLE = {
  admin: "e2e-admin@example.com",
  member: "e2e-member@example.com",
  viewer: "e2e-viewer@example.com",
  outsider: "e2e-outsider@example.com",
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
