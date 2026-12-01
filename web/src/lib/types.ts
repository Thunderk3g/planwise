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
