import { expect, test } from "@playwright/test";

import { signIn } from "./helpers";

/**
 * People pickers must offer everyone, not the first page of the directory. GET /users answers
 * a page at a time and says the total in X-Total-Count.
 */

test("the directory is read in pages that say how many people there are", async ({ page }) => {
  await signIn(page, "admin");
  const all = await page.request.get("/api/v1/users?limit=200");
  expect(all.status()).toBe(200);
  const everyone = (await all.json()) as { id: string; display_name: string }[];
  const total = Number(all.headers()["x-total-count"]);
  expect(total).toBeGreaterThanOrEqual(4);
  if (total <= 200) expect(everyone).toHaveLength(total);

  // Two at a time: the pages follow on from each other, in the same order, with the same total.
  const firstPage = await page.request.get("/api/v1/users?limit=2&offset=0");
  const secondPage = await page.request.get("/api/v1/users?limit=2&offset=2");
  expect(Number(firstPage.headers()["x-total-count"])).toBe(total);
  expect(Number(secondPage.headers()["x-total-count"])).toBe(total);
  const paged = [...((await firstPage.json()) as { id: string }[]), ...((await secondPage.json()) as { id: string }[])];
  expect(paged.map((person) => person.id)).toEqual(everyone.slice(0, 4).map((person) => person.id));

  // Past the end is an empty page, not an error; a page size outside 1 to 200 is refused.
  const past = await page.request.get(`/api/v1/users?limit=2&offset=${total}`);
  expect(await past.json()).toEqual([]);
  expect((await page.request.get("/api/v1/users?limit=0")).status()).toBe(422);
  expect((await page.request.get("/api/v1/users?limit=201")).status()).toBe(422);
});

test("the owner picker offers people beyond the first page of the directory", async ({ page }) => {
  await signIn(page, "admin");
  // Make the directory longer than one page: 200 other people come first, and the real
  // people follow on the second page. The total covers both.
  const filler = Array.from({ length: 200 }, (_, i) => ({
    id: `00000000-0000-4000-8000-${String(i).padStart(12, "0")}`,
    display_name: `Aaa Filler ${String(i).padStart(3, "0")}`,
    email: `filler-${i}@example.com`,
  }));
  const offsets: number[] = [];
  await page.route(
    (url) => url.pathname === "/api/v1/users",
    async (route) => {
      const url = new URL(route.request().url());
      const offset = Number(url.searchParams.get("offset") ?? "0");
      offsets.push(offset);
      url.searchParams.set("offset", String(Math.max(0, offset - filler.length)));
      const real = await route.fetch({ url: url.toString() });
      const total = Number(real.headers()["x-total-count"]) + filler.length;
      const headers = { ...real.headers(), "x-total-count": String(total) };
      if (offset < filler.length) await route.fulfill({ status: 200, headers, json: filler.slice(offset) });
      else await route.fulfill({ response: real, headers });
    },
  );

  await page.goto("/projects");
  await page.getByRole("button", { name: "New project" }).click();
  const owner = page.getByRole("dialog").getByLabel("Owner");
  await expect(owner.getByRole("option", { name: /Aaa Filler 000/ })).toBeAttached();
  // Vina is on the second page: a picker that read only the first could never choose her.
  await expect(owner.getByRole("option", { name: /Vina Viewer/ })).toBeAttached();
  await owner.selectOption({ label: await owner.getByRole("option", { name: /Vina Viewer/ }).innerText() });
  expect(offsets).toContain(200);
});
