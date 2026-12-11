import { RouteNotFound } from "@/components/route-error";

/** An address that matches nothing, outside the signed-in app. */
export default function NotFound() {
  return (
    <main className="flex min-h-dvh items-center justify-center">
      <RouteNotFound />
    </main>
  );
}
