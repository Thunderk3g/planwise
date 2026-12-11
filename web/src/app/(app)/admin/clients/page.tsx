"use client";

/** Clients: the companies the team supports (docs/support-operations.md 1). */
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { useState } from "react";

import { EmptyState, ErrorState, Loading } from "@/components/page";
import { Alert } from "@/components/ui/alert";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Modal } from "@/components/modal";
import { Field } from "@/components/form";
import { Input } from "@/components/ui/input";
import { apiGet, apiPatch, apiPost, errorText, fieldErrors } from "@/lib/api";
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
  return (
    <div className="flex flex-col gap-4">
      <AddClientCard />
      {clients.isPending ? <Loading /> : clients.error ? <ErrorState error={clients.error} /> : <ClientsTable clients={clients.data} />}
    </div>
  );
}

function AddClientCard() {
  const refresh = useRefreshClients();
  const [name, setName] = useState("");
  const [added, setAdded] = useState<string | null>(null);
  const add = useMutation({
    mutationFn: () => apiPost<AdminClient>("/admin/clients", { name }),
    onSuccess: (client) => {
      setName("");
      setAdded(client.name);
      refresh();
    },
  });
  const errors = fieldErrors(add.error);
  return (
    <Card>
      <CardHeader>
        <CardTitle>Add a client</CardTitle>
        <p className="text-sm text-muted-foreground">
          A client is a company you support. Link people (in People) and projects (in each project&apos;s settings) to a
          client; tickets they raise are then counted against it.
        </p>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        <form
          className="flex flex-wrap items-end gap-3"
          onSubmit={(e) => {
            e.preventDefault();
            setAdded(null);
            add.mutate();
          }}
        >
          <Field label="Client name" error={errors.name} className="min-w-64 flex-1">
            {(props) => <Input {...props} value={name} maxLength={120} required onChange={(e) => setName(e.target.value)} />}
          </Field>
          <Button type="submit" disabled={add.isPending || !name.trim()}>
            Add client
          </Button>
        </form>
        {add.error && !errors.name ? <Alert variant="destructive">{errorText(add.error)}</Alert> : null}
        {added ? <Alert variant="success">Added {added}.</Alert> : null}
      </CardContent>
    </Card>
  );
}

function ClientsTable({ clients }: { clients: AdminClient[] }) {
  const refresh = useRefreshClients();
  const [renaming, setRenaming] = useState<AdminClient | null>(null);
  const toggle = useMutation({
    mutationFn: (client: AdminClient) => apiPatch<AdminClient>(`/admin/clients/${encodeURIComponent(client.id)}`, { is_active: !client.is_active }),
    onSuccess: refresh,
  });
  const active = clients.filter((c) => c.is_active).length;

  return (
    <Card>
      <CardHeader>
        <CardTitle>Clients ({active} active)</CardTitle>
      </CardHeader>
      <CardContent className="flex flex-col gap-3">
        {toggle.error ? <Alert variant="destructive">{errorText(toggle.error)}</Alert> : null}
        {clients.length === 0 ? (
          <EmptyState title="No clients yet">Add the companies you support, then choose a client for their people and projects.</EmptyState>
        ) : (
          <div className="relative overflow-x-auto">
            <table className="w-full text-left text-sm">
              <caption className="sr-only">Clients, by name</caption>
              <thead className="text-muted-foreground">
                <tr className="border-b">
                  <th scope="col" className="py-2 pr-3 font-medium">Name</th>
                  <th scope="col" className="py-2 pr-3 text-right font-medium">People</th>
                  <th scope="col" className="py-2 pr-3 text-right font-medium">Projects</th>
                  <th scope="col" className="py-2 pr-3 text-right font-medium">Open tickets</th>
                  <th scope="col" className="py-2 font-medium">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {clients.map((client) => (
                  <tr key={client.id} className="border-b align-top last:border-0">
                    <td className="py-2 pr-3">
                      <span className="font-medium">{client.name}</span>{" "}
                      {client.is_active ? null : <Badge variant="warning">Deactivated</Badge>}
                    </td>
                    <td className="py-2 pr-3 text-right tabular-nums">{client.user_count}</td>
                    <td className="py-2 pr-3 text-right tabular-nums">{client.project_count}</td>
                    <td className="py-2 pr-3 text-right tabular-nums">{client.open_tickets}</td>
                    <td className="py-2">
                      <div className="flex flex-wrap justify-end gap-1">
                        <Button size="sm" variant="outline" onClick={() => setRenaming(client)} aria-label={`Rename ${client.name}`}>
                          Rename
                        </Button>
                        <Button
                          size="sm"
                          variant="ghost"
                          disabled={toggle.isPending}
                          onClick={() => toggle.mutate(client)}
                          aria-label={`${client.is_active ? "Deactivate" : "Reactivate"} ${client.name}`}
                        >
                          {client.is_active ? "Deactivate" : "Reactivate"}
                        </Button>
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p className="text-sm text-muted-foreground">
          A deactivated client is no longer offered in pickers. People, projects and tickets already linked to it keep the link.
        </p>
      </CardContent>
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
    </Card>
  );
}

function RenameDialog({ client, onClose, onDone }: { client: AdminClient; onClose: () => void; onDone: () => void }) {
  const [name, setName] = useState(client.name);
  const save = useMutation({
    mutationFn: () => apiPatch<AdminClient>(`/admin/clients/${encodeURIComponent(client.id)}`, { name }),
    onSuccess: onDone,
  });
  const errors = fieldErrors(save.error);
  return (
    <Modal open onClose={onClose} title={`Rename ${client.name}`}>
      <form
        className="flex flex-col gap-3"
        onSubmit={(e) => {
          e.preventDefault();
          save.mutate();
        }}
      >
        <Field label="Client name" error={errors.name}>
          {(props) => <Input {...props} value={name} maxLength={120} required autoFocus onChange={(e) => setName(e.target.value)} />}
        </Field>
        {save.error && !errors.name ? <Alert variant="destructive">{errorText(save.error)}</Alert> : null}
        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose}>
            Cancel
          </Button>
          <Button type="submit" disabled={save.isPending || !name.trim() || name.trim() === client.name}>
            {save.isPending ? "Saving…" : "Save"}
          </Button>
        </div>
      </form>
    </Modal>
  );
}
