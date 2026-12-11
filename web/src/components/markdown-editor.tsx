"use client";

/**
 * Write / Preview editor with a small toolbar (architecture.md 8, M21).
 * - "@" suggests project members and inserts a mention token: @[Name](user:<id>).
 * - Pasted or dropped files are uploaded (when `onUpload` is given) and linked as
 *   attachment:<id>; images show inline.
 * - The preview is rendered by the server, exactly as it will be saved.
 */
import { useMutation } from "@tanstack/react-query";
import { BoldIcon, ItalicIcon, LinkIcon, ListIcon, ListOrderedIcon, PaperclipIcon } from "lucide-react";
import { useEffect, useId, useMemo, useRef, useState } from "react";

import { Markdown } from "@/components/issue/bits";
import { ACCEPT } from "@/components/issue/uploads";
import { Button } from "@/components/ui/button";
import { Textarea } from "@/components/ui/textarea";
import { apiPost, errorText } from "@/lib/api";
import { MENTION_BEFORE_CARET } from "@/lib/mentions";
import { cn } from "@/lib/utils";

export type MentionPerson = { id: string; display_name: string };

type Props = {
  value: string;
  onChange: (value: string) => void;
  people?: MentionPerson[];
  onUpload?: (files: File[]) => Promise<string[]>;
  label: string;
  placeholder?: string;
  rows?: number;
  autoFocus?: boolean;
  disabled?: boolean;
  id?: string;
  describedBy?: string;
};

export function MarkdownEditor({
  value,
  onChange,
  people = [],
  onUpload,
  label,
  placeholder,
  rows = 8,
  autoFocus,
  disabled,
  id,
  describedBy,
}: Props) {
  const generatedId = useId();
  const textareaId = id ?? generatedId;
  const ref = useRef<HTMLTextAreaElement>(null);
  // The text as it is now, for work that finishes later than the render that started it.
  const latest = useRef(value);
  useEffect(() => {
    latest.current = value;
  }, [value]);
  const [tab, setTab] = useState<"write" | "preview">("write");
  const [mention, setMention] = useState<{ query: string; start: number } | null>(null);
  const [highlight, setHighlight] = useState(0);
  const [uploading, setUploading] = useState(0);
  const [uploadError, setUploadError] = useState<string | null>(null);
  const preview = useMutation({ mutationFn: (text: string) => apiPost<{ html: string }>("/markdown/preview", { text }) });

  const suggestions = useMemo(() => {
    if (!mention) return [];
    const query = mention.query.toLowerCase();
    return people.filter((p) => p.display_name.toLowerCase().includes(query)).slice(0, 6);
  }, [mention, people]);

  function replaceRange(start: number, end: number, insert: string, caretOffset = insert.length, text = value) {
    const next = text.slice(0, start) + insert + text.slice(end);
    onChange(next);
    requestAnimationFrame(() => {
      const el = ref.current;
      if (!el) return;
      el.focus();
      el.setSelectionRange(start + caretOffset, start + caretOffset);
    });
  }

  function wrap(before: string, after = before, placeholderText = "text") {
    const el = ref.current;
    if (!el) return;
    const { selectionStart: s, selectionEnd: e } = el;
    const selected = value.slice(s, e) || placeholderText;
    replaceRange(s, e, `${before}${selected}${after}`, before.length + selected.length + after.length);
  }

  function prefixLines(prefix: (index: number) => string) {
    const el = ref.current;
    if (!el) return;
    const start = value.lastIndexOf("\n", el.selectionStart - 1) + 1;
    const end = el.selectionEnd;
    const lines = value.slice(start, end).split("\n");
    const text = lines.map((line, i) => `${prefix(i)}${line}`).join("\n");
    replaceRange(start, end, text);
  }

  function updateMention(text: string, caret: number) {
    const match = MENTION_BEFORE_CARET.exec(text.slice(0, caret));
    // Not tied to `people` being loaded yet: the list shows as soon as there is someone to suggest.
    if (match) {
      setMention({ query: match[2], start: caret - match[2].length - 1 });
      setHighlight(0);
    } else {
      setMention(null);
    }
  }

  function insertMention(person: MentionPerson) {
    const el = ref.current;
    if (!el || !mention) return;
    const safeName = person.display_name.replace(/[[\]]/g, "");
    replaceRange(mention.start, el.selectionStart, `@[${safeName}](user:${person.id}) `);
    setMention(null);
  }

  async function upload(files: File[]) {
    if (!onUpload || !files.length) return;
    setUploadError(null);
    setUploading((n) => n + files.length);
    try {
      const snippets = await onUpload(files);
      // The upload took a while and the person may have kept typing: build on the text as
      // it is now, not on the text from when the file was chosen (that would wipe it out).
      const el = ref.current;
      const text = el ? el.value : latest.current;
      const at = el ? el.selectionStart : text.length;
      const insert = snippets.map((s) => `${s}\n`).join("");
      replaceRange(at, at, (at > 0 && text[at - 1] !== "\n" ? "\n" : "") + insert, undefined, text);
    } catch (error) {
      setUploadError(errorText(error));
    } finally {
      setUploading((n) => n - files.length);
    }
  }

  const toolsDisabled = disabled || tab === "preview";

  return (
    <div className="flex flex-col rounded-md border border-input bg-card shadow-xs transition-[color,box-shadow] focus-within:border-ring focus-within:ring-[3px] focus-within:ring-ring/50">
      <div className="flex flex-wrap items-center gap-1 border-b px-1 py-1">
        <div role="tablist" aria-label={`${label} editor`} className="flex">
          {(["write", "preview"] as const).map((name) => (
            <button
              key={name}
              type="button"
              role="tab"
              aria-selected={tab === name}
              className={cn(
                "rounded-sm px-3 py-1 text-sm outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50",
                tab === name ? "bg-accent font-medium" : "text-muted-foreground hover:text-foreground",
              )}
              onClick={() => {
                setTab(name);
                if (name === "preview") preview.mutate(value);
              }}
            >
              {name === "write" ? "Write" : "Preview"}
            </button>
          ))}
        </div>
        <div className="ml-auto flex flex-wrap items-center">
          <ToolButton label="Bold" disabled={toolsDisabled} onClick={() => wrap("**")}>
            <BoldIcon aria-hidden />
          </ToolButton>
          <ToolButton label="Italic" disabled={toolsDisabled} onClick={() => wrap("_")}>
            <ItalicIcon aria-hidden />
          </ToolButton>
          <ToolButton label="Bulleted list" disabled={toolsDisabled} onClick={() => prefixLines(() => "- ")}>
            <ListIcon aria-hidden />
          </ToolButton>
          <ToolButton label="Numbered list" disabled={toolsDisabled} onClick={() => prefixLines((i) => `${i + 1}. `)}>
            <ListOrderedIcon aria-hidden />
          </ToolButton>
          <ToolButton label="Link" disabled={toolsDisabled} onClick={() => wrap("[", "](https://)", "link text")}>
            <LinkIcon aria-hidden />
          </ToolButton>
          {onUpload ? (
            <label
              className={cn(
                "inline-flex size-8 cursor-pointer items-center justify-center rounded-md text-sm hover:bg-accent has-focus-visible:ring-[3px] has-focus-visible:ring-ring/50",
                (disabled || tab === "preview") && "pointer-events-none opacity-50",
              )}
              title="Attach files"
            >
              <PaperclipIcon aria-hidden className="size-4" />
              <span className="sr-only">Attach files</span>
              <input
                type="file"
                multiple
                className="sr-only"
                accept={ACCEPT}
                onChange={(e) => {
                  void upload(Array.from(e.target.files ?? []));
                  e.target.value = "";
                }}
              />
            </label>
          ) : null}
        </div>
      </div>
      {tab === "write" ? (
        <div className="relative">
          <label htmlFor={textareaId} className="sr-only">
            {label}
          </label>
          <Textarea
            ref={ref}
            id={textareaId}
            aria-describedby={describedBy}
            value={value}
            rows={rows}
            autoFocus={autoFocus}
            disabled={disabled}
            placeholder={placeholder ?? (people.length ? "Type @ to mention someone" : undefined)}
            className="rounded-none rounded-b-md border-0 bg-transparent shadow-none focus-visible:ring-0 dark:bg-transparent"
            onChange={(e) => {
              onChange(e.target.value);
              updateMention(e.target.value, e.target.selectionStart);
            }}
            onKeyDown={(e) => {
              if (!mention || !suggestions.length) return;
              if (e.key === "ArrowDown") {
                e.preventDefault();
                setHighlight((h) => (h + 1) % suggestions.length);
              } else if (e.key === "ArrowUp") {
                e.preventDefault();
                setHighlight((h) => (h - 1 + suggestions.length) % suggestions.length);
              } else if (e.key === "Enter" || e.key === "Tab") {
                e.preventDefault();
                insertMention(suggestions[highlight]);
              } else if (e.key === "Escape") {
                e.preventDefault();
                setMention(null);
              }
            }}
            onBlur={() => window.setTimeout(() => setMention(null), 150)}
            onPaste={(e) => {
              const files = Array.from(e.clipboardData.files);
              if (files.length && onUpload) {
                e.preventDefault();
                void upload(files);
              }
            }}
            onDrop={(e) => {
              const files = Array.from(e.dataTransfer.files);
              if (files.length && onUpload) {
                e.preventDefault();
                void upload(files);
              }
            }}
          />
          {mention && suggestions.length ? (
            <ul role="listbox" aria-label="People to mention" className="absolute left-2 z-20 mt-1 w-64 rounded-md border bg-popover p-1 text-popover-foreground shadow-md">
              {suggestions.map((person, index) => (
                <li
                  key={person.id}
                  role="option"
                  aria-selected={index === highlight}
                  className={cn("cursor-pointer rounded-sm px-2 py-1.5 text-sm", index === highlight && "bg-accent")}
                  onMouseDown={(e) => {
                    e.preventDefault();
                    insertMention(person);
                  }}
                >
                  {person.display_name}
                </li>
              ))}
            </ul>
          ) : null}
        </div>
      ) : (
        <div className="min-h-32 px-3 py-2">
          {preview.isPending ? (
            <p className="text-muted-foreground">Preparing preview…</p>
          ) : preview.error ? (
            <p className="text-destructive">{errorText(preview.error)}</p>
          ) : (
            <Markdown html={preview.data?.html ?? ""} />
          )}
        </div>
      )}
      {uploading > 0 || uploadError ? (
        <div className="border-t px-3 py-1.5 text-sm" role="status">
          {uploading > 0 ? `Uploading ${uploading} file${uploading > 1 ? "s" : ""}…` : null}
          {uploadError ? <span className="text-destructive">{uploadError}</span> : null}
        </div>
      ) : null}
    </div>
  );
}

function ToolButton({ label, disabled, onClick, children }: { label: string; disabled?: boolean; onClick: () => void; children: React.ReactNode }) {
  return (
    <Button variant="ghost" size="icon-sm" aria-label={label} title={label} disabled={disabled} onClick={onClick}>
      {children}
    </Button>
  );
}
