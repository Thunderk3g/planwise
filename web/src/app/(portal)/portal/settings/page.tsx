"use client";

/**
 * A portal account's own settings: its password and whether Planwise emails it. They are the
 * same two cards staff have under /settings, which is inside the staff app and therefore out
 * of reach for a portal-only account (the API always allowed both for these accounts).
 */
export { default } from "@/app/(app)/settings/page";
