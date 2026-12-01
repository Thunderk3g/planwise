import { defineConfig, devices } from "@playwright/test";

// Runs against the full compose stack through Caddy (scripts/e2e.sh).
export default defineConfig({
  testDir: "./tests",
  timeout: 30_000,
  retries: process.env.CI ? 1 : 0,
  reporter: [["list"], ["html", { open: "never", outputFolder: "playwright-report" }]],
  use: {
    baseURL: process.env.BASE_URL ?? "https://taskhub.test",
    // Caddy's internal CA in test stacks.
    ignoreHTTPSErrors: true,
    trace: "retain-on-failure",
  },
  projects: [
    { name: "desktop", use: { ...devices["Desktop Chrome"] } },
    { name: "phone", use: { ...devices["Pixel 7"] }, testIgnore: /http\.spec\.ts/ },
  ],
});
