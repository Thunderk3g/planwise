/**
 * Records the Planwise feature tour as a video, against the local demo stack.
 * Run it with demo-video/record.sh (it needs the stack up and freshly seeded).
 *
 * The tour signs in as the demo admin and walks through the product in six parts (plan, do
 * the work, track time, see progress, set it up, meetings and AI), with a caption for each
 * step. With narration it runs for about twelve minutes. The last part saves a made-up key
 * so the screens can be shown; no outside service is called. It creates one project from the gallery; record.sh archives nothing,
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
const TAIL = Number(process.env.TOUR_TAIL || 0.45);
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
            background: rgba(13, 40, 48, .94); color: #fff; padding: 14px 26px; border-radius: 10px; text-align: center;
            border: 1px solid rgba(255, 255, 255, .22); box-shadow: 0 10px 30px rgba(0, 0, 0, .35); opacity: 0; transition: opacity .35s, transform .35s; }
          #vid-cap.on { opacity: 1; transform: translateX(-50%) translateY(0); }
          #vid-cap b { display: block; font-size: 24px; font-weight: 700; letter-spacing: -.01em; }
          #vid-cap span { display: block; font-size: 17px; margin-top: 3px; color: #cbd5e1; }
          #vid-card { position: absolute; inset: 0; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 18px;
            background: #0d2830; color: #fff; opacity: 0; transition: opacity .5s; text-align: center; padding: 0 80px; }
          #vid-card.on { opacity: 1; }
          #vid-card h1 { font-size: 72px; font-weight: 700; letter-spacing: -.02em; margin: 0; }
          #vid-card p { font-size: 28px; color: #c9d8dc; margin: 0; max-width: 1000px; line-height: 1.4; }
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
  // Page content only: a caption can repeat words that are on the page.
  const main = page.locator("#main");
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

  // --- Opening ---------------------------------------------------------------------------
  await page.goto(BASE + "/login");
  await settle(200);
  await card("intro", "Planwise", "Plan the work in phases, track time and see progress. A guided tour.", 4200);
  await hideCard();
  await scene("sign in", async () => {
    await caption("Sign in", "Each person has an account and a role in every project");
    await type(page.getByLabel("Email"), "demo-admin@example.com");
    await type(page.getByLabel("Password"), process.env.DEMO_PASSWORD);
    await click(page.getByRole("button", { name: "Sign in" }), 300);
    await page.waitForURL((url) => !url.pathname.startsWith("/login"));
    await settle(600);
  });
  await scene("home", async () => {
    if (new URL(page.url()).pathname !== "/") await go("/");
    await caption("Home", "Your open tasks, what is overdue, what is due this week and time to approve");
    await hover(main.getByText("My open tasks", { exact: true }), 600);
    await sleep(1200);
    await hover(main.getByText("Due in the next 7 days", { exact: true }), 900);
    await sleep(1200);
    await hover(main.getByText("Time to approve", { exact: true }), 900);
    await sleep(1200);
    await caption("Your week and your projects", "Hours this week, every project's progress, phases ending soon and recent activity");
    await hover(page.getByRole("heading", { name: "My hours this week" }), 700);
    await sleep(1400);
    await scroll(520);
    await sleep(2200);
    await scroll(-520, 900);
    await caption("One menu on every screen", "The places you go on the left, with your projects one click away");
    await hover(mainNav("Timesheet"), 700);
    await sleep(900);
    await hover(mainNav("Reports"), 600);
    await sleep(900);
    await hover(page.getByRole("navigation", { name: "Your projects" }).getByRole("link").nth(2), 800);
    await sleep(1500);
  });
  await scene("my work", async () => {
    await click(mainNav("My work"));
    await page.getByRole("heading", { name: "My work" }).waitFor();
    await settle();
    await caption("My work", "Everything assigned to you across projects, most urgent first");
    await sleep(2200);
    await scroll(360, 1500);
    await sleep(1500);
    await scroll(-360, 800);
    await spoken();
    await click(mainNav("Calendar"));
    await settle();
    await caption("Everything due, on one calendar", "Due dates from all your projects together");
    await sleep(2800);
  });

  // --- Part one: plan --------------------------------------------------------------------
  await card("ch-plan", "Plan", "A project is split into phases, each phase into task lists, each list into tasks.", 3800);
  await scene("projects", async () => {
    await go("/projects");
    await hideCard();
    await caption("Projects", "Grouped by department, each with an owner, dates and progress");
    await sleep(2400);
    await click(page.getByRole("button", { name: /^Product \(/ }), 1800);
    await click(page.getByRole("button", { name: "All groups" }), 1200);
  });
  await scene("new project", async () => {
    await click(page.getByRole("button", { name: "New project" }), 800);
    const dialog = page.getByRole("dialog");
    await caption("Start from a template", "The gallery builds the phases, task lists, tasks and dates for you");
    await hover(dialog.getByRole("button", { name: /Software release/ }), 600);
    await sleep(1100);
    await hover(dialog.getByRole("button", { name: /Event/ }), 600);
    await sleep(1100);
    await click(dialog.getByRole("button", { name: /Product launch/ }), 1500);
    await type(dialog.getByLabel("Name", { exact: true }), "Customer portal launch");
    await type(dialog.getByLabel("Key", { exact: true }), KEY);
    await caption("Owner, group and dates", "A strict project keeps every task inside its start and end dates");
    await hover(dialog.getByLabel("Group"));
    await dialog.getByLabel("Group").selectOption({ label: "Product" });
    await sleep(900);
    await hover(dialog.getByLabel("Start date"));
    await dialog.getByLabel("Start date").fill(new Date().toISOString().slice(0, 10));
    await sleep(900);
    await click(dialog.getByRole("checkbox"), 1200);
    await spoken();
    await click(dialog.getByRole("button", { name: "Create project" }), 300);
    await page.waitForURL(new RegExp(`/p/${KEY}/tasks`));
    await page.getByText("Whole project").waitFor();
    await settle(600);
  });
  await scene("new project tree", async () => {
    await caption("A plan in seconds", "Three phases, eighteen tasks and their links, dated from the start day");
    await sleep(1800);
    await scroll(700, 2600);
    await sleep(1400);
    await scroll(-700, 1100);
    await caption("Quick add", "Type a task into any list and press Enter");
    const input = page.getByLabel(/^New task in/).first();
    await type(input, "Book the launch venue");
    await page.keyboard.press("Enter");
    await page.getByRole("link", { name: "Book the launch venue" }).waitFor();
    await sleep(1800);
  });
  await scene("task tree", async () => {
    await spoken();
    await click(page.getByRole("navigation", { name: "Your projects" }).getByRole("link", { name: "Mobile app launch" }), 300);
    await page.waitForURL(/\/p\/APP/);
    await click(tab("Tasks"));
    await page.getByText("Whole project").waitFor();
    await settle();
    await caption("Phases, task lists, tasks and sub-tasks", "Progress and hours roll up from sub-tasks to the whole project");
    await sleep(2000);
    await scroll(900, 2800);
    await sleep(1600);
    await scroll(900, 2800);
    await sleep(1400);
    await scroll(-1800, 1500);
    await click(page.getByLabel("Hide done"), 1600);
    await caption("Focus on what is left", "Hide finished work, or fold a phase away");
    await sleep(1600);
    await click(page.getByLabel("Hide done"), 900);
    await click(page.getByRole("button", { name: "Discovery and design" }), 1600);
    await click(page.getByRole("button", { name: "Discovery and design" }), 900);
    await caption("Phases have owners and dates", "Each phase shows its own progress and hours");
    await hover(page.getByRole("button", { name: "Build", exact: true }), 700);
    await sleep(1600);
    await scroll(700, 2200);
    await sleep(1200);
    await scroll(-700, 900);
  });
  await scene("gantt", async () => {
    await click(tab("Gantt"));
    await page.getByText("Phase, task list and task").waitFor();
    await settle();
    await caption("Gantt chart", "Bars coloured by status, a line for today and arrows between linked tasks");
    await sleep(2600);
    await glide(900, 560, 700);
    await scroll(420, 2000);
    await sleep(1800);
    await spoken();
    await click(page.getByRole("button", { name: "Days" }), 2000);
    await caption("Zoom", "Days, weeks or months");
    await sleep(900);
    await click(page.getByRole("button", { name: "Months" }), 2200);
    await click(page.getByRole("button", { name: "Weeks" }), 1400);
  });
  await scene("calendar", async () => {
    await click(tab("Calendar"));
    await settle();
    await caption("Calendar", "Work by due date, with a warning when one person has too much due on a day");
    await sleep(3200);
  });

  // --- Part two: do the work -------------------------------------------------------------
  await card("ch-work", "Do the work", "Boards, lists and a page for every task.", 3200);
  await scene("board", async () => {
    await go("/p/APP");
    await hideCard();
    await caption("Board", "Every task is a card, in a column for its status");
    await sleep(2800);
  });
  await scene("drag a card", async () => {
    await caption("Move a card", "Drag it to the next column and its status changes with it");
    const cardEl = page.getByTestId("column-To Do").locator("li").first();
    const target = await page.getByTestId("column-In Progress").boundingBox();
    await hover(cardEl, 700);
    await sleep(300);
    await page.mouse.down();
    await sleep(200);
    await glide(mouse.x + 40, mouse.y + 10, 250);
    await glide(target.x + target.width / 2, target.y + 90, 1100);
    await sleep(500);
    await page.mouse.up();
    await settle(1800);
  });
  await scene("list", async () => {
    await click(tab("List"));
    await settle();
    await caption("List", "Sort and filter every item by status, person, label, type or priority");
    await sleep(1800);
    const filters = page.getByRole("search", { name: "Filters" });
    await hover(filters.getByLabel("Status"));
    await filters.getByLabel("Status").selectOption({ label: "In Progress" });
    await settle(2200);
    await click(page.getByRole("button", { name: "Clear filters" }), 1400);
  });
  await scene("create", async () => {
    await spoken();
    await click(page.getByRole("button", { name: "+ Create" }), 900);
    const dialog = page.getByRole("dialog");
    await caption("Create from any screen", "Templates such as a request or a bug report ask the right questions");
    await hover(dialog.getByRole("button", { name: /Bug/ }).first(), 700);
    await sleep(1200);
    await click(dialog.getByRole("button", { name: /Request/ }), 1000);
    await type(dialog.getByLabel("Title", { exact: true }), "Add a help page for agents");
    await sleep(1800);
    await spoken();
    await page.keyboard.press("Escape");
    await sleep(500);
  });
  await scene("task page", async () => {
    await go("/i/APP-6");
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    await caption("Task page", "Sub-tasks, dependencies, dates, estimate, files and custom fields in one place");
    await hover(page.getByRole("heading", { name: "Sub-tasks" }), 700);
    await sleep(1800);
    await hover(page.getByRole("heading", { name: "Dependencies" }), 700);
    await sleep(1800);
    await hover(page.getByText("Platform", { exact: true }), 900);
    await sleep(1800);
    await caption("Files", "Drop or paste files into a task, up to 25 MB each");
    await hover(page.locator("#files-heading"), 800);
    await sleep(2200);
  });
  await scene("task actions", async () => {
    await go(`/i/${KEY}-1`);
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    await caption("Break work down", "Add sub-tasks and the parent's progress follows them");
    await type(page.getByLabel("New sub-task"), "Prepare the interview questions");
    await page.keyboard.press("Enter");
    await page.getByRole("link", { name: "Prepare the interview questions" }).waitFor();
    await sleep(1600);
    await caption("Dependencies", "Say which task this one waits for; the Gantt chart draws the arrow");
    const select = page.getByLabel("Task this one waits for");
    await hover(select);
    const value = await select.locator("option").nth(1).getAttribute("value");
    await select.selectOption(value);
    await sleep(900);
    await click(page.getByRole("button", { name: "Add link" }), 300);
    await page.getByRole("button", { name: /Remove the link/ }).waitFor();
    await sleep(1800);
    await caption("Follow a task", "Followers are told when its status changes");
    await click(page.getByRole("button", { name: /Follow/ }), 300);
    await page.getByText("★ Following").waitFor();
    await sleep(1600);
    await caption("Repeat, estimate and custom fields", "Set them in the details panel on the right");
    await hover(page.getByText("Estimate (hours)", { exact: true }), 800);
    await sleep(1400);
    await hover(page.getByText("Repeat", { exact: true }), 800);
    await sleep(1800);
  });
  await scene("comments", async () => {
    await go("/i/APP-19");
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    const editor = page.getByLabel("Add a comment", { exact: true });
    await editor.scrollIntoViewIfNeeded();
    await caption("Comments and mentions", "Discuss the work on the task; mention a colleague and they are notified");
    await type(editor, "The bank has confirmed the test account. @Ash");
    const option = page.getByRole("listbox", { name: "People to mention" }).getByRole("option").first();
    if (await option.waitFor({ timeout: 4000 }).then(() => true, () => false)) await click(option, 600);
    await sleep(700);
    await click(page.getByRole("button", { name: "Comment", exact: true }), 1800);
    await caption("History", "Every change is kept, with who made it and when");
    await click(page.getByRole("tab", { name: "History" }), 2600);
  });

  // --- Part three: track time ------------------------------------------------------------
  await card("ch-time", "Track time", "Log hours against tasks, fill a weekly timesheet, approve what was logged.", 3500);
  await scene("log time", async () => {
    await go(`/i/${KEY}-1`);
    await page.getByRole("heading", { name: "Sub-tasks" }).waitFor();
    await hideCard();
    await click(page.getByRole("tab", { name: /^Time/ }), 600);
    await caption("Log time", "Hours, the day, a note and whether the time is billable");
    await type(page.getByLabel("Hours", { exact: true }), "2.5");
    await type(page.getByLabel("Note (optional)"), "Customer calls");
    await click(page.getByRole("button", { name: "Log time" }), 300);
    await page.getByText("Customer calls").waitFor();
    await sleep(2000);
  });
  await scene("timesheet", async () => {
    await click(mainNav("Timesheet"));
    await page.getByText("Week total").waitFor();
    await settle();
    await caption("Weekly timesheet", "Type hours straight into the grid; day and week totals update");
    await sleep(1800);
    const today = (new Date().getUTCDay() + 6) % 7;
    const cell = page.locator(`input[aria-label^="Hours on ${KEY}-1 "]`).nth(today > 0 ? today - 1 : 0);
    await click(cell, 200);
    await cell.fill("");
    await cell.pressSequentially("3", { delay: 80 });
    await page.keyboard.press("Tab");
    await settle(1800);
    await click(page.getByRole("button", { name: "Previous week" }), 2000);
    await click(page.getByRole("button", { name: "This week" }), 1200);
  });
  await scene("approvals", async () => {
    await spoken();
    await click(page.getByRole("link", { name: "Approvals" }), 300);
    await page.getByRole("heading", { name: "Approvals" }).waitFor();
    await settle();
    await caption("Approve time", "Project admins approve or reject each entry");
    await sleep(2000);
    const row = page.getByRole("row").filter({ hasText: "Customer portal launch" }).first();
    await click(row.getByRole("button", { name: "Approve", exact: true }), 1800);
    await click(page.getByRole("tab", { name: "Approved" }), 2200);
  });
  await scene("project time", async () => {
    await go("/p/APP/time");
    await page.getByText("Hours by person").waitFor();
    await caption("Project time", "Planned against logged hours, by person and by phase");
    await sleep(2200);
    await scroll(360, 1500);
    await sleep(1600);
    await scroll(-360, 800);
  });

  // --- Part four: see progress -----------------------------------------------------------
  await card("ch-report", "See progress", "Dashboards and printable reports, without asking anyone for a status update.", 3500);
  await scene("dashboard", async () => {
    await go("/p/APP/dashboard");
    await page.getByText("of the project is complete").waitFor();
    await hideCard();
    await caption("Project dashboard", "Completion, open work by status and by person");
    await sleep(2600);
    await caption("Phases and overdue work", "Each phase with its owner and hours, hours by person, and what is late");
    await scroll(640, 2400);
    await sleep(2200);
    await scroll(-640, 900);
  });
  await scene("reports", async () => {
    await spoken();
    await click(page.getByRole("link", { name: "Status report (print or CSV)" }));
    await page.getByText("How the figures are worked out").waitFor();
    await settle();
    await caption("Status report", "Completion, overdue work, bugs and hours on one page");
    await sleep(2200);
    await scroll(700, 2600);
    await sleep(2000);
    await scroll(-700, 900);
    await caption("Choose the period", "Hours and activity follow the period; completion shows the position today");
    await click(page.getByRole("button", { name: "Last 7 days" }), 300);
    await settle(2200);
    await click(page.getByRole("button", { name: "Last 30 days" }), 300);
    await settle(1200);
    await caption("Print, PDF or CSV", "Print the report or save it as a PDF; project admins can download a CSV file");
    await hover(page.getByRole("link", { name: "Download CSV" }), 700);
    await sleep(1400);
    await hover(page.getByRole("button", { name: "Print or save as PDF" }), 600);
    await sleep(1800);
    await spoken();
    await go("/reports/time");
    await page.getByText("By person and project").waitFor();
    await settle();
    await caption("Time by person", "Hours by person and project: approved, pending, rejected and billable");
    await sleep(2400);
    await scroll(420, 1800);
    await sleep(1600);
    await spoken();
    await go("/reports/projects");
    await page.getByText("How the figures are worked out").waitFor();
    await settle();
    await caption("All projects", "Every project on one page: completion, overdue tasks, open bugs and hours");
    await sleep(3200);
  });
  await scene("bugs documents pages", async () => {
    await spoken();
    await go("/p/APP/bugs");
    await page.getByText("Open bugs", { exact: true }).waitFor();
    await settle();
    await caption("Bugs", "Every bug in the project, with open and high-priority counts");
    await sleep(2800);
    await spoken();
    await click(tab("Documents"));
    await settle();
    await caption("Documents", "Every file attached to a task, in one searchable list");
    await sleep(2600);
    await spoken();
    await click(tab("Pages"));
    await page.getByText("Last changed by").waitFor();
    await settle();
    await caption("Pages", "Write the plan, meeting notes and checklists next to the work");
    await sleep(2000);
    await click(page.getByRole("navigation", { name: "Pages" }).getByRole("link").nth(1), 2200);
  });

  // --- Part five: set it up your way -----------------------------------------------------
  await card("ch-control", "Set it up your way", "Each project chooses its own tabs, fields, rules and people.", 3500);
  await scene("settings", async () => {
    await go("/p/APP/settings");
    await page.getByText("Strict project").waitFor();
    await hideCard();
    await caption("Project settings", "Owner, group, dates and strict mode");
    await scroll(420, 1600);
    await sleep(1800);
    await scroll(-420, 700);
    await spoken();
    await click(settingsTab("Tabs"));
    await page.getByText("Choose which tabs").waitFor();
    await caption("Choose the tabs", "Switch Gantt, Bugs, Time, Documents, Pages or Meetings on and off per project");
    await sleep(2800);
    await spoken();
    await click(settingsTab("Custom fields"));
    await page.getByText("Extra details shown on every task").waitFor();
    await caption("Custom fields", "Add text, number, date or pick-list fields to every task");
    await sleep(2800);
    await spoken();
    await click(settingsTab("Rules"));
    await page.getByText("A rule does one thing").waitFor();
    await caption("Rules", "Notify, assign or set a priority when a task is created or changes status");
    await sleep(3000);
    await spoken();
    await click(settingsTab("Members"));
    await page.getByText("Add a team").first().waitFor();
    await caption("Members and teams", "Add one person, or a whole team in one step");
    await scroll(360, 1400);
    await sleep(2200);
  });
  await scene("admin", async () => {
    await spoken();
    await go("/admin/teams");
    await page.getByRole("button", { name: "New team" }).waitFor();
    await caption("Teams", "Keep departments as teams and reuse them across projects");
    await sleep(2800);
    await spoken();
    await go("/admin");
    await page.getByRole("heading", { name: "Invite someone" }).waitFor();
    await caption("People", "Invite people by email; deactivate an account when someone leaves");
    await sleep(1800);
    await scroll(420, 1600);
    await sleep(1600);
    await spoken();
    await go("/admin/adoption");
    await page.getByRole("heading", { name: "Teams", exact: true }).waitFor();
    await caption("Adoption", "How many people in each project were active this week");
    await sleep(3000);
    await spoken();
    await go("/admin/status");
    await page.getByRole("heading", { name: "Backups" }).waitFor();
    await caption("System status", "Health checks tell the admin what needs attention");
    await sleep(3000);
    await spoken();
    await go("/admin/audit");
    await settle(600);
    await caption("Audit trail", "Role changes, deactivations and every export are recorded");
    await sleep(3000);
  });
  await scene("search and notifications", async () => {
    await spoken();
    await caption("Search", "Find any task by its words or jump straight to its key");
    const search = page.getByLabel("Quick search");
    await type(search, "payment");
    await page.keyboard.press("Enter");
    await page.waitForURL(/\/search/);
    await settle(2200);
    await caption("Saved searches", "Keep a search you use often and run it again later");
    await hover(page.getByRole("button", { name: "Save this search" }), 700);
    await sleep(2000);
    await caption("Notifications", "Assignments, mentions, comments and status changes arrive here");
    await click(page.getByRole("button", { name: /^Notifications/ }), 3000);
    await page.keyboard.press("Escape");
  });
  await scene("settings and theme", async () => {
    await spoken();
    await go("/settings");
    await page.getByRole("heading", { name: "Notifications", exact: true }).waitFor();
    await caption("Your settings", "Choose which notifications also reach you by email");
    await sleep(1600);
    await scroll(300, 1400);
    await sleep(1400);
    await spoken();
    await go("/p/APP");
    await page.getByTestId("column-To Do").waitFor();
    await caption("Light and dark", "Planwise follows the theme of your device");
    await sleep(1500);
    await page.emulateMedia({ colorScheme: "dark" });
    await sleep(3500);
    await spoken();
    await page.emulateMedia({ colorScheme: "light" });
    await sleep(1200);
  });

  // --- Part six: meetings and AI (optional) -----------------------------------------------
  await card("ch-meetings", "Meetings and AI", "An optional extra: record a meeting, get the minutes and proposed tasks.", 3500);
  await scene("meetings setup", async () => {
    await go("/admin/ai");
    await page.getByRole("heading", { name: "Speech to text" }).waitFor();
    await hideCard();
    await caption("Switch it on", "An admin enters a key for a speech service and one for an AI service");
    await sleep(2600);
    // A made-up key: it only shows how the screen works. Nothing is sent anywhere.
    const keys = main.getByLabel("API key");
    await type(keys.nth(0), "demo-key-not-a-real-one");
    await click(main.getByRole("button", { name: "Save", exact: true }).nth(0), 1200);
    await scroll(430, 1300);
    await type(keys.nth(1), "demo-key-not-a-real-one");
    await click(main.getByRole("button", { name: "Save", exact: true }).nth(1), 1200);
    await spoken();
    await scroll(520, 1500);
    await caption("Limits and usage", "Keys are stored encrypted; the admin sets limits and sees what was used");
    await sleep(2800);
    await spoken();
    await go("/admin");
    await page.getByRole("heading", { name: "Invite someone" }).waitFor();
    await scroll(420, 1200);
    await caption("Who can use it", "Admins, and only the people an admin allows");
    await hover(main.getByRole("button", { name: "Allow Meetings and AI" }).first(), 700);
    await sleep(2200);
  });
  await scene("meetings", async () => {
    await spoken();
    await go("/p/APP/meetings");
    await main.getByRole("link", { name: "Launch readiness review" }).waitFor();
    await caption("Record a meeting", "In the browser, or upload a recording. Nepali, Hindi and English");
    await sleep(1500);
    await click(main.getByRole("button", { name: "Record meeting" }), 900);
    const dialog = page.getByRole("dialog");
    await type(dialog.getByLabel("Meeting name"), "Weekly project review");
    await click(dialog.getByText("An online meeting in this browser"), 900);
    await click(dialog.getByRole("checkbox"), 1400);
    await spoken();
    await click(dialog.getByRole("button", { name: "Cancel" }), 600);
    await click(main.getByRole("link", { name: "Launch readiness review" }), 600);
    await page.getByRole("heading", { name: "Proposed tasks" }).waitFor();
    await settle();
    await caption("Minutes", "What was discussed and agreed, written from the recording");
    await sleep(2200);
    await scroll(380, 1600);
    await click(main.getByText("What was said", { exact: true }), 1800);
    await scroll(260, 1200);
    await spoken();
    await scroll(-640, 900);
    await caption("Proposed tasks", "Check each one, change it, then create it or drop it");
    const create = main.getByRole("button", { name: "Create task" }).first();
    await hover(create, 800);
    await sleep(1800);
    await click(create, 1800);
    await main.getByText("Created", { exact: true }).first().waitFor();
    await scroll(700, 1500);
    await spoken();
    // The key, not the title: a title that wraps onto two lines has a gap at its centre.
    await click(main.locator("li").filter({ hasText: "Created" }).last().getByRole("link").first(), 600);
    await page.getByRole("heading", { name: "Description" }).waitFor();
    await settle();
    await caption("Draft with AI", "AI can draft a description or suggest sub-tasks, for a person to check");
    await hover(main.getByRole("button", { name: "Draft with AI" }), 800);
    await sleep(1800);
    await hover(main.getByRole("button", { name: "Suggest with AI" }), 900);
    await sleep(1800);
  });

  await card("hosting", "Your data stays with you", "Planwise runs on your own server. Backups are encrypted and checked.", 4200);
  await card("outro", "Planwise", "Plan in phases. Do the work. Track time. See progress.", 4500);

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
