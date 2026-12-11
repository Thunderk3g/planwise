"use client";

/** Clients: the companies the team supports (docs/support-operations.md 1). */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Building2Icon, PlusIcon } from "lucide-react";
import { useState, type ReactNode } from "react";

import { useConfirm } from "@/components/confirm-dialog";
import { DataTable } from "@/components/data-table";
import { Field, FormActions } from "@/components/form";
import { Modal } from "@/components/modal";
import { EmptyState, ErrorState, PageIntro, Section } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
import { notify } from "@/lib/notify";
import type { AdminClient } from "@/lib/types";

const CLIENTS_KEY = ["admin", "clients"] as const;

function useRefreshClients() {
  const queryClient = useQueryClient();
  return () => {
    void queryClient.invalidateQueries({ queryKey: CLIENTS_KEY });
    // Pickers elsewhere read the active list from /clients.
    void queryClient.invalidateQueries({ queryKey: ["clients"] });
  };
}

export default function ClientsPage() {
  const clients = useQuery({ queryKey: CLIENTS_KEY, queryFn: () => apiGet<AdminClient[]>("/admin/clients") });
  const [adding, setAdding] = useState(false);
  const active = clients.data?.filter((c) => c.is_active).length;
  const addButton = (
    <Button onClick={() => setAdding(true)}>
      <PlusIcon aria-hidden />
      Add client
    </Button>
  );
  return (
    <div className="flex min-w-0 flex-col gap-4">
      <PageIntro
        // With no clients yet the empty state below carries the button, so it is not shown twice.
        actions={clients.data?.length === 0 ? null : addButton}
      >
        A client is a company you support. Link people (in People) and projects (in each project&apos;s settings) to a
        client; tickets they raise are then counted against it.
      </PageIntro>
      <Section
        title="Clients"
        description={clients.data ? `${active} active, ${clients.data.length} in all. A deactivated client is no longer offered in pickers; what is already linked to it keeps the link.` : undefined}
        className="min-w-0"
      >
        {clients.error ? (
          <ErrorState error={clients.error} onRetry={() => void clients.refetch()} />
        ) : (
          <ClientsTable clients={clients.data} loading={clients.isPending} addButton={addButton} />
        )}
      </Section>
      {adding ? <AddClientDialog onClose={() => setAdding(false)} /> : null}
    </div>
  );
}

function AddClientDialog({ onClose }: { onClose: () => void }) {
  const refresh = useRefreshClients();
  const [name, setName] = useState("");
  const add = useMutation({
    mutationFn: () => apiPost<AdminClient>("/admin/clients", { name }),
    onSuccess: (client) => {
      setName("");
      notify.success(`${client.name} added.`);
      refresh();
      onClose();
    },
  });
  const errors = fieldErrors(add.error);
  return (
    <Modal open onClose={onClose} size="sm" title="Add a client" description="You can link people and projects to it afterwards.">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          add.mutate();
        }}
      >
        <Field label="Client name" hint="The company's name, for example: Everest Trading" error={errors.name}>
          {(props) => <Input {...props} value={name} maxLength={120} required autoFocus onChange={(e) => setName(e.target.value)} />}
        </Field>
        {add.error && !errors.name ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={add.isPending || !name.trim()}>
            {add.isPending ? "Adding…" : "Add client"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}

function ClientsTable({ clients, loading, addButton }: { clients: AdminClient[] | undefined; loading: boolean; addButton: ReactNode }) {
  const refresh = useRefreshClients();
  const confirm = useConfirm();
  const [renaming, setRenaming] = useState<AdminClient | null>(null);
  const toggle = useMutation({
    mutationFn: (client: AdminClient) => apiPatch<AdminClient>(`/admin/clients/${encodeURIComponent(client.id)}`, { is_active: !client.is_active }),
    onSuccess: (client) => {
      refresh();
      notify.success(`${client.name} ${client.is_active ? "reactivated" : "deactivated"}.`);
    },
  });

  return (
    <>
      {toggle.error ? <Alert variant="destructive">{errorText(toggle.error)}</Alert> : null}
      <DataTable
        caption="Clients, by name"
        rows={clients}
        rowKey={(client) => client.id}
        loading={loading}
        columns={[
          {
            key: "name",
            header: "Name",
            rowHeader: true,
            sortValue: (client) => client.name,
            cell: (client) => (
              <span className="flex flex-wrap items-center gap-1.5">
                <span className="font-medium break-words">{client.name}</span>
                {client.is_active ? null : <Badge variant="warning">Deactivated</Badge>}
              </span>
            ),
          },
          { key: "people", header: "People", align: "right", hideBelow: "sm", sortValue: (client) => client.user_count, cell: (client) => client.user_count },
          { key: "projects", header: "Projects", align: "right", hideBelow: "sm", sortValue: (client) => client.project_count, cell: (client) => client.project_count },
          { key: "open", header: "Open tickets", align: "right", sortValue: (client) => client.open_tickets, cell: (client) => client.open_tickets },
        ]}
        rowActions={(client) => ({
          label: `Actions for ${client.name}`,
          actions: [
            { label: "Rename", onSelect: () => setRenaming(client) },
            client.is_active
              ? {
                  label: "Deactivate",
                  disabled: toggle.isPending,
                  onSelect: async () => {
                    const ok = await confirm({
                      title: `Deactivate ${client.name}?`,
                      description: "It is no longer offered in pickers. People, projects and tickets already linked to it keep the link, and you can reactivate it later.",
                      confirmLabel: "Deactivate",
                    });
                    if (ok) toggle.mutate(client);
                  },
                }
              : { label: "Reactivate", disabled: toggle.isPending, onSelect: () => toggle.mutate(client) },
          ],
        })}
        empty={
          <EmptyState icon={<Building2Icon />} title="No clients yet" action={addButton}>
            Add the companies you support, then choose a client for their people and projects.
          </EmptyState>
        }
      />
      {renaming ? (
        <RenameDialog
          client={renaming}
          onClose={() => setRenaming(null)}
          onDone={() => {
            setRenaming(null);
            refresh();
          }}
        />
      ) : null}
    </>
  );
}

function RenameDialog({ client, onClose, onDone }: { client: AdminClient; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(client.name);
  const save = useMutation({
    mutationFn: () => apiPatch<AdminClient>(`/admin/clients/${encodeURIComponent(client.id)}`, { name }),
    onSuccess: (saved) => {
      onDone();
      notify.success(`Renamed to ${saved.name}.`);
    },
  });
  const errors = fieldErrors(save.error);
  return (
    <Modal open onClose={onClose} size="sm" title={`Rename ${client.name}`} description="The new name shows everywhere the client is linked.">
      <form
        className="flex flex-col gap-4"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Client name" error={errors.name}>
          {(props) => <Input {...props} value={name} maxLength={120} required autoFocus onChange={(e) => setName(e.target.value)} />}
        </Field>
        {save.error && !errors.name ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <FormActions>
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || !name.trim() || name.trim() === client.name}>
            {save.isPending ? "Saving…" : "Save"}
          </Button>
        </FormActions>
      </form>
    </Modal>
  );
}
