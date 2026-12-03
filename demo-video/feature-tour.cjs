/**
 * Records the Planwise feature tour as a video, against the local demo stack.
 * Run it with demo-video/record.sh (it needs the stack up and freshly seeded).
 *
 * The tour signs in as the demo admin, walks through every feature area and shows a
 * caption for each. It creates one project from the gallery; record.sh archives nothing,
 * so run scripts/demo-reset.sh --yes afterwards if you want the demo data untouched.
 *
 * Narration: when tts/durations.json exists (made by tts.cjs), every caption stays up for
 * at least as long as its spoken line, and the time each caption appears is written to
 * raw/marks.json so that narrate.cjs can lay the voice over the video.
 */
const fs = require("fs");
const { chromium } = require("@playwright/test");

const BASE = process.env.BASE_URL || "https://localhost";
const KEY = process.env.TOUR_KEY || "CPL";
const SIZE = { width: 1440, height: 900 };
const failures = [];
// Seconds of quiet before and after a spoken line; narrate.cjs uses the same lead.
const LEAD = 0.35;
const TAIL = 0.45;
let spokenFor = {};
try {
  spokenFor = JSON.parse(fs.readFileSync(__dirname + "/tts/durations.json", "utf8"));
} catch {
  // No narration: the tour keeps its own pace.
}

(async () => {
  const browser = await chromium.launch();
  const context = await browser.newContext({
    ignoreHTTPSErrors: true,
    viewport: SIZE,
    recordVideo: { dir: "/out/raw", size: SIZE },
  });
  const page = await context.newPage();
  const startedAt = Date.now();
  const marks = [];
  let busyUntil = 0;
  page.setDefaultTimeout(12000);
  const mouse = { x: SIZE.width / 2, y: SIZE.height / 2 };
  const sleep = (ms) => page.waitForTimeout(ms);
  /** Notes when a caption or card appeared, and how long its narration needs. */
  const mark = (at) => {
    marks.push({ at, t: Number(((Date.now() - startedAt) / 1000).toFixed(3)) });
    busyUntil = Date.now() + (LEAD + (spokenFor[at] || 0) + TAIL) * 1000;
  };
  /** Waits until the line for the caption on screen has been spoken. */
  const spoken = async () => {
    const left = busyUntil - Date.now();
    if (left > 0) await sleep(left);
  };
  const settle = async (ms = 500) => {
    await page.waitForLoadState("networkidle", { timeout: 8000 }).catch(() => {});
    await sleep(ms);
  };

  /** Caption bar, title card and a visible cursor, drawn inside the page. */
  async function hud() {
    await page.evaluate(([x, y]) => {
      const hideBanner = () =>
        document.querySelectorAll('[role="status"]').forEach((el) => {
          if ((el.textContent || "").startsWith("Needs attention")) el.style.display = "none";
        });
      hideBanner();
      let root = document.getElementById("vid-hud");
      if (!root) {
        root = document.createElement("div");
        root.id = "vid-hud";
        const style = document.createElement("style");
        style.textContent = `
          #vid-hud { position: fixed; inset: 0; pointer-events: none; z-index: 2147483647; font-family: system-ui, "Segoe UI", sans-serif; }
          #vid-cursor { position: absolute; left: -13px; top: -13px; width: 26px; height: 26px; border-radius: 50%;
            background: rgba(245, 158, 11, .45); border: 2px solid rgba(180, 83, 9, .95); transition: box-shadow .25s, background .25s; }
          #vid-cursor.down { background: rgba(245, 158, 11, .9); box-shadow: 0 0 0 12px rgba(245, 158, 11, .3); }
          #vid-cap { position: absolute; left: 50%; bottom: 28px; transform: translateX(-50%) translateY(20px); max-width: 1100px;
            background: rgba(15, 23, 42, .93); color: #fff; padding: 14px 26px; border-radius: 14px; text-align: center;
            box-shadow: 0 10px 30px rgba(0, 0, 0, .35); opacity: 0; transition: opacity .35s, transform .35s; }
          #vid-cap.on { opacity: 1; transform: translateX(-50%) translateY(0); }
          #vid-cap b { display: block; font-size: 24px; font-weight: 700; letter-spacing: -.01em; }
          #vid-cap span { display: block; font-size: 17px; margin-top: 3px; color: #cbd5e1; }
          #vid-card { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 18px;
            background: linear-gradient(135deg, #0f172a, #1e3a8a); color: #fff; opacity: 0; transition: opacity .5s; text-align: center; padding: 0 80px; }
          #vid-card.on { opacity: 1; }
          #vid-card h1 { font-size: 76px; font-weight: 800; letter-spacing: -.03em; margin: 0; }
          #vid-card p { font-size: 28px; color: #cbd5e1; margin: 0; max-width: 1000px; line-height: 1.4; }
        `;
        const cursor = document.createElement("div");
        cursor.id = "vid-cursor";
        const cap = document.createElement("div");
        cap.id = "vid-cap";
        cap.append(document.createElement("b"), document.createElement("span"));
        const card = document.createElement("div");
        card.id = "vid-card";
        card.append(document.createElement("h1"), document.createElement("p"));
        root.append(style, cursor, cap, card);
        const last = window.__vidCaption;
        if (last) {
          cap.querySelector("b").textContent = last[0];
          cap.querySelector("span").textContent = last[1];
          cap.classList.add("on");
        }
      }
      // A modal <dialog> sits in the browser's top layer, so the captions move into it.
      const host = document.querySelector("dialog[open]") || document.body;
      if (root.parentElement !== host) host.appendChild(root);
      const place = (px, py) => {
        const cursor = document.getElementById("vid-cursor");
        if (cursor) cursor.style.transform = `translate(${px}px, ${py}px)`;
      };
      place(x, y);
      if (!window.__vidHud) {
        window.__vidHud = true;
        window.addEventListener("mousemove", (e) => place(e.clientX, e.clientY), true);
        window.addEventListener(
          "mousedown",
          () => {
            const cursor = document.getElementById("vid-cursor");
            if (!cursor) return;
            cursor.classList.add("down");
            setTimeout(() => cursor.classList.remove("down"), 350);
          },
          true,
        );
        new MutationObserver(hideBanner).observe(document.documentElement, { childList: true, subtree: true });
      }
    }, [mouse.x, mouse.y]);
  }

  async function caption(title, sub = "", hold = 0) {
    await spoken();
    await hud();
    await page.evaluate(([t, s]) => {
      window.__vidCaption = [t, s];
      const cap = document.getElementById("vid-cap");
      cap.querySelector("b").textContent = t;
      cap.querySelector("span").textContent = s;
      cap.classList.add("on");
    }, [title, sub]);
    mark(title);
    console.log("scene:", title);
    if (hold) await sleep(hold);
  }

  async function card(id, title, sub, ms) {
    await spoken();
    await hud();
    await page.evaluate(([t, s]) => {
      const el = document.getElementById("vid-card");
      el.querySelector("h1").textContent = t;
      el.querySelector("p").textContent = s;
      el.classList.add("on");
      document.getElementById("vid-cap").classList.remove("on");
      document.getElementById("vid-cursor").style.opacity = "0";
    }, [title, sub]);
    mark(id);
    await sleep(ms);
    await spoken();
  }
  async function hideCard() {
    await page.evaluate(() => {
      document.getElementById("vid-card")?.classList.remove("on");
      const cursor = document.getElementById("vid-cursor");
      if (cursor) cursor.style.opacity = "1";
    });
    await sleep(600);
  }

  async function glide(x, y, ms = 450) {
    const steps = Math.max(8, Math.round(ms / 16));
    const from = { ...mouse };
    for (let i = 1; i <= steps; i++) {
      const t = i / steps;
      const ease = t < 0.5 ? 2 * t * t : 1 - Math.pow(-2 * t + 2, 2) / 2;
      await page.mouse.move(from.x + (x - from.x) * ease, from.y + (y - from.y) * ease);
      await sleep(14);
    }
    mouse.x = x;
    mouse.y = y;
  }
  async function hover(locator, ms = 450) {
    await locator.scrollIntoViewIfNeeded();
    const box = await locator.boundingBox();
    if (!box) throw new Error("not visible");
    await glide(box.x + Math.min(box.width / 2, 400), box.y + box.height / 2, ms);
  }
  async function click(locator, after = 700) {
    await hover(locator);
    await sleep(220);
    await page.mouse.down();
    await sleep(70);
    await page.mouse.up();
    await sleep(after);
    await hud();
  }
  async function type(locator, text) {
    await click(locator, 150);
    await locator.pressSequentially(text, { delay: 55 });
    await sleep(300);
  }
  async function scroll(total, ms = 1400) {
    const steps = Math.max(10, Math.round(ms / 18));
    for (let i = 0; i < steps; i++) {
      await page.mouse.wheel(0, total / steps);
      await sleep(18);
    }
    await sleep(350);
  }
  const mainNav = (name) => page.getByRole("navigation", { name: "Main" }).first().getByRole("link", { name, exact: true });
  const tab = (name) => page.getByRole("navigation", { name: "Project" }).getByRole("link", { name, exact: true });
  const settingsTab = (name) => page.getByRole("navigation", { name: "Settings" }).getByRole("link", { name, exact: true });
  async function go(path) {
    await page.goto(BASE + path);
    await settle(300);
    await hud();
  }
  async function scene(name, fn) {
    try {
      await spoken();
      await fn();
    } catch (error) {
      failures.push(`${name}: ${String(error).split("\n")[0].slice(0, 300)}`);
      console.log("FAILED scene:", name);
      await page.keyboard.press("Escape").catch(() => {});
    }
  }

  // --- Sign in -------------------------------------------------------------------------
  await page.goto(BASE + "/login");
  await settle(200);
  await card("intro", "Planwise", "Plan projects in phases, track time and see progress at a glance. A tour of the features.", 4200);
  await hideCard();
  await scene("sign in", async () => {
    await caption("Sign in", "Each person has an account and a role in every project");
    await type(page.getByLabel("Email"), "demo-admin@example.com");
    await type(page.getByLabel("Password"), process.env.DEMO_PASSWORD);
    await click(page.getByRole("button", { name: "Sign in" }), 300);
    await page.waitForURL((url) => !url.pathname.startsWith("/login"));
    await settle(600);
  });

  // --- Home ----------------------------------------------------------------------------
  await scene("home", async () => {
    if (new URL(page.url()).pathname !== "/") await go("/");
    await caption("Home", "Your tasks, your hours this week, every project's progress and what ends soon");
    await hover(page.getByText("My open tasks"), 600);
    await sleep(900);
    await hover(page.getByText("Time to approve"), 900);
    await sleep(900);
    await hover(page.getByRole("heading", { name: "My hours this week" }), 700);
    await sleep(900);
    await scroll(520);
    await sleep(1500);
    await scroll(-520, 900);
  });

  // --- Projects and the gallery ----------------------------------------------------------
  await scene("projects", async () => {
    await click(mainNav("Projects"));
    await settle();
    await caption("Projects", "Grouped by department, each with an owner, dates and a progress bar");
    await sleep(1800);
    await click(page.getByRole("button", { name: /^Product \(/ }), 1500);
    await click(page.getByRole("button", { name: "All groups" }), 900);
  });
  await scene("new project", async () => {
    await click(page.getByRole("button", { name: "New project" }), 800);
    const dialog = page.getByRole("dialog");
    await caption("Start from a template", "The gallery builds the phases, task lists, tasks and dates for you");
    await hover(dialog.getByRole("button", { name: /Software release/ }), 600);
    await sleep(700);
    await hover(dialog.getByRole("button", { name: /Event/ }), 600);
    await sleep(700);
    await click(dialog.getByRole("button", { name: /Product launch/ }), 1300);
    await type(dialog.getByLabel("Name", { exact: true }), "Customer portal launch");
    await type(dialog.getByLabel("Key", { exact: true }), KEY);
    await caption("Owner, group and dates", "A strict project keeps every task inside its start and end dates");
    await hover(dialog.getByLabel("Group"));
    await dialog.getByLabel("Group").selectOption({ label: "Product" });
    await sleep(600);
    await hover(dialog.getByLabel("Start date"));
    await dialog.getByLabel("Start date").fill(new Date().toISOString().slice(0, 10));
    await sleep(600);
    await click(dialog.getByRole("checkbox"), 900);
    await click(dialog.getByRole("button", { name: "Create project" }), 300);
    await page.waitForURL(new RegExp(`/p/${KEY}/tasks`));
    await page.getByText("Whole project").waitFor();
    await settle(600);
  });
  await scene("new project tree", async () => {
    await caption("A plan in seconds", "Three phases, eighteen tasks and their links, dated from the start day");
    await sleep(1500);
    await scroll(700, 2200);
    await sleep(900);
    await scroll(-700, 1100);
    await caption("Quick add", "Type a task into any list and press Enter");
    const input = page.getByLabel(/^New task in/).first();
    await type(input, "Book the launch venue");
    await page.keyboard.press("Enter");
    await page.getByRole("link", { name: "Book the launch venue" }).waitFor();
    await sleep(1500);
  });

  // --- The flagship project --------------------------------------------------------------
  await scene("board", async () => {
    await click(mainNav("Projects"));
    await settle();
    await click(page.getByRole("link", { name: /Mobile app launch/ }), 300);
    await page.waitForURL(/\/p\/APP/);
    await settle(600);
    await caption("Board", "Drag cards from one status to the next");
    await sleep(2600);
  });
  await scene("task tree", async () => {
    await click(tab("Tasks"));
    await page.getByText("Whole project").waitFor();
    await settle();
    await caption("Phases, task lists, tasks and sub-tasks", "Progress and hours roll up from sub-tasks to the whole project");
    await sleep(1600);
    await scroll(900, 2600);
    await sleep(1200);
    await scroll(900, 2600);
    await sleep(900);
    await scroll(-1800, 1500);
    await click(page.getByLabel("Hide done"), 1600);
    await caption("Focus on what is left", "Hide finished work, or fold a phase away");
    await sleep(1200);
    await click(page.getByLabel("Hide done"), 700);
    await click(page.getByRole("button", { name: "Discovery and design" }), 1400);
    await click(page.getByRole("button", { name: "Discovery and design" }), 800);
  });
  await scene("gantt", async () => {
    await click(tab("Gantt"));
    await page.getByText("Phase, task list and task").waitFor();
    await settle();
    await caption("Gantt chart", "Bars coloured by status, a line for today and arrows between linked tasks");
    await sleep(2200);
    await glide(900, 560, 700);
    await scroll(420, 1800);
    await sleep(1200);
    await spoken();
    await click(page.getByRole("button", { name: "Days" }), 1800);
    await caption("Zoom", "Days, weeks or months");
    await click(page.getByRole("button", { name: "Months" }), 1800);
    await click(page.getByRole("button", { name: "Weeks" }), 1200);
  });
  await scene("list and calendar", async () => {
    await click(tab("List"));
    await settle();
    await caption("List", "Sort and filter every item, then export to CSV");
    await sleep(2400);
    await spoken();
    await click(tab("Calendar"));
    await settle();
    await caption("Calendar", "Work by due date, with a warning when one person has too much due on a day");
    await sleep(2800);
  });

  // --- The task page ---------------------------------------------------------------------
  await scene("task page", async () => {
    await go("/i/APP-6");
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    await caption("Task page", "Sub-tasks, dependencies, dates, estimate and custom fields in one place");
    await hover(page.getByRole("heading", { name: "Sub-tasks" }), 700);
    await sleep(1500);
    await hover(page.getByRole("heading", { name: "Dependencies" }), 700);
    await sleep(1500);
    await hover(page.getByText("Platform", { exact: true }), 900);
    await sleep(1400);
  });
  await scene("task actions", async () => {
    await go(`/i/${KEY}-1`);
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    await caption("Break work down", "Add sub-tasks and the parent's progress follows them");
    await type(page.getByLabel("New sub-task"), "Prepare the interview questions");
    await page.keyboard.press("Enter");
    await page.getByRole("link", { name: "Prepare the interview questions" }).waitFor();
    await sleep(1300);
    await caption("Dependencies", "Say which task this one waits for; the Gantt chart draws the arrow");
    const select = page.getByLabel("Task this one waits for");
    await hover(select);
    const value = await select.locator("option").nth(1).getAttribute("value");
    await select.selectOption(value);
    await sleep(600);
    await click(page.getByRole("button", { name: "Add link" }), 300);
    await page.getByRole("button", { name: /Remove the link/ }).waitFor();
    await sleep(1400);
    await caption("Follow a task", "Followers are told when its status changes");
    await click(page.getByRole("button", { name: /Follow/ }), 300);
    await page.getByText("★ Following").waitFor();
    await sleep(1300);
    await caption("Log time", "Hours, day, a note and whether the time is billable");
    await click(page.getByRole("tab", { name: /^Time/ }), 600);
    await type(page.getByLabel("Hours", { exact: true }), "2.5");
    await type(page.getByLabel("Note (optional)"), "Customer calls");
    await click(page.getByRole("button", { name: "Log time" }), 300);
    await page.getByText("Customer calls").waitFor();
    await sleep(1800);
    await caption("Repeat, estimate and custom fields", "Set them in the details panel; every change is kept in the history");
    await hover(page.getByText("Repeat", { exact: true }), 800);
    await sleep(1800);
  });

  // --- Time ------------------------------------------------------------------------------
  await scene("timesheet", async () => {
    await click(mainNav("Timesheet"));
    await page.getByText("Week total").waitFor();
    await settle();
    await caption("Weekly timesheet", "Type hours straight into the grid; day and week totals update");
    await sleep(1600);
    const today = (new Date().getUTCDay() + 6) % 7;
    const cell = page.locator(`input[aria-label^="Hours on ${KEY}-1 "]`).nth(today > 0 ? today - 1 : 0);
    await click(cell, 200);
    await cell.fill("");
    await cell.pressSequentially("3", { delay: 80 });
    await page.keyboard.press("Tab");
    await settle(1600);
    await click(page.getByRole("button", { name: "Previous week" }), 1800);
    await click(page.getByRole("button", { name: "This week" }), 1000);
  });
  await scene("approvals", async () => {
    await click(page.getByRole("link", { name: "Approvals" }), 300);
    await page.getByRole("heading", { name: "Approvals" }).waitFor();
    await settle();
    await caption("Approve time", "Project admins approve or reject the hours people log");
    await sleep(1600);
    const row = page.getByRole("row").filter({ hasText: "Customer portal launch" }).first();
    await click(row.getByRole("button", { name: "Approve", exact: true }), 1500);
    await click(page.getByRole("tab", { name: "Approved" }), 1800);
  });

  // --- Reports and content ---------------------------------------------------------------
  await scene("dashboard", async () => {
    await go("/p/APP/dashboard");
    await page.getByText("of the project is complete").waitFor();
    await caption("Project dashboard", "Completion, phase progress, hours by person and overdue work");
    await sleep(2000);
    await scroll(640, 2200);
    await sleep(1800);
    await scroll(-640, 900);
  });
  await scene("bugs time documents pages", async () => {
    await click(tab("Bugs"));
    await page.getByText("Open bugs", { exact: true }).waitFor();
    await settle();
    await caption("Bugs", "Every bug in the project, with open and high-priority counts");
    await sleep(2400);
    await spoken();
    await click(tab("Time"));
    await page.getByText("Hours by person").waitFor();
    await settle();
    await caption("Project time", "Planned against logged hours, by person and by phase");
    await sleep(2600);
    await spoken();
    await click(tab("Documents"));
    await settle();
    await caption("Documents", "Every file attached to a task, in one searchable list");
    await sleep(2400);
    await spoken();
    await click(tab("Pages"));
    await page.getByText("Last changed by").waitFor();
    await settle();
    await caption("Pages", "Write the plan, meeting notes and checklists next to the work");
    await sleep(1800);
    await click(page.getByRole("navigation", { name: "Pages" }).getByRole("link").nth(1), 1800);
  });

  // --- Settings and admin ----------------------------------------------------------------
  await scene("settings", async () => {
    await click(tab("Settings"));
    await page.getByText("Strict project").waitFor();
    await settle();
    await caption("Project settings", "Owner, group, dates and strict mode");
    await scroll(420, 1500);
    await sleep(1500);
    await scroll(-420, 700);
    await spoken();
    await click(settingsTab("Tabs"));
    await page.getByText("Choose which tabs").waitFor();
    await caption("Choose the tabs", "Switch Gantt, Bugs, Time, Documents or Pages on and off per project");
    await sleep(2400);
    await spoken();
    await click(settingsTab("Custom fields"));
    await page.getByText("Extra details shown on every task").waitFor();
    await caption("Custom fields", "Add text, number, date or pick-list fields to every task");
    await sleep(2400);
    await spoken();
    await click(settingsTab("Rules"));
    await page.getByText("A rule does one thing").waitFor();
    await caption("Rules", "Notify, assign or set a priority when a task is created or changes status");
    await sleep(2600);
    await spoken();
    await click(settingsTab("Members"));
    await page.getByText("Add a team").first().waitFor();
    await caption("Members and teams", "Add one person, or a whole team in one step");
    await scroll(360, 1300);
    await sleep(1800);
  });
  await scene("teams", async () => {
    await go("/admin/teams");
    await page.getByRole("button", { name: "New team" }).waitFor();
    await caption("Teams", "Keep departments as teams and reuse them across projects");
    await sleep(2600);
  });
  await scene("search and notifications", async () => {
    await caption("Search", "Find any task by its words or jump straight to its key");
    const search = page.getByLabel("Quick search");
    await type(search, "payment");
    await page.keyboard.press("Enter");
    await page.waitForURL(/\/search/);
    await settle(1800);
    await caption("Notifications", "Assignments, mentions, comments and status changes arrive here");
    await click(page.getByRole("button", { name: /^Notifications/ }), 2600);
    await page.keyboard.press("Escape");
  });

  await card("outro", "Planwise", "Phases and task lists · Gantt · Sub-tasks and dependencies · Timesheets and approvals · Pages · Rules · Teams", 4500);

  const video = page.video();
  await context.close();
  const file = await video.path();
  fs.writeFileSync(require("path").join(require("path").dirname(file), "marks.json"), JSON.stringify(marks, null, 1) + "\n");
  console.log("video:", file);
  await browser.close();
  console.log(failures.length ? "FAILED SCENES:\n" + failures.join("\n") : "ALL SCENES OK");
})().catch((error) => {
  console.error(error);
  process.exit(1);
});
