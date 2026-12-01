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
