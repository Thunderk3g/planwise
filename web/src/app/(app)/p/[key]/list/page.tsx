"use client";

import { FILTER_KEYS, IssueFilters, filterParams, useUrlFilters } from "@/components/issue/filters";
import { IssueList, NoIssues, type SortKey } from "@/components/issue/issue-list";
import { useProject } from "@/components/project/context";
import { activePeople, useLabels, useMembers, useStatuses } from "@/components/project/data";

export default function ListPage() {
  const { project } = useProject();
  const statuses = useStatuses(project.key);
  const labels = useLabels(project.key);
  const members = useMembers(project.key);
  const { values, set, active } = useUrlFilters(FILTER_KEYS);
  const sort = (values.sort || "updated") as SortKey;
  const params = filterParams(values, { sort: "updated", limit: "50" });

  return (
    <>
      <IssueFilters
        values={values}
        set={set}
        active={active}
        statuses={statuses.data}
        labels={labels.data}
        people={activePeople(members.data)}
      />
      <IssueList
        path={`/projects/${project.key}/issues`}
        params={params}
        sort={sort}
        onSort={(next) => set({ sort: next })}
        caption={`Items in ${project.name}, with their status, assignee, priority and due date`}
        empty={<NoIssues filtered={active} onClear={() => set(Object.fromEntries(FILTER_KEYS.filter((k) => k !== "sort").map((k) => [k, null])))} />}
      />
    </>
  );
}
