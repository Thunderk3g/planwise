import { defineConfig, devices } from "@playwright/test";

// Runs against the full compose stack through Caddy (scripts/e2e.sh).
export default defineConfig({
  testDir: "./tests",
  timeout: 45_000,
  expect: { timeout: 10_000 },
  // A few workers: traces are written to a bind mount, and the tests share accounts.
  workers: 4,
  retries: process.env.CI ? 1 : 0,
  reporter: [["list"], ["html", { open: "never", outputFolder: "playwright-report" }]],
  use: {
    baseURL: process.env.BASE_URL ?? "https://planwise.test",
    // Caddy's internal CA in test stacks.
    ignoreHTTPSErrors: true,
    trace: "retain-on-failure",
  },
  projects: [
    { name: "desktop", use: { ...devices["Desktop Chrome"] } },
    { name: "phone", use: { ...devices["Pixel 7"] }, testIgnore: /(http|img)\.spec\.ts/ },
    // Attachment images must display in every engine despite Content-Disposition: attachment.
    { name: "firefox", use: { ...devices["Desktop Firefox"] }, testMatch: /img\.spec\.ts/ },
    { name: "webkit", use: { ...devices["Desktop Safari"] }, testMatch: /img\.spec\.ts/ },
  ],
});
