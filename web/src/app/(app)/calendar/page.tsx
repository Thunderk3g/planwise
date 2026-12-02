"use client";

import { Calendar } from "@/components/calendar";
import { PageHeader } from "@/components/page";

export default function CalendarPage() {
  return (
    <>
      <PageHeader title="Calendar" description="Items from all your projects, by due date." />
      <Calendar />
    </>
  );
}
