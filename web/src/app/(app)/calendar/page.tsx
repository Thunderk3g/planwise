"use client";

import { Calendar } from "@/components/calendar";
import { PageHeader } from "@/components/page";

export default function CalendarPage() {
  return (
    <>
      <PageHeader title="Calendar" description="Tasks by due date, with the events and reminders of your projects." />
      <Calendar />
    </>
  );
}
