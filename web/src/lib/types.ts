/** Shapes returned by the Planwise API. */
export type Role = "viewer" | "member" | "admin";

export type Me = {
  user: { id: string; email: string; display_name: string; is_admin: boolean };
  csrf_token: string;
  build: string;
  time_zone: string;
  smtp_configured: boolean;
  session: { idle_deadline: string; absolute_deadline: string };
  /** Meetings and AI (optional): whether this person may use it, and whether it is set up. */
  ai: { access: boolean; ai_ready: boolean; meetings_ready: boolean };
  /** The licence fixed in the code: after `end` Planwise is read-only; at most `max_users` people. */
  licence: Licence;
};

export type Licence = {
  start: string;
  end: string;
  days_left: number;
  expired: boolean;
  ending_soon: boolean;
  max_users: number;
  users: number;
  open_invites: number;
  places_left: number;
};

/** A report: figures and named tables. The page, the printout and the CSV read the same data. */
export type ReportBasis = "position" | "activity";
export type ReportColumn = {
  key: string;
  label: string;
  kind: "text" | "number" | "hours" | "percent" | "date" | "time" | "issue" | "project";
};
export type ReportRow = Record<string, string | number | null>;
export type ReportTable = {
  id: string;
  title: string;
  basis: ReportBasis;
  columns: ReportColumn[];
  rows: ReportRow[];
  total: ReportRow | null;
  note: string;
  empty: string;
};
export type ReportFigure = {
  label: string;
  value: number;
  kind: "number" | "hours" | "percent";
  basis: ReportBasis;
  detail: string;
};
export type Report = {
  report: string;
  title: string;
  project?: { key: string; name: string } | null;
  scope: string;
  can_export: boolean;
  summary: ReportFigure[];
  tables: ReportTable[];
  definitions: string[];
  generated_at: string;
  generated_by: string;
  timezone: string;
  period: { start_date: string; end_date: string };
};

export type UserBrief = { id: string; display_name: string; is_active?: boolean };
export type DirectoryUser = { id: string; display_name: string; email: string };

export type Project = {
  id: string;
  key: string;
  name: string;
  description: string;
  is_archived: boolean;
  sprints_enabled: boolean;
  story_points_enabled: boolean;
  done_window_days: number;
  role: Role | null;
  created_at: string;
  open_issues?: number;
  owner_id: string | null;
  group_id: string | null;
  start_date: string | null;
  end_date: string | null;
  is_strict: boolean;
  modules: Record<ModuleKey, boolean>;
  template_key: string | null;
  owner?: UserBrief | null;
  group?: { id: string; name: string } | null;
  task_count?: number;
  done_count?: number;
  percent_complete?: number;
  phase_count?: number;
};

export type ModuleKey =
  | "tasks"
  | "list"
  | "gantt"
  | "calendar"
  | "timesheet"
  | "bugs"
  | "documents"
  | "pages"
  | "dashboard"
  | "meetings";

export type Member = {
  user: { id: string; display_name: string; email: string; is_active: boolean; is_admin: boolean };
  role: Role;
};

export type AdminUser = {
  id: string;
  email: string;
  display_name: string;
  is_admin: boolean;
  is_active: boolean;
  last_login_at: string | null;
  created_at: string;
  deactivated_at: string | null;
  projects: number;
  sign_in_locked: boolean;
  ai_access: boolean;
};

export type Invite = {
  id: string;
  email: string;
  make_admin: boolean;
  project: { id: string; key: string; name: string } | null;
  project_role: Role | null;
  expires_at: string;
  created_at: string;
  state: "pending" | "accepted" | "revoked" | "expired";
};

export type StatusCheck = {
  key: string;
  title: string;
  level: "ok" | "warn" | "critical";
  summary: string;
  fix: string;
  data: Record<string, unknown>;
};

export type Prefs = { email_mode: "off" | "immediate" | "daily"; mentions_immediately: boolean };

export type IssueType = "task" | "bug" | "story" | "epic";
export type Category = "todo" | "in_progress" | "done";

export type StatusRef = { id: string; name: string; category: Category };
export type Status = StatusRef & { position: number; issue_count?: number };
export type Label = { id: string; name: string; color: string; issue_count?: number };
export type Assignee = UserBrief & { is_member?: boolean };

export type Issue = {
  id: string;
  key: string;
  number: number;
  project: { id: string; key: string; name: string };
  type: IssueType;
  title: string;
  status: StatusRef;
  priority: number;
  assignee: Assignee | null;
  reporter: UserBrief | null;
  due_date: string | null;
  story_points: number | null;
  labels: Label[];
  parent: { id: string; key: string; title: string } | null;
  sprint_id: string | null;
  start_date: string | null;
  estimate_hours: number | null;
  logged_hours: number;
  task_list: { id: string; name: string; phase: { id: string; name: string } | null } | null;
  parent_task: { id: string; key: string; title: string } | null;
  subtasks: { total: number; done: number };
  percent_complete: number;
  custom_fields: Record<string, string | number>;
  recurrence: Recurrence | null;
  /** Key of the finished item this one is the next occurrence of. */
  repeat_of: string | null;
  rank: string;
  created_at: string;
  updated_at: string;
  resolved_at: string | null;
  deleted_at: string | null;
};

export type Recurrence = { unit: "day" | "week" | "month"; interval: number; remaining: number | null };

export type LinkedIssue = {
  id: string;
  key: string;
  title: string;
  status: StatusRef;
  start_date: string | null;
  due_date: string | null;
};

export type IssueDetail = Issue & {
  /** The copy this finished repeating item created, if any. */
  next_occurrence: { key: string; due_date: string | null; start_date: string | null; status: string } | null;
  description_md: string;
  description_html: string;
  description_hash: string;
  template_key: string | null;
  deleted_by: UserBrief | null;
  children?: Issue[];
  role?: Role;
  subtask_items: Issue[];
  blocked_by: LinkedIssue[];
  blocks: LinkedIssue[];
  followers: UserBrief[];
  is_following: boolean;
};

export type Rollup = {
  task_count: number;
  done_count: number;
  percent_complete: number;
  estimate_hours: number;
  logged_hours: number;
  start_date: string | null;
  end_date: string | null;
};

export type Phase = {
  id: string;
  name: string;
  owner: UserBrief | null;
  start_date: string | null;
  end_date: string | null;
  position: number;
  rollup: Rollup;
};

export type TaskList = { id: string; name: string; phase_id: string | null; position: number; rollup: Rollup };

export type Outline = {
  project: { key: string; start_date: string | null; end_date: string | null; rollup: Rollup };
  phases: Phase[];
  task_lists: TaskList[];
  tasks: Issue[];
  dependencies: { predecessor_id: string; successor_id: string }[];
  truncated: boolean;
};

export type TimeLog = {
  id: string;
  issue_id: string;
  user: UserBrief;
  log_date: string;
  start_time: string | null;
  end_time: string | null;
  hours: number;
  is_billable: boolean;
  note: string;
  approval: "pending" | "approved" | "rejected";
  decided_at: string | null;
  created_at: string;
  issue?: IssueBrief;
};

export type IssueBrief = {
  id: string;
  key: string;
  title: string;
  project: { key: string; name: string };
  status: StatusRef;
};

export type Timesheet = {
  week_start: string;
  days: string[];
  rows: {
    issue: IssueBrief;
    can_log: boolean;
    cells: Record<string, { hours: number; approval: TimeLog["approval"] }>;
    total: number;
  }[];
  day_totals: Record<string, number>;
  total: number;
};

export type ProjectTemplate = {
  key: string;
  name: string;
  summary: string;
  days: number;
  phases: { name: string; days: number; task_lists: string[]; task_count: number }[];
};

export type ProjectGroup = { id: string; name: string; project_count: number };
export type Team = { id: string; name: string; description: string; members: UserBrief[] };

export type WikiPage = {
  id: string;
  title: string;
  created_by: UserBrief | null;
  updated_by: UserBrief | null;
  created_at: string;
  updated_at: string;
  body_md?: string;
  body_html?: string;
};

export type CustomField = {
  id: string;
  name: string;
  kind: "text" | "number" | "date" | "select";
  options: string[];
  position: number;
};

export type WorkflowRule = {
  id: string;
  name: string;
  trigger: "created" | "status_changed";
  to_status: { id: string; name: string } | null;
  action: "notify_user" | "assign_user" | "set_priority";
  action_user: UserBrief | null;
  action_priority: number | null;
  is_active: boolean;
};

export type HomeData = {
  today: string;
  counts: { open: number; overdue: number; due_this_week: number; projects: number; pending_approvals: number };
  my_tasks: Issue[];
  projects: Project[];
  week: { start: string; days: { date: string; hours: number }[]; total: number };
  trends: {
    weekly: WeekTrend[];
    by_project: { key: string; name: string; todo: number; in_progress: number; done: number; overdue: number; hours_30_days: number }[];
  };
  upcoming_phases: { id: string; name: string; end_date: string; project: { key: string; name: string } }[];
  recent: {
    id: string;
    kind: string;
    field: string | null;
    created_at: string;
    actor: string | null;
    issue: { key: string; title: string };
  }[];
};

export type ProjectDocument = Attachment & { issue: { key: string; title: string } };

export type IssuePage = { items: Issue[]; next_cursor: string | null };

export type Template = { key: string; name: string; summary: string; type: IssueType; body: string };

export type HistoryEvent = {
  id: string;
  kind: string;
  field: string | null;
  old: unknown;
  new: unknown;
  actor: UserBrief | null;
  created_at: string;
};

export type Attachment = {
  id: string;
  filename: string;
  mime_type: string;
  size_bytes: number;
  is_image: boolean;
  state: "staged" | "attached" | "deleted";
  url: string;
  markdown: string;
  uploaded_by: UserBrief | null;
  created_at: string;
};

export type Comment = {
  id: string;
  author: UserBrief | null;
  body_md: string | null;
  body_html: string;
  created_at: string;
  edited_at: string | null;
  deleted_at: string | null;
  deleted_by: UserBrief | null;
  attachments: Attachment[];
  can_edit: boolean;
  can_delete: boolean;
};

export type SavedFilter = {
  id: string;
  name: string;
  project: { key: string; name: string } | null;
  query: Record<string, string | string[] | number[] | boolean>;
  updated_at: string;
};

export type MyWork = { overdue: Issue[]; due_soon: Issue[]; assigned: Issue[]; reported: Issue[] };

export type NotificationItem = {
  id: string;
  kind: string;
  text: string;
  link: string;
  issue_key: string | null;
  created_at: string;
  read_at: string | null;
};
export type NotificationPage = { items: NotificationItem[]; next_cursor: string | null };

export type Sprint = {
  id: string;
  name: string;
  goal: string;
  state: "planned" | "active" | "completed";
  start_date: string | null;
  end_date: string | null;
  completed_at: string | null;
  issue_count: number;
  done_count: number;
  points: number;
};

/** Meetings and AI (optional feature, docs/meetings.md). */
export type MeetingStatus = "uploading" | "queued" | "processing" | "ready" | "failed";

export type Meeting = {
  id: string;
  title: string;
  held_on: string;
  language: string;
  minutes_language: string;
  source: "recording" | "upload";
  status: MeetingStatus;
  stage: string;
  progress: number;
  error_code: string | null;
  error: string | null;
  duration_seconds: number;
  size_bytes: number;
  next_seq: number;
  summary: string;
  open_proposals: number;
  audio_available: boolean;
  audio_delete_after: string | null;
  created_by: UserBrief | null;
  created_at: string;
  processed_at: string | null;
};

export type MeetingProposal = {
  id: string;
  position: number;
  title: string;
  description: string;
  assignee: UserBrief | null;
  assignee_spoken: string;
  due_date: string | null;
  due_spoken: string;
  task_list_id: string | null;
  priority: number;
  quote: string;
  status: "proposed" | "accepted" | "dropped";
  issue_key: string | null;
};

export type MeetingDetail = Meeting & {
  minutes_html: string;
  decisions: string[];
  transcript: string;
  transcript_clean: string;
  usage: Partial<Record<"speech_calls" | "speech_seconds" | "ai_calls" | "ai_input_tokens" | "ai_output_tokens", number>>;
  proposals: MeetingProposal[];
};

export type MeetingList = {
  ready: boolean;
  languages: Record<string, string>;
  minutes_languages: Record<string, string>;
  max_seconds: number;
  max_bytes: number;
  services: { speech: string; ai: string };
  meetings: Meeting[];
};

export type OutsideService = {
  provider: string;
  model: string;
  key_set: boolean;
  key_unreadable?: boolean;
  key_hint: string;
  options: { mode?: string };
  updated_at?: string;
  updated_by?: UserBrief | null;
};

export type AiLimits = { audio_retention_days: number; monthly_audio_hours: number; daily_drafts: number };

export type Integrations = {
  speech: OutsideService;
  ai: OutsideService;
  limits: AiLimits;
  usage: { since: string; audio_minutes: number; input_tokens: number; output_tokens: number; calls: number };
  meetings_ready: boolean;
  ai_ready: boolean;
  speech_providers: { id: string; label: string; default_model: string; hint: string }[];
  ai_providers: { id: string; label: string; default_model: string; host: string }[];
  speech_modes: string[];
};

/** One week of a project's or a person's projects' flow: items created and finished, hours logged. */
export type WeekTrend = { week: string; created: number; finished: number; hours: number };
