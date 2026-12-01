import { SystemStatus } from "./system-status";

export default function HomePage() {
  return (
    <main className="mx-auto flex max-w-2xl flex-col gap-6 px-4 py-12">
      <header className="flex flex-col gap-2">
        <h1 className="text-3xl font-bold">TaskHub</h1>
        <p className="text-muted-foreground">
          Your team&apos;s work tracker. Signing in arrives in the next update.
        </p>
      </header>
      <SystemStatus />
    </main>
  );
}
