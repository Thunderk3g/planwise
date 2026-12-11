# Planwise web UI: how it is built

The web app is built from [shadcn/ui](https://ui.shadcn.com) components (the `new-york` style
on the unified `radix-ui` package), themed with Planwise's own colours. This file says which
component to use for which job, how a page is put together, and how to keep the tests passing
when you add or change one. Every page is built this way: the staff app, the admin pages and
the help portal.

Read sections 1 to 4, then the checklist in section 14. The rest is reference.

Contents: 1 Where things live · 2 Rules that do not bend · 3 Theme · 4 Which component for
which job · 5 Page anatomy · 6 Buttons · 7 Forms · 8 Selects · 9 Tables and lists ·
10 Tabs · 11 Feedback · 12 Loading, empty, error · 13 Words, phones, dark, keyboard ·
14 Checklist for a new or changed page · 15 Tests · 16 The shells · 17 The areas of the app

## 1. Where things live

| Path | What it holds |
| --- | --- |
| `src/components/ui/*` | The shadcn components. Copied from the shadcn registry, with small Planwise changes marked by a `// Planwise:` comment. Treat them as a library: do not restyle them for one page. |
| `src/components/page.tsx` | `PageHeader`, `Breadcrumbs`, `PageIntro`, `Section`, `StatStrip`, `EmptyState`, the skeletons, `ErrorState`. |
| `src/components/form.tsx` | `Field`, `PasswordInput`, `CheckboxField`, `SwitchField`, `ChoiceCards`, `FormSection`, `FormActions`. |
| `src/components/commit-inputs.tsx` | For a control that saves the moment it changes: `SavedDateInput`, `ChoiceSelect` (a `NativeSelect`), `useHeldChoice` (for a Radix `Select`). Section 8. |
| `src/components/modal.tsx` | `Modal`: the usual dialog (title, description, content). |
| `src/components/confirm-dialog.tsx` | `ConfirmDialog` and `useConfirm()`: "are you sure?". |
| `src/lib/notify.ts` | `notify.success / error / info`: toasts. |
| `src/lib/focus-return.ts` | Puts the focus back on what opened a dialog. `DialogContent`, `AlertDialogContent` and `DropdownMenuItem` use it; pages do nothing. Section 11. |
| `src/components/data-table.tsx` | `DataTable`, `TableCard`, `SortableHead`, `RowActions`, `ListMore`. |
| `src/components/filter-bar.tsx` | `FilterBar`, `FilterSelect`, `FilterNativeSelect`, `FilterDate`. |
| `src/components/issue/filters.tsx` | `useUrlFilters` (filters kept in the address of the page) and `IssueFilters`, the filter row of every list of items. |
| `src/components/nav-tabs.tsx` | `NavTabs`: tabs that are pages (real links). |
| `src/components/settings.tsx` | `SettingsLayout`, `SettingsSection`. |
| `src/components/route-error.tsx` | `RouteError`, `RouteNotFound`, `NotFoundFrame`: what `error.tsx` and `not-found.tsx` show. Section 12. |
| `src/components/user-avatar.tsx` | `UserAvatar`: a person as a coloured circle. |
| `src/components/issue/bits.tsx` | `StatusBadge`, `StatusDot`, `PriorityIcon`, `PriorityLabel`, `TypeIcon`, `TypeLabel`, `LabelChip`, `Person`, `DueDate`, `IssueLink`. |
| `src/components/issue/detail.tsx` | `Detail`: one labelled fact in a side panel. |
| `src/components/tickets/bits.tsx` | Help desk: `LevelBadge`, `LevelSelect`, `SlaBadge`, `WaitingOnBadge`, `Stars`. |
| `src/components/shell/*`, `src/components/app-shell.tsx`, `src/components/tickets/portal-shell.tsx` | The frame around every signed-in page: the staff app's and the help portal's (section 16). |
| `src/app/globals.css` | The theme tokens, light and dark. |

Icons come from `lucide-react`. Import the names that end in `Icon` (`PlusIcon`, `Trash2Icon`).

## 2. Rules that do not bend

- **Nothing from another origin.** The Content Security Policy (`src/lib/csp.ts`) allows
  scripts only with the per-request nonce and loads nothing from a CDN. No web fonts, icon
  fonts, images or scripts from elsewhere. Fonts are self-hosted, including Noto Sans
  Devanagari. Inline `style` attributes are allowed (Radix and Sonner need them); inline
  `<script>` is not.
- **The shadcn CLI does not work here** (its registry host is not reachable). To add a
  component, copy its source from
  `raw.githubusercontent.com/shadcn-ui/ui/main/apps/v4/registry/new-york-v4/ui/<name>.tsx`
  into `src/components/ui/`, change the imports to `@/lib/utils` and `@/components/ui/...`,
  and import primitives from `"radix-ui"` (`import { Dialog as DialogPrimitive } from "radix-ui"`).
  Add npm packages with an exact version and keep `package-lock.json` in step
  (`npx --yes npm@11 install --package-lock-only --save-exact <pkg>@<version>`, then `npm ci`).
- **A restyle changes structure and components, nothing else.** Do not change API calls,
  query keys, routes, data logic or what a person is allowed to do. Do not remove or hide a
  feature. Planwise should still look like Planwise.
- **The "Built by Wisp-tech" credit stays.** `scripts/check-attribution.sh` (run it from the
  repository root) fails the build if the credit in `components/brand.tsx`,
  `components/app-shell.tsx`, `app/(auth)/layout.tsx`, `app/layout.tsx` or `proxy.ts` goes
  missing. It looks for exact strings, including class names on `<BuiltBy>`: read the script
  before you touch those lines.
- **Dark mode follows the device.** There is no theme switch and no `.dark` class. `dark:`
  is a custom variant for `@media screen and (prefers-color-scheme: dark)`, so print is
  always light. Use tokens and both modes come free.
- **No `leading-none` on text.** It clips Devanagari. Use `leading-tight` or `leading-snug`.

## 3. Theme

Use the token classes, never a raw colour, so light and dark both work.

| Token (as a class) | For |
| --- | --- |
| `bg-background`, `text-foreground` | The page and its text. |
| `bg-card` | Cards, panels, lists, tables, dialogs. |
| `bg-popover` | Menus, popovers, select lists. |
| `bg-primary text-primary-foreground`, `text-primary` | The one main action; links; the current place. Planwise green. |
| `bg-secondary`, `bg-muted`, `text-muted-foreground` | Quiet surfaces and secondary text (it passes AA on white and on card). |
| `bg-accent` | Hover and keyboard highlight. |
| `bg-selected text-selected-foreground` | The current item in a menu or a chosen card. |
| `text-destructive`, `bg-destructive/10`, `border-destructive/50` | Errors and deleting. |
| `text-success`, `text-warning`, `text-info` | Done, needs attention, information. |
| `border`, `border-input` | Dividers; the clearer edge of a form control. |
| `ring-ring/50` with `ring-[3px]` | The focus ring. Every component has it; copy it when you build a custom control: `outline-none focus-visible:border-ring focus-visible:ring-[3px] focus-visible:ring-ring/50`. |
| `chart-1` to `chart-5` | Chart series. |

Radius: `rounded-md` (6px) for controls, `rounded-lg` (8px) for cards and panels,
`rounded-sm` inside menus. Shadow: `shadow-xs` on cards and controls, `shadow-md` on things
that float.

Spacing and type:

- A page is a `PageHeader` followed by content with `gap-4` between blocks; `gap-6` between
  the sections of a long page.
- Inside a card or form: `gap-4` between fields, `gap-1.5` between a label and its control
  (`Field` does this), `gap-2` between buttons.
- Type sizes: page title `text-[1.375rem] sm:text-[1.625rem] font-bold` (PageHeader does
  it), section title `text-lg font-semibold` (Section), card title `text-base font-semibold`
  (CardTitle), body `text-sm`, help text `text-sm text-muted-foreground`, small meta
  `text-xs text-muted-foreground`. Item keys are `font-mono text-xs text-muted-foreground`.
- One `<h1>` per page. Card and section titles are `<h2>` (CardTitle takes `as` if a card
  sits inside a section and needs `h3`). An `EmptyState`'s title is a heading too: `h2` by
  default, `headingLevel="h3"` inside a `Section` or a card with its own title.

## 4. Which component for which job

| You need | Use | Not |
| --- | --- | --- |
| The top of a page | `PageHeader` (title, description, actions, optional `breadcrumbs`) | a hand-made `<h1>` row |
| The first line of a page under a tab bar (Admin, a project) | `PageIntro` (a sentence, and the page's actions on the right) | a second `PageHeader` |
| A titled part of a page | `Section`, or a `Card` with `CardHeader` / `CardTitle` / `CardDescription` / `CardAction` | bare `<h2>` plus divs |
| A row of figures | `StatStrip` | a grid of cards |
| A button | `Button` (section 6) | `<button className=...>` |
| A text field with a label | `Field` + `Input` / `Textarea` | `<label>` wrapped around an input |
| A password | `Field` + `PasswordInput` | |
| A yes/no in a form that is saved with a button | `CheckboxField` | `<input type="checkbox">` |
| A yes/no that takes effect at once | `SwitchField` | a checkbox |
| One of a few options, each needing a line of explanation | `ChoiceCards` | toggle buttons |
| One of a short list (up to about 15), especially with a colour or icon | `Select` (Radix) | |
| One of a long list, or people, projects, tasks | `NativeSelect` | Radix Select |
| A date or a select that saves the moment it changes | `SavedDateInput`, `ChoiceSelect`, or a `Select` with `useHeldChoice` (section 8) | `onChange` that saves on every key |
| Several of a list | `Popover` + `Checkbox` rows (see `LabelPicker` in `issue/fields.tsx`) | a multi-select |
| A dialog with a form | `Modal` + `FormActions` | `Dialog` parts by hand, unless it is unusual |
| "Are you sure?" | `useConfirm()` or `ConfirmDialog` | `window.confirm`, or inline "Yes / No" links |
| "Saved", "Deleted", "Copied" | `notify.success(...)` | a green alert that stays on the page |
| A problem the person must read or act on | `Alert` (`variant="destructive"`, `"warning"`, `"info"`, `"success"`), with `AlertActions` for its buttons | a toast |
| A table | `DataTable`, or `Table` parts + `SortableHead` + `RowActions` | `<table>` with classes |
| Everything you can do to a row | `RowActions` (a "⋯" `DropdownMenu`) | a row of small buttons |
| Filters above a list | `FilterBar` + `FilterSelect` / `FilterNativeSelect` / `FilterDate` + `SwitchField` | toggle-button groups, or a label above each control |
| "Showing 100 of 240" and "Show more" | `more` on `DataTable`, or `ListMore` under a list | a bare "Load more" button |
| Tabs that are pages | `NavTabs` | buttons with `role="tab"` |
| Tabs inside one page | `Tabs`, `TabsList variant="line"`, `TabsTrigger`, `TabsContent` | hand-made tablist |
| A status | `StatusBadge` (a `Badge` with `variant={status.category}`) | coloured text |
| A fact that is not a status (a role, a group, a count) | `Badge` (default lozenge, or `variant="outline"`) | |
| A person | `UserAvatar` with the name beside it; `Person` for an assignee | initials drawn by hand |
| A menu on a button | `DropdownMenu` | a positioned div |
| Something that opens next to a button and holds controls | `Popover` | a positioned div with a mousedown listener |
| A hint on an icon-only button | `title` and `aria-label`, or `Tooltip` | nothing |
| Part of a form that folds away | `Collapsible` | a `hidden` class toggled by hand |
| Loading a page / list / table / card | `PageSkeleton`, `ListSkeleton`, `TableSkeleton`, `CardSkeleton`, `CardGridSkeleton`, or `Skeleton` shapes | "Loading…" text (`Loading` is only for a small wait inside a menu or panel) |
| Nothing to show | `EmptyState` | a grey sentence, for a whole page or list |
| A request failed | `ErrorState` with `onRetry` | |
| A refresh failed, but the page still has what it loaded before | Keep showing it, with an `Alert variant="warning"` above ("Can't refresh the queue right now") | replacing the page with an error |
| Progress of an upload, on its own line | `Progress` from `ui/progress` | `<progress>` |
| "42% complete" inside a row or heading | `Progress` from `components/project/planning` (it is made of spans) | `ui/progress` (a block element) |

## 5. Page anatomy

```tsx
<>
  <PageHeader
    title="Projects"
    description="Each team works in its own project."
    actions={<Button onClick={...}><PlusIcon aria-hidden />New project</Button>}
  />
  <FilterBar label="Filter projects" active={...} onClear={...}>...</FilterBar>
  {query.isPending ? <CardGridSkeleton />
    : query.error ? <ErrorState error={query.error} onRetry={() => void query.refetch()} />
    : rows.length === 0 ? <EmptyState icon={<FolderKanbanIcon />} title="No projects yet" action={...}>What to do next.</EmptyState>
    : <the list>}
</>
```

- **One primary action per screen**: the only filled (`variant="default"`) button outside a
  dialog. It goes last in `PageHeader`'s `actions` (top right; under the title on a phone).
  Anything else there is `variant="outline"`.
- **Actions sit where people expect them.** Page actions: top right. A card's one link or
  button: `CardAction` (top right of the card). A row's actions: the `RowActions` menu at
  the end of the row. A form's buttons: `FormActions` at the end, main action last.
  Deleting: last in a menu after a separator, or alone at the bottom of a panel, in red.
- **Breadcrumbs** on pages that are inside something: `breadcrumbs={[{ label: "Projects",
  href: "/projects" }, { label: project.name }]}`. The last crumb is the current page and
  has no link.
- **Pages under a tab bar** (`/p/KEY/...`, `/admin/...`) already have their title from the
  frame around them (`ProjectFrame`, the admin layout). They do not add a `PageHeader`; they
  start with `PageIntro`: one sentence that says what the page is for, and the page's actions
  on the right, main action last.

  ```tsx
  <PageIntro actions={<Button onClick={...}><PlusIcon aria-hidden />New team</Button>}>
    Teams are groups of people you can add to a project in one step.
  </PageIntro>
  ```
- **`Section`** is a titled part of a page that is not a card: an `<h2>`, an optional
  description, `actions` on the right, then the content. The actions stay on the right
  however long the description is; on a phone they drop under a description instead of
  squeezing it (a heading alone keeps them beside it). `SettingsSection` does the same for a card (`action`).
- **Width.** Lists, tables and boards use the full width. A page that is mostly a form or
  prose is capped: `max-w-3xl` (`SettingsLayout` does this).

## 6. Buttons

`Button` never submits a form unless you write `type="submit"`.

| Variant | For |
| --- | --- |
| `default` | The main action. One per screen, one per dialog. |
| `outline` | Other actions next to it; "Attach files", "Add sub-task". |
| `ghost` | Quiet actions: Cancel, Edit, icon buttons, toolbar buttons. |
| `secondary` | A pressed toggle ("Following"). |
| `destructive` | The confirm button of a delete. Not the button that opens the confirmation: that one is `ghost` with `text-destructive`. |
| `link` | A link that has to be a button ("Forgot your password?"). |

Sizes: `default` (36px) in forms and headers, `sm` (32px) inside sections and rows, `xs` for
actions under a comment, `lg` (40px) for the one button on an auth page, `icon`, `icon-sm`
for icon-only buttons.

- An icon goes before the words: `<Button><PlusIcon aria-hidden />New project</Button>`. No
  "+" or emoji typed into the label.
- An icon-only button needs `aria-label` and `title`, and the label must say what it acts on
  when there are several on a page: `aria-label={`Remove ${file.filename}`}`.
- While a request runs, disable the button and change its words: "Saving…", "Creating…".
- A link that looks like a button: `<Button asChild><Link href=...>...</Link></Button>`.

## 7. Forms

```tsx
<Field label="Name" hint="For example: Marketing" error={errors.name}>
  {(props) => <Input {...props} value={name} onChange={...} required />}
</Field>
```

`Field` makes the id, ties the label, the hint and the error to the control, and announces
the error. Always spread `props` on the control. The control can be `Input`, `Textarea`,
`NativeSelect`, a `SelectTrigger`, or a custom control that accepts `id`,
`aria-describedby` and `aria-invalid`.

- Mark the few optional fields with `optional` (it adds " (optional)" after the label); do
  not mark the required ones with an asterisk.
- A hint says what to type, with an example. An error says what is wrong and how to fix it,
  in the field (`error=`), from `fieldErrors(mutation.error)`. An error that belongs to no
  field goes in an `<Alert variant="destructive">` above the buttons.
- `FormActions` holds the buttons: Cancel (`ghost`) first, the main action last. `start=`
  takes an action kept apart on the left ("Discard"). On a phone they stack, main action on
  top.
- Group a long form with `FormSection`. Fold rarely used fields into a `Collapsible`.
- Two fields side by side: `grid gap-4 sm:grid-cols-2`. They stack on a phone.
- A setting that saves the moment it changes (a `Switch`, a `Select` in a settings card, a
  field in the item's Details panel) has no Save button; confirm it with `notify.success`.
  Dates and selects that save this way use the controls in `commit-inputs.tsx` (section 8).
- A long text a person may lose (a comment, a page, a request) keeps a draft in the browser
  (`useTextDraft` / `useDraft` in `lib/drafts.ts`). When one comes back, say so in an
  `Alert variant="info"` under the box. On a ticket the draft remembers whether it was a
  reply or an internal note; an internal note that comes back says so in a warning.
- `Detail` (`components/issue/detail.tsx`) is `Field compact` for a side panel: pass a
  function for a control, plain children for a read-only value.

Settings pages: `SettingsLayout` with one `SettingsSection` per subject (title, a sentence
that says what it changes, the controls). A section that is a form passes `onSubmit` and its
Save button as `footer`. Use `danger` for a section that archives or deletes.
`app/(app)/settings/page.tsx` is the example.

## 8. Selects

There are two, on purpose.

**`Select` (Radix)**, from `ui/select`: a button with the role `combobox` that opens a
`listbox` in a layer over the page. Options can show a dot, an icon or a badge. Use it for a
short, fixed list: Status, Priority, Type, an email frequency, a filter with a handful of
values (`FilterSelect`).

```tsx
<Field label="Priority">
  {(props) => (
    <Select value={String(value)} onValueChange={(v) => onChange(Number(v))}>
      <SelectTrigger {...props}><SelectValue /></SelectTrigger>
      <SelectContent>
        {PRIORITIES.map((p) => (
          <SelectItem key={p.value} value={String(p.value)}>
            <PriorityIcon priority={p.value} decorative />{p.label}
          </SelectItem>
        ))}
      </SelectContent>
    </Select>
  )}
</Field>
```

- An item's value cannot be the empty string. For "none" or "all" use a stand-in value and
  translate it (`FilterSelect` uses `__all__`).
- Icons inside an item must be decorative (`aria-hidden`, or the `decorative` prop of
  `PriorityIcon` / `TypeIcon`), or the option is read out twice.
- Label it with `Field` (id on the trigger) or `aria-label` on the trigger. Do not wrap it
  in a `<label>`.

**`NativeSelect`**, from `ui/native-select`: a real `<select>`. Use it when the list can be
long or is made of people, projects, tasks, epics, task lists or sprints, and for the small
"Move to…" control on a board card. On a phone it opens the system picker, which scrolls and
searches better than any custom list; on a desktop people can type to jump. `className`
styles the `<select>`; `wrapperClassName` sizes the box around it.

When unsure: more than about 15 options, or the options are user data that grows, means
`NativeSelect`.

**Controls that save at once** (`components/commit-inputs.tsx`). A date typed part by part,
a `<select>` walked with the arrow keys and a closed Radix `Select` that jumps while letters
are typed all report every value they pass. When each of those is a save, the server gets
several, with history entries and emails for values nobody chose. So:

- A date: `<SavedDateInput value={due} onSave={(day) => ...} />`. It saves once, when the
  date is whole or emptied, on blur or Enter.
- A `NativeSelect`: `<ChoiceSelect value={id} onChoose={(id) => ...}>` with `<option>`
  children. A click saves at once; arrow keys save where the person stops (blur, Enter, or a
  short pause).
- A Radix `Select`: `const held = useHeldChoice(value, onChoose)`, then
  `<Select {...held.select}>` and `<SelectTrigger {...held.trigger}>`. A choice from the open
  list saves at once; letters typed on the closed button are held until the person stops.
  `StatusSelect`, `PrioritySelect`, `TypeSelect`, `RoleSelect`, `LevelSelect` and
  `EmailModeSelect` are built this way: use them.

The same goes for filters kept in the address (`FilterDate` does it). A change that moves
something between customers (a person's client) is not saved from a select at all: it is a
dialog with Save, and the dialog says what Save will do.

## 9. Tables and lists

`DataTable` for a plain table:

```tsx
<DataTable
  caption="People with an account, with their role and when they last signed in"
  columns={[
    { key: "name", header: "Name", rowHeader: true, sortValue: (u) => u.display_name, cell: (u) => ... },
    { key: "role", header: "Role", hideBelow: "sm", cell: (u) => <Badge>{...}</Badge> },
    { key: "seen", header: "Last seen", align: "right", hideBelow: "md", sortValue: (u) => u.last_seen_at, cell: ... },
  ]}
  rows={query.data}
  rowKey={(u) => u.id}
  loading={query.isPending}
  rowActions={(u) => ({ label: `Actions for ${u.display_name}`, actions: [
    { label: "Reset password", onSelect: ... },
    { label: "Deactivate", destructive: true, onSelect: ... },
  ] })}
  empty={<EmptyState title="No one yet" action={...}>Invite the first person.</EmptyState>}
/>
```

- **Sorting**: give a column `sortValue` and its heading becomes a button; the `<th>` carries
  `aria-sort`. Sorting on the server: build the table from `Table` parts and use
  `SortableHead` with your own state.
- **Row actions**: one action is a small `Button` in the last cell; two or more go in
  `RowActions`. Destructive ones are red, last, after a separator, and ask first
  (`useConfirm`).
- **Phones**: keep the first column (what the row is) and the status. Mark the rest
  `hideBelow: "sm" | "md" | "lg"`. If a hidden column matters on a phone, repeat it as a
  second line inside the first cell with `sm:hidden`. The table scrolls sideways inside its
  card as a last resort; the page itself must never scroll sideways.
- Numbers and dates are right-aligned (`align: "right"`) and `tabular-nums`.
- A list of items that are not really columns (tasks with a title, status and date) reads
  better as a `<ul className="flex flex-col divide-y rounded-lg border bg-card">` of rows.
  Home's "My tasks" and the item page's sub-tasks are examples.
- An empty table says what would be here and what to do next, with the button that does it
  when the person is allowed to.
- **Totals**: give columns a `footer` ("Total" in the first, the sums in the others) and the
  table gets a totals row. `header` can be an element when a heading needs more than words.
- **A list that is not whole** says so. `more={{ shown, total, noun: "targets", onMore,
  loading }}` on `DataTable` draws "Showing 100 of 240 targets." and "Show more" at the foot
  of the card; `ListMore` is the same line for a list that is not a `DataTable`. Without
  `total` (the server pages by cursor) it reads "Showing the first 50 items."; without
  `onMore` there is no button, and `note` says what to do instead ("Choose a shorter
  period"). A list the server cuts without paging gets an `Alert variant="warning"` above it
  (`cutNote` in `lib/caps.ts` writes the sentence), or the same sentence as a hint under the
  picker it shortens.

Filters: `FilterBar` (it shows "Clear filters" as soon as `active` is true). Every filter is
one box that says what it filters, so no filter needs a label above it:

- `FilterSelect`: a short, fixed list. The button reads "Group: Marketing"; options can carry
  a dot or an icon (`icon`). `value` is `null` for "all".
- `FilterNativeSelect`: a long list, or people, projects, clients. `<option>` children; the
  empty value means "no filter".
- `FilterDate`: a date ("Due from: 12/01/2027"). It reports a date once, when it is whole.
- `SwitchField` for an on/off filter, at the end.

A filter that narrows the list is outlined in the primary colour. With more than three
filters pass `collapsible` (and `count`): on a phone the row folds behind one "Filters"
button. Keep filters in the address with `useUrlFilters`, so a filtered list can be
bookmarked and sent as a link. When the filters leave nothing, show a compact `EmptyState`
with a "Clear filters" button.

## 10. Tabs

- **Tabs that are pages** (the project tabs, the admin tabs): `NavTabs`. Each tab is a link
  with its own address; the current one has `aria-current="page"`. Tests find them with
  `getByRole("link", { name: "Board" })`. A tab is current when the path matches; `exact`
  limits that to the path itself, and `current` lets the page decide (for tabs told apart
  by a query string, like `?tab=members`). On a narrow screen the row scrolls sideways and
  brings the current tab into view.
- **A second row of tabs under the first** (a project's Settings has its own tabs under the
  project's): `<NavTabs level={2}>`. They are quieter pills, so it is clear which row is the
  project's and which belongs to the page.
- **Tabs inside a page** (Comments / Time / History on an item): `Tabs` with
  `TabsList variant="line"`. These have the roles `tablist`, `tab` and `tabpanel`; only the
  chosen panel is mounted.

## 11. Feedback

Every action a person takes gets an answer.

| What happened | Show |
| --- | --- |
| A save, add, delete, copy worked | `notify.success("Comment added.")`. One short sentence with a full stop. For repeated inline saves pass `{ id: "..." }` so toasts replace each other. |
| A form failed | The error in the form: `Field error`, or an `Alert variant="destructive"` above the buttons. Never only a toast. |
| An inline save failed | An `Alert variant="destructive"` next to the control (the item's Details panel does this), or `notify.error(error)` when there is no place for one. |
| Something is in a state the person should know about | `Alert` on the page: archived project (`warning`), view only, a draft was restored (`info`). |
| Something is about to be deleted or cannot be undone | `useConfirm` / `ConfirmDialog` first. |

Confirming:

```tsx
const confirm = useConfirm();
...
onClick={async () => {
  if (await confirm({ title: "Delete this comment?", description: "People will see that a comment was deleted, but not what it said.", confirmLabel: "Delete", destructive: true })) remove.mutate();
}}
```

The title is a question that names the thing. The description says what happens and whether
it can be undone. The confirm button repeats the verb ("Delete", "Remove", "Archive"), never
"OK" or "Yes". Use the `ConfirmDialog` component instead of the hook when the dialog should
stay open while the request runs and show its error (deleting an item does this).

**Focus comes back.** When a `Modal`, a `ConfirmDialog` or a `useConfirm()` question closes,
the focus returns to the button that opened it, also when that was an item in a row's "⋯"
menu (the focus then returns to the "⋯" button). This is built into `DialogContent`,
`AlertDialogContent` and `DropdownMenuItem`; a page does not manage focus itself. If the
opener is gone (the row was deleted), the focus is left to the browser.

## 12. Loading, empty, error

- **Loading**: a skeleton with roughly the shape and height of what is coming, so nothing
  jumps when it arrives. A whole page: `PageSkeleton` (add `stats` when it starts with a
  `StatStrip`). A skeleton announces "Loading" once to screen readers; do not add text.
- **Empty**: `EmptyState` with a title that names what is missing, a sentence that says what
  to do, and the action if the person may take it. Say who can help when they may not ("Ask
  a project admin to add you"). `compact` inside a card.
- **Error**: `ErrorState error={query.error} onRetry={() => void query.refetch()}`. Pass
  `what="the project MKT"` on pages where a 404 means "not found or not a member". Show it
  only when there is nothing to show (`query.error && !query.data`): a page that loaded and
  then failed to refresh keeps what it has, with a warning `Alert` above. Where the error
  replaces the whole page (a project or an item that does not exist), also pass
  `back={{ href: "/projects", label: "See projects" }}` so the person has a way out.
  A request the server refused (404, 403 and the like) is not asked again; a dropped
  connection or a server error gets one more try (`app/providers.tsx`).
- **A page that crashed, or an address that does not exist**: `app/error.tsx`,
  `app/(app)/error.tsx`, `app/(portal)/error.tsx` and `app/not-found.tsx` render `RouteError`
  and `RouteNotFound` from `components/route-error.tsx`, inside the shell the person was in
  (`NotFoundFrame` picks the portal's for a requester), so the menu is still there.
  `RouteError` is a `PageHeader` with a destructive `Alert` and "Try again"; `RouteNotFound`
  is an `EmptyState` whose title is the page's `<h1>`. `app/global-error.tsx` is the last
  resort and uses no components.

## 13. Words, phones, dark mode, keyboard

**Words.** Plain language, for people who do not work in software.

- Say what a thing does, not what it is called in the code. "Task dates must fall between
  the project's start and end dates", not "Enforce date constraints".
- Buttons are verbs that say the result: "Create project", "Log time", "Attach files".
- Sentence case everywhere. No exclamation marks, no "please", no "successfully".
- Errors say what to do next.
- The same thing has the same name everywhere: item, task, project, member, project admin,
  Planwise admin.

**Phones** (check at 390px and 360px).

- Nothing scrolls sideways except inside a table card or a tab bar. Two things make a page
  scroll sideways by accident, and both are handled in shared code, so keep using it: a wide
  table inside a grid or flex item (the item needs `min-w-0`; `Card` has it, give it to your
  own wrappers), and `sr-only` text inside a box that scrolls sideways (the box needs
  `relative`; `Table` and every `overflow-x-auto` box get it from `globals.css`).
- Touch targets are at least 36px high; menu items in the side menu are 44px.
- Inputs and selects are 16px text on phones (the components do this) so iOS does not zoom.
- Grids collapse to one column; a side panel moves under the title (the item page shows its
  four main details and folds the rest behind "Show all details").
- A dialog is nearly full width and scrolls inside itself.

**Dark mode.** Look at every screen in dark. If something is unreadable, a raw
colour was used where a token should be.

**Keyboard and screen readers.**

- Everything works with Tab, Enter, Space, arrows and Escape. Radix gives you this for
  dialogs, menus, selects, tabs and popovers; keep it by using them.
- The focus ring is always visible. Never `outline-none` without the ring classes.
- Colour is never the only cue: a status has words, an error has an icon and text.
- Decorative icons are `aria-hidden`. An icon that carries meaning alone has `role="img"`
  and `aria-label`.
- A page-level shortcut (the "C" key for Create) must ignore key presses inside inputs,
  dialogs, menus and listboxes.

## 14. Checklist for a new or changed page

1. List what the page does: every request, every action, every state (loading, empty,
   error, a failed refresh, view only, archived).
2. The top is a `PageHeader`, or a `PageIntro` under a tab bar. Find the one primary action.
3. Loading is a skeleton, a failed first load is `ErrorState` + `onRetry`, nothing to show
   is an `EmptyState`, a list that is cut says so (`more`, `ListMore`).
4. Build it from the components in section 4. In particular:
   - `Field` for every labelled control; `CheckboxField` or `SwitchField` for a yes/no;
   - `Select` or `NativeSelect` (section 8), and the `commit-inputs` controls where a
     change saves at once;
   - `DataTable` or `Table` parts; `FilterBar` with its filter boxes;
   - `useConfirm` before anything that deletes or cannot be undone (never the browser's
     own confirm box);
   - `notify.success` for "saved"; lucide icons; tokens, not raw colours.
5. Every mutation answers: a toast on success ("Client saved for Rita."), an error where
   the person will see it, a disabled button with "…ing" words while it runs.
6. Read every label, hint, empty state and error on the page aloud. Rewrite the ones a new
   colleague would not understand.
7. Look at it: 1360x900 and 390x844, light and dark, with real data, with no data, as a
   viewer, and (for the portal) as a requester. Open every dialog, menu and select. Check
   the browser console: no CSP violations, no hydration warnings.
8. Tab through it. Every control reachable, named and visibly focused; closing a dialog
   puts the focus back where it was.
9. `npm run typecheck && npm run lint && npm test && npm run build`,
   `bash scripts/check-attribution.sh` from the repository root, then the e2e suite
   (section 15).

Do not edit the shared files in section 1 to suit one page. If a building block is missing
something, add it as an option that other pages can use, and say so in your commit message.

## 15. Tests

The e2e tests (`e2e/tests`) find things the way a person does: by role and by name. Keep
those stable and the tests survive a restyle.

- **Keep accessible names.** Labels ("Email", "Password", "Title", "Status", "Priority"),
  button names ("Sign in", "Comment", "Create"), headings and the texts tests look for.
  Before renaming anything, search `e2e/tests` for it.
- **A Radix `Select` is not a `<select>`.** `selectOption()` and `toHaveValue()` do not work
  on it. Use the helper:

  ```ts
  import { choose } from "./helpers";
  await choose(page, dialog.getByLabel("Priority"), "High");
  await expect(page.getByLabel("Status")).toContainText("Done");
  ```

  The listbox is rendered in a layer over the page, outside the dialog the field is in, so
  the helper looks for the option on `page`, not inside the dialog. Option names are the
  words only ("High", not "↑ High").
- **A `NativeSelect` is a `<select>`**: `selectOption({ label: "Done" })` and
  `toHaveValue()` work as before. If you turn a native select into a Radix one (or back),
  change its tests in the same commit.
- **The Create button** in the top bar: `createButton(page)` from the helpers. The Create
  dialog has a "Create" button too, so scope by `banner` or by the dialog.
- **Dialogs**: `getByRole("dialog", { name: "New project" })`; a confirmation is
  `getByRole("alertdialog", { name: "Delete this comment?" })`, never the browser's
  `dialog` event.
- **A control that saves at once** saves when the person stops, not on every key: after
  arrow keys or typed letters, press Tab (or wait for the toast) before you count requests.
  `helpdesk-ticket-panel.spec.ts` shows both ways through a held `Select`.
- **Filters** are named by their label: `getByLabel("Due from")` for a `FilterDate` or a
  `FilterNativeSelect` (both take `selectOption` / `fill` and `toHaveValue`), and
  `getByRole("combobox", { name: "Level" })` with `choose()` for a `FilterSelect`.
  A `collapsible` filter bar is folded on the phone project: call `showFilters(page)` from
  `helpers.ts` first (it does nothing on a wide screen).
- **Text that is also in a text box.** `getByText(reply)` matches the comment box while the
  reply is still in it, as well as the posted comment. Wait for the "sent" toast or for the
  box to be empty, or look inside the list (`getByRole("listitem").filter({ hasText })`).
- **A page with an empty list has its main button twice** (in the header and in the empty
  state): use `.first()`.
- **Toasts** are found by text: `await expect(page.getByText("Status saved.")).toBeVisible()`.
  They are `<li>` elements; a locator like `page.locator("li").filter({ hasText })` can match
  one, so make the text specific.
- **Tabs**: `NavTabs` are links (`getByRole("link", { name: "Board" })`); in-page tabs are
  `getByRole("tab", { name: "History" })`.
- **`getByLabel` also matches `aria-label`.** Two controls named "Search" on one page break
  `getByLabel("Search", { exact: true })`; name the second one for what it does ("Open
  search").
- **The menu**: the button "Menu" in the top bar. On a phone the menu is
  `getByRole("dialog", { name: "Menu" })`; on a wide screen it is
  `getByRole("navigation", { name: "Main" })`.
- **Hidden file inputs** still take `setInputFiles`.
- The suite runs as `desktop` and as `phone` (a Pixel 7); `img.spec.ts` also runs in Firefox
  and WebKit. A control hidden on phones needs a branch on `testInfo.project.name`, or
  better, a design that keeps it reachable.
- Keep tests meaningful. When a flow gains a step (a confirmation), add the step to the
  test; do not delete the test.

## 16. The shells

`components/app-shell.tsx` builds the frame from parts in `components/shell/frame.tsx`:

```tsx
<ShellFrame
  sidebar={<ShellSidebar brand={<ShellBrand name="Planwise" />} footer={...}><ShellNav groups={...} /></ShellSidebar>}
  topBar={<ShellTopBar brand={...} actions={<>...<ShellUserMenu ... /></>}><ShellSearch /></ShellTopBar>}
  banner={...}
>
  {page}
</ShellFrame>
```

- The menu is data: `NAV` in `app-shell.tsx`, a list of groups of `{ href, label, icon }`.
  Add a place by adding a line. `adminOnly` shows it to Planwise admins only; `staffOnly`
  keeps it from requesters; `visibleNav(groups, { isAdmin, isStaff })` applies both.
  `AppShell` takes a `nav` prop, so another audience can be given other groups.
- Another shell reuses `ShellFrame`, `ShellSidebar`, `ShellNav`, `ShellTopBar` and
  `ShellUserMenu` with its own groups, brand and top-bar actions. The help portal does:
  `components/tickets/portal-shell.tsx` (two places, no search, no projects; its own
  "New request" button and the bell). Nothing in `components/shell/` knows which places
  exist. `ShellNav` takes `isCurrent` for a shell whose places do not nest by path (a ticket
  at `/portal/t/KEY` belongs to "My tickets").
- Requesters (portal-only accounts) never see the app's frame: `StaffOnly` in
  `app/(app)/layout.tsx` sends them to `/portal`. Everything a requester can reach is under
  `app/(portal)`: the help desks and their request types (`/portal`), the request form
  (`/portal/new`), "My tickets" (`/portal/tickets`), one ticket (`/portal/t/KEY`),
  notifications (`/portal/notifications`) and "Your settings" (`/portal/settings`, from the
  user menu). The portal's pages use the same
  blocks as the staff app, and its settings page asks only what a requester can answer
  (email updates and the password); it does not link into the staff app.
- On a wide screen the menu folds to icons (the "Menu" button, or Ctrl/Cmd+B); the choice is
  kept in the `planwise_sidebar` cookie and read on the server in `app/(app)/layout.tsx`, so
  it does not jump on load. Below 1024px the menu is a sheet.
- The frame keeps the skip link, the system status banner for admins, the session-expiry
  dialogs (`components/session.tsx`), the list of the person's projects, and the credit.

## 17. The areas of the app

Every page is built from the blocks above. This is where each area lives, with what is
particular to it.

| Area | Files | Worth knowing |
| --- | --- | --- |
| Shell, session | `components/app-shell.tsx`, `components/shell/*`, `app/(app)/layout.tsx`, `components/session.tsx`, `components/system-status.tsx`, `components/reminder-alerts.tsx` | Section 16. The session dialogs (signed out, signed in as someone else) are part of the frame. |
| Auth | `app/(auth)/*` | One `lg` button per page. |
| Home, My work, Search, Notifications, Your settings | `app/(app)/page.tsx`, `my-work/`, `search/`, `notifications/`, `settings/`, `components/bell.tsx` | Search keeps its filters in the address. |
| Projects, a project's frame | `app/(app)/projects/page.tsx`, `components/project/context.tsx` | The project's tabs are `NavTabs`; pages under them start with `PageIntro`. |
| A project's work | `app/(app)/p/[key]/page.tsx` and `components/board/board.tsx` (Board), `list/`, `bugs/`, `tasks/`, `gantt/`, `sprints/`, `dashboard/`, `components/issue/issue-list.tsx`, `components/issue/filters.tsx`, `components/charts.tsx` | The board's "Move to…" is a `ChoiceSelect` and its drag and drop is covered by tests. A failed refresh keeps the cards. |
| The item page | `app/(app)/i/[issueKey]/page.tsx`, `components/issue/*`, `components/markdown-editor.tsx` | Details save at once (section 8). On a ticket, the reply or internal note switch is part of the comment's draft. |
| Documents, Pages, About, Meetings, Time | `app/(app)/p/[key]/documents/`, `pages/`, `about/`, `meetings/`, `time/`, `components/meetings/*` | Recording is a `Modal` with `dismissible={false}` while it records. |
| Project settings | `app/(app)/p/[key]/settings/page.tsx`, `components/project/*-settings.tsx`, `settings-bits.tsx`, `components/tickets/service-desk-settings.tsx` | Second-level `NavTabs`; one `SettingsSection` per subject. |
| Calendar, Reports, Timesheet, Approvals | `app/(app)/calendar/`, `reports/`, `timesheet/`, `approvals/`, `components/calendar*.tsx`, `components/report.tsx` | Report tables keep their `print:` classes (a report prints as a plain sheet). The month grid keeps its own layout. |
| Help desk for agents | `app/(app)/p/[key]/queue/page.tsx`, `components/tickets/ticket-panel.tsx`, `components/tickets/bits.tsx`, `components/tickets/queue-data.ts` | The queue's views are in-page `Tabs`; it keeps its tickets through a failed refresh. |
| Support reports | `app/(app)/support/page.tsx`, `components/support/*` | Tabs told apart by `?tab=`; filters in the address; the SLA report shows 100 targets at a time. |
| Admin | `app/(app)/admin/*` | People: changing someone's client is a dialog with Save. |
| The help portal | `app/(portal)/*`, `components/tickets/portal-*.tsx` | Section 16. |
| Errors | `app/error.tsx`, `app/(app)/error.tsx`, `app/(portal)/error.tsx`, `app/not-found.tsx`, `app/global-error.tsx`, `components/route-error.tsx` | Section 12. |

Shared and finished; change only by agreement: everything in section 1, plus
`components/project/planning.tsx`, `components/project/avatar.tsx`, `components/brand.tsx`.
