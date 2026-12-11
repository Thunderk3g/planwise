"use client";

/**
 * Meetings and AI: the two outside services this optional feature uses, their keys, the
 * limits, and this month's use. Keys are stored encrypted and never shown again.
 */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import Link from "next/link";
import { useState } from "react";

import { ErrorState, Loading, StatStrip } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { NativeSelect } from "@/components/ui/native-select";
import { apiDelete, apiGet, apiPost, apiPut, errorText, fieldErrors } from "@/lib/api";
import { formatDate } from "@/lib/format";
import type { AiLimits, Integrations, OutsideService } from "@/lib/types";

const KEY = ["admin", "integrations"] as const;

const MODE_LABEL: Record<string, string> = {
  transcribe: "As spoken, in the language's own script",
  codemix: "Mixed speech: English words stay in English",
  verbatim: "Word for word, with fillers and repeats",
  translit: "In Latin letters",
  translate: "Translated to English",
};

type Kind = "speech" | "ai";
type Provider = { id: string; label: string; default_model: string; hint?: string };
type TestResult = { ok: boolean; code: string; message: string };

export default function MeetingsAndAiPage() {
  const query = useQuery({ queryKey: KEY, queryFn: () => apiGet<Integrations>("/admin/integrations") });
  if (query.isPending) return <Loading />;
  if (query.error) return <ErrorState error={query.error} />;
  const data = query.data;
  return (
    <div className="flex max-w-4xl flex-col gap-4">
      <Alert variant={data.meetings_ready ? "success" : "info"}>
        <p className="font-medium">
          {data.meetings_ready
            ? "Meetings and AI is on."
            : data.ai_ready
              ? "AI drafting is on. Meetings also needs a speech-to-text key."
              : "Meetings and AI is off. Planwise sends nothing to outside services."}
        </p>
        <p className="mt-1">
          This is the one part of Planwise that uses services outside your server. When it is on, a meeting
          recording goes to the speech-to-text service, and the text of the meeting (with the names of the
          project&apos;s members and task lists) goes to the AI service. Nothing else leaves: no tasks, files or
          comments, unless someone asks AI to draft a description for a task, which sends that task&apos;s title
          and description.
        </p>
      </Alert>

      <ServiceCard
        kind="speech"
        title="Speech to text"
        about="Turns the recording into text. Sarvam handles Nepali, Hindi and English."
        service={data.speech}
        providers={data.speech_providers}
        modes={data.speech_modes}
      />
      <ServiceCard
        kind="ai"
        title="AI writing"
        about="Corrects the text, writes the minutes and proposes tasks. Also drafts task descriptions and sub-tasks on request."
        service={data.ai}
        providers={data.ai_providers}
      />
      <LimitsCard limits={data.limits} />

      <Card>
        <CardHeader>
          <CardTitle>Used this month</CardTitle>
          <p className="text-sm text-muted-foreground">
            Since {formatDate(data.usage.since)}. The services bill you directly; compare these figures with their
            invoices.
          </p>
        </CardHeader>
        <CardContent>
          <StatStrip
            stats={[
              { label: "Minutes of audio", value: data.usage.audio_minutes.toLocaleString() },
              { label: "Calls to outside services", value: data.usage.calls.toLocaleString() },
              { label: "Tokens sent", value: data.usage.input_tokens.toLocaleString() },
              { label: "Tokens received", value: data.usage.output_tokens.toLocaleString() },
            ]}
          />
        </CardContent>
      </Card>

      <Card>
        <CardHeader>
          <CardTitle>Who can use it</CardTitle>
        </CardHeader>
        <CardContent className="text-sm">
          Planwise admins, and the people you allow on the{" "}
          <Link href="/admin" className="font-medium text-primary hover:underline">
            People
          </Link>{" "}
          page with “Allow Meetings and AI”. They also need to be a member of the project. Everyone else never sees
          the Meetings tab or the AI buttons.
        </CardContent>
      </Card>
    </div>
  );
}

function ServiceCard({
  kind,
  title,
  about,
  service,
  providers,
  modes,
}: {
  kind: Kind;
  title: string;
  about: string;
  service: OutsideService;
  providers: Provider[];
  modes?: string[];
}) {
  const queryClient = useQueryClient();
  const [provider, setProvider] = useState(service.provider || providers[0]?.id || "");
  const [model, setModel] = useState(service.model);
  const [apiKey, setApiKey] = useState("");
  const [mode, setMode] = useState(service.options.mode ?? "transcribe");
  const [result, setResult] = useState<TestResult | null>(null);
  const chosen = providers.find((p) => p.id === provider);
  const sameProvider = service.key_set && provider === service.provider;

  const done = (data: Integrations) => {
    queryClient.setQueryData(KEY, data);
    void queryClient.invalidateQueries({ queryKey: ["me"] });
    setApiKey("");
    setResult(null);
  };
  const save = useMutation({
    mutationFn: () =>
      apiPut<Integrations>(`/admin/integrations/${kind}`, { provider, model: model.trim(), api_key: apiKey.trim(), mode }),
    onSuccess: (data) => {
      done(data);
      setModel(data[kind].model);
    },
  });
  const remove = useMutation({
    mutationFn: () => apiDelete<Integrations>(`/admin/integrations/${kind}`),
    onSuccess: (data) => {
      done(data);
      setModel("");
    },
  });
  const test = useMutation({
    mutationFn: () => apiPost<TestResult>(`/admin/integrations/${kind}/test`),
    onSuccess: (data) => {
      setResult(data);
      void queryClient.invalidateQueries({ queryKey: KEY });
    },
  });
  const errors = fieldErrors(save.error);
  const failure = save.error ?? remove.error ?? test.error;

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex flex-wrap items-center gap-2">
          {title}
          {service.key_set ? <Badge variant="done">Key saved</Badge> : <Badge>Not set up</Badge>}
        </CardTitle>
        <p className="text-sm text-muted-foreground">{about}</p>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          {service.key_unreadable ? (
            <Alert variant="warning">
              The saved key can&apos;t be read any more. This happens when the server&apos;s secret key changes or the
              database is restored on another server. Enter the key again.
            </Alert>
          ) : null}
          <div className="grid gap-3 sm:grid-cols-2">
            <Field label="Service" error={errors.provider}>
              {(p) => (
                <NativeSelect
                  {...p}
                  value={provider}
                  onChange={(e) => {
                    setProvider(e.target.value);
                    setModel("");
                  }}
                >
                  {providers.map((item) => (
                    <option key={item.id} value={item.id}>
                      {item.label}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
            <Field
              label="Model"
              error={errors.model}
              hint={chosen?.default_model ? `Leave empty to use ${chosen.default_model}.` : "Enter the model name from the service's own documentation."}
            >
              {(p) => (
                <Input
                  {...p}
                  value={model}
                  maxLength={120}
                  placeholder={chosen?.default_model || "Model name"}
                  onChange={(e) => setModel(e.target.value)}
                  spellCheck={false}
                  autoComplete="off"
                />
              )}
            </Field>
          </div>
          {chosen?.hint ? <p className="text-sm text-muted-foreground">{chosen.hint}</p> : null}
          <Field
            label="API key"
            error={errors.api_key}
            hint={
              sameProvider
                ? `A key ending in ${service.key_hint} is saved. Leave this empty to keep it.`
                : "Create a key in the service's own console, for this server only. It is stored encrypted and is never shown again."
            }
          >
            {(p) => (
              <Input
                {...p}
                type="password"
                value={apiKey}
                maxLength={400}
                placeholder={sameProvider ? `Saved, ends in ${service.key_hint}` : "Paste the key"}
                onChange={(e) => setApiKey(e.target.value)}
                autoComplete="off"
                spellCheck={false}
              />
            )}
          </Field>
          {modes && provider === "sarvam" ? (
            <Field label="How speech is written down" error={errors.mode}>
              {(p) => (
                <NativeSelect {...p} value={mode} onChange={(e) => setMode(e.target.value)}>
                  {modes.map((item) => (
                    <option key={item} value={item}>
                      {MODE_LABEL[item] ?? item}
                    </option>
                  ))}
                </NativeSelect>
              )}
            </Field>
          ) : null}
          {failure && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(failure)}</Alert> : null}
          {result ? (
            <Alert variant={result.ok ? "success" : "destructive"}>
              {result.ok ? "The service answered. This key and model work." : result.message}
            </Alert>
          ) : null}
          <div className="flex flex-wrap items-center gap-2">
            <Button type="submit" disabled={save.isPending || (!sameProvider && !apiKey.trim())}>
              {save.isPending ? "Saving…" : "Save"}
            </Button>
            <Button
              variant="outline"
              disabled={!service.key_set || test.isPending}
              title="Sends one very small request to the service, using the saved key."
              onClick={() => test.mutate()}
            >
              {test.isPending ? "Testing…" : "Test"}
            </Button>
            {service.provider ? (
              <Button variant="ghost" disabled={remove.isPending} onClick={() => remove.mutate()}>
                Remove key
              </Button>
            ) : null}
            {service.updated_at ? (
              <span className="ml-auto text-sm text-muted-foreground">
                Saved {formatDate(service.updated_at)}
                {service.updated_by ? ` by ${service.updated_by.display_name}` : ""}
              </span>
            ) : null}
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

function LimitsCard({ limits }: { limits: AiLimits }) {
  const queryClient = useQueryClient();
  const [form, setForm] = useState({
    audio_retention_days: String(limits.audio_retention_days),
    monthly_audio_hours: String(limits.monthly_audio_hours),
    daily_drafts: String(limits.daily_drafts),
  });
  const save = useMutation({
    mutationFn: () =>
      apiPut<Integrations>("/admin/integrations/limits", {
        audio_retention_days: Number(form.audio_retention_days),
        monthly_audio_hours: Number(form.monthly_audio_hours),
        daily_drafts: Number(form.daily_drafts),
      }),
    onSuccess: (data) => queryClient.setQueryData(KEY, data),
  });
  const errors = fieldErrors(save.error);
  const field = (name: keyof AiLimits, label: string, hint: string, max: number) => (
    <Field label={label} hint={hint} error={errors[name]}>
      {(p) => (
        <Input
          {...p}
          type="number"
          min={0}
          max={max}
          inputMode="numeric"
          value={form[name]}
          onChange={(e) => setForm((prev) => ({ ...prev, [name]: e.target.value }))}
          required
        />
      )}
    </Field>
  );
  return (
    <Card>
      <CardHeader>
        <CardTitle>Limits</CardTitle>
        <p className="text-sm text-muted-foreground">These keep the cost and the amount of stored audio under control.</p>
      </CardHeader>
      <CardContent>
        <form
          className="flex flex-col gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate();
          }}
        >
          <div className="grid gap-3 sm:grid-cols-3">
            {field("audio_retention_days", "Keep audio for (days)", "Then the recording is deleted; minutes and text stay. 0 deletes it as soon as the minutes are ready.", 90)}
            {field("monthly_audio_hours", "Audio per month (hours)", "New recordings are refused once this is reached. 0 means no limit.", 2000)}
            {field("daily_drafts", "AI drafts per person per day", "Descriptions and sub-task suggestions. 0 means no limit.", 500)}
          </div>
          {save.error && !Object.keys(errors).length ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
          <div className="flex items-center gap-3">
            <Button type="submit" disabled={save.isPending}>
              {save.isPending ? "Saving…" : "Save limits"}
            </Button>
            {save.isSuccess ? <span className="text-sm text-muted-foreground">Saved.</span> : null}
          </div>
        </form>
      </CardContent>
    </Card>
  );
}
