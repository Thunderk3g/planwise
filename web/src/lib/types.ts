/** Shapes returned by the TaskHub API. */
export type Role = "viewer" | "member" | "admin";

export type Me = {
  user: { id: string; email: string; display_name: string; is_admin: boolean };
  csrf_token: string;
  build: string;
  time_zone: string;
  smtp_configured: boolean;
  session: { idle_deadline: string; absolute_deadline: string };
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
};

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
  rank: string;
  created_at: string;
  updated_at: string;
  resolved_at: string | null;
  deleted_at: string | null;
};

export type IssueDetail = Issue & {
  description_md: string;
  description_html: string;
  description_hash: string;
  template_key: string | null;
  deleted_by: UserBrief | null;
  children?: Issue[];
  role?: Role;
};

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
