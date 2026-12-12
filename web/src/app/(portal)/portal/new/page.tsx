"use client";

import { useMutation, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useRouter, useSearchParams } from "next/navigation";
import { useRef } from "react";

import { Markdown } from "@/components/issue/bits";
import { MarkdownEditor } from "@/components/markdown-editor";
import { ErrorState, Loading, PageHeader } from "@/components/page";
import { useMe } from "@/components/session";
import { portalKeys, useDesks, useRenderedMarkdown } from "@/components/tickets/portal-data";
import { useDeskUploader } from "@/components/tickets/uploads";
import { Alert } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Field, Input } from "@/components/ui/input";
import { apiPost, errorText, fieldErrors } from "@/lib/api";
import { useDraft } from "@/lib/drafts";
import { requestIdFor, ticketPath, type SentForm } from "@/lib/tickets";
import type { PortalDesk, PortalRequestType, PortalTicket } from "@/lib/types";

export default function NewRequestPage() {
  const params = useSearchParams();
  const deskKey = (params.get("desk") ?? "").toUpperCase();
  const typeId = params.get("type") ?? "";
  const desks = useDesks();

  if (desks.isPending) return <Loading />;
  if (desks.error) return <ErrorState error={desks.error} />;
  const desk = desks.data.find((d) => d.key === deskKey);
  if (!desk) {
    return (
      <Alert tone="danger">
        We can&apos;t find that help desk. It may have stopped taking requests.{" "}
        <Link href="/portal" className="font-medium underline">
          Choose a desk
        </Link>
      </Alert>
    );
  }
  const type = desk.request_types.find((t) => t.id === typeId);
  if (!type) return <ChooseType desk={desk} />;
  return <RequestForm key={`${desk.key}:${type.id}`} desk={desk} type={type} />;
}

function ChooseType({ desk }: { desk: PortalDesk }) {
  return (
    <>
      <PageHeader title={desk.name} description="What do you need help with?" />
      <ul className="flex flex-col divide-y rounded-lg border bg-card">
        {desk.request_types.map((type) => (
          <li key={type.id}>
            <Link
              href={`/portal/new?desk=${encodeURIComponent(desk.key)}&type=${encodeURIComponent(type.id)}`}
              className="flex flex-col gap-0.5 px-4 py-3 hover:bg-accent"
            >
              <span className="font-medium">{type.name}</span>
              {type.description ? <span className="text-sm text-muted-foreground">{type.description}</span> : null}
            </Link>
          </li>
        ))}
      </ul>
    </>
  );
}

type Draft = { title: string; description: string };

function RequestForm({ desk, type }: { desk: PortalDesk; type: PortalRequestType }) {
  const me = useMe();
  const router = useRouter();
  const queryClient = useQueryClient();
  const draft = useDraft<Draft>(me.user.id, `portal:new:${desk.key}:${type.id}`, { title: "", description: "" });
  const uploader = useDeskUploader(desk.key);
  const hint = useRenderedMarkdown(type.form_hint);
  // The id that goes with the form as it was last sent. Sending the same form again (the
  // first answer never arrived, so the button is pressed once more) sends the same id, and
  // the server answers with the ticket it already made instead of making a second one.
  const sent = useRef<SentForm | null>(null);
  const submit = useMutation({
    mutationFn: () => {
      const form = { request_type_id: type.id, title: draft.value.title.trim(), description: draft.value.description };
      sent.current = requestIdFor(sent.current, form);
      return apiPost<PortalTicket>(`/portal/desks/${encodeURIComponent(desk.key)}/tickets`, { ...form, request_id: sent.current.id });
    },
    onSuccess: (ticket) => {
      draft.clear();
      queryClient.setQueryData(portalKeys.ticket(ticket.key), ticket);
      void queryClient.invalidateQueries({ queryKey: portalKeys.allTickets });
      router.push(ticketPath(ticket.key));
    },
  });
  const errors = fieldErrors(submit.error);
  const otherError = submit.error && !errors.title && !errors.description && !errors.request_type_id;

  return (
    <>
      <nav aria-label="Breadcrumb" className="mb-2 text-sm text-muted-foreground">
        <Link href="/portal" className="hover:underline">
          Get help
        </Link>
        {" / "}
        <Link href={`/portal/new?desk=${encodeURIComponent(desk.key)}`} className="hover:underline">
          {desk.name}
        </Link>
      </nav>
      <PageHeader title={type.name} description={type.description || undefined} />
      <Card>
        <CardContent className="pt-6">
          <form
            className="flex flex-col gap-4"
            onSubmit={(e) => {
              e.preventDefault();
              submit.mutate();
            }}
          >
            {draft.restored ? <Alert tone="info">We kept what you wrote last time.</Alert> : null}
            {errors.request_type_id ? <Alert tone="danger">{errors.request_type_id}</Alert> : null}
            <Field label="Summary" hint="A few words, for example “Laptop won't charge”." error={errors.title}>
              {(props) => (
                <Input
                  {...props}
                  value={draft.value.title}
                  maxLength={200}
                  required
                  autoFocus
                  onChange={(e) => draft.setValue({ ...draft.value, title: e.target.value })}
                />
              )}
            </Field>
            <div className="flex flex-col gap-1.5">
              <span aria-hidden className="text-sm font-medium">
                Details
              </span>
              {type.form_hint ? (
                <div id="description-hint" className="rounded-md border bg-muted/50 px-3 py-2 text-sm">
                  {hint.data ? <Markdown html={hint.data.html} /> : <p className="whitespace-pre-wrap">{type.form_hint}</p>}
                </div>
              ) : null}
              <MarkdownEditor
                label="Details"
                value={draft.value.description}
                onChange={(description) => draft.setValue({ ...draft.value, description })}
                onUpload={uploader}
                rows={10}
                describedBy={type.form_hint ? "description-hint" : undefined}
                placeholder="What happened, what you expected, and anything you've tried. You can attach screenshots."
              />
              {errors.description ? <p className="text-sm text-danger">{errors.description}</p> : null}
            </div>
            {otherError ? <Alert tone="danger">{errorText(submit.error)}</Alert> : null}
            <div className="flex flex-wrap gap-2">
              <Button type="submit" disabled={submit.isPending || !draft.value.title.trim()}>
                {submit.isPending ? "Sending…" : "Send request"}
              </Button>
              <Button variant="ghost" onClick={() => router.push("/portal")}>
                Cancel
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>
    </>
  );
}
