import { notFound } from "next/navigation";

/**
 * Any address under the app that no page matches (a mistyped link such as /p/KEY/bord).
 * Without this the framework answers with its bare 404 page, outside the app shell.
 */
export default function MissingPage() {
  notFound();
}
