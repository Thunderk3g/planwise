"use client";

import { useParams } from "next/navigation";

import { IssueView } from "@/components/issue/issue-view";

export default function IssuePage() {
  const params = useParams<{ issueKey: string }>();
  return <IssueView issueKey={decodeURIComponent(params.issueKey).toUpperCase()} />;
}
