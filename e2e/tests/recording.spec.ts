import { expect, test } from "@playwright/test";

import type { Page } from "@playwright/test";

import { signIn } from "./helpers";

/**
 * Closing the recording dialog while it is still starting must leave nothing behind: no
 * microphone left on, no recording being sent, no meeting in the list.
 *
 * The microphone and the Meetings set-up are stood in for here (a test server has no speech
 * service keys and a test browser no microphone); the dialog under test is the real one.
 */

const MEETINGS = "/api/v1/projects/E2E/meetings";

/** A microphone that takes `delay` ms to be allowed; the page records what happens to it. */
async function fakeMicrophone(page: Page, delay: number) {
  await page.addInitScript((wait) => {
    const state = { asked: 0, tracks: [] as MediaStreamTrack[] };
    (window as unknown as { __mic: typeof state }).__mic = state;
    navigator.mediaDevices.getUserMedia = async () => {
      state.asked += 1;
      await new Promise((resolve) => setTimeout(resolve, wait));
      const stream = new AudioContext().createMediaStreamDestination().stream;
      state.tracks.push(...stream.getTracks());
      return stream;
    };
  }, delay);
}

const microphone = (page: Page) =>
  page.evaluate(() => {
    const state = (window as unknown as { __mic: { asked: number; tracks: MediaStreamTrack[] } }).__mic;
    return { asked: state.asked, tracks: state.tracks.map((track) => track.readyState) };
  });

/** Meetings reads as set up, whatever the test server has. */
async function meetingsReady(page: Page) {
  await page.route(
    (url) => url.pathname === MEETINGS,
    async (route) => {
      if (route.request().method() !== "GET") return route.fallback();
      const real = await route.fetch();
      await route.fulfill({ response: real, json: { ...(await real.json()), ready: true } });
    },
  );
}

async function openRecordDialog(page: Page, name: string) {
  await page.goto("/p/E2E/meetings");
  // With no meetings yet the empty list offers the button too: the one at the top is always there.
  await page.getByRole("button", { name: "Record meeting" }).first().click();
  const dialog = page.getByRole("dialog");
  await dialog.getByLabel("Meeting name").fill(name);
  await dialog.getByRole("checkbox").check();
  return dialog;
}

test("cancelling while the microphone is being allowed starts nothing", async ({ page }) => {
  await signIn(page, "admin");
  await fakeMicrophone(page, 2000);
  await meetingsReady(page);
  const writes: string[] = [];
  page.on("request", (request) => {
    if (request.method() !== "GET" && new URL(request.url()).pathname.startsWith(MEETINGS)) writes.push(`${request.method()} ${new URL(request.url()).pathname}`);
  });

  const dialog = await openRecordDialog(page, "Cancelled at the microphone prompt");
  await dialog.getByRole("button", { name: "Start recording" }).click();
  await expect.poll(async () => (await microphone(page)).asked).toBe(1);
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(page.getByRole("dialog")).toHaveCount(0);

  // The microphone is allowed after the dialog has gone: it must be switched off again.
  await expect.poll(async () => (await microphone(page)).tracks, { timeout: 10_000 }).toEqual(["ended"]);
  await page.waitForTimeout(1500);
  expect(writes).toEqual([]);
});

test("cancelling while the meeting is being created deletes it and sends no recording", async ({ page }) => {
  await signIn(page, "admin");
  await fakeMicrophone(page, 0);
  await meetingsReady(page);
  const id = "11111111-2222-4333-8444-555555555555";
  const writes: string[] = [];
  await page.route(
    (url) => url.pathname.startsWith(MEETINGS),
    async (route) => {
      const request = route.request();
      const path = new URL(request.url()).pathname;
      if (request.method() === "GET") return route.fallback();
      writes.push(`${request.method()} ${path.replace(MEETINGS, "")}`);
      if (request.method() === "POST" && path === MEETINGS) {
        // The server is slow to answer; the person cancels meanwhile.
        await new Promise((resolve) => setTimeout(resolve, 2000));
        return route.fulfill({ status: 201, json: { id, title: "Cancelled while starting", status: "uploading", source: "recording" } });
      }
      if (request.method() === "DELETE") return route.fulfill({ status: 204, body: "" });
      return route.fulfill({ status: 200, json: {} });
    },
  );

  const dialog = await openRecordDialog(page, "Cancelled while starting");
  await dialog.getByRole("button", { name: "Start recording" }).click();
  await expect.poll(() => writes).toEqual(["POST "]);
  await dialog.getByRole("button", { name: "Cancel" }).click();
  await expect(page.getByRole("dialog")).toHaveCount(0);

  // Once the meeting exists it is deleted again; no part of a recording is ever sent.
  await expect.poll(() => writes, { timeout: 10_000 }).toEqual(["POST ", `DELETE /${id}`]);
  await expect.poll(async () => (await microphone(page)).tracks.every((state) => state === "ended"), { timeout: 10_000 }).toBe(true);
  await page.waitForTimeout(1500);
  expect(writes.filter((write) => write.includes("/parts/"))).toEqual([]);
  expect(writes).toHaveLength(2);
});
