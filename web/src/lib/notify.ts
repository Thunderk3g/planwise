/**
 * Toasts (Sonner; the <Toaster /> is mounted in app/providers.tsx). See web/UI.md, "Feedback".
 *
 *   notify.success("Status changed to Done.");
 *   notify.error(error);            // an ApiError, any Error, or a sentence
 *   notify.info("Link copied.");
 *
 * A toast confirms something that just happened and needs no answer. It disappears on its
 * own, so never put the only copy of an error someone must act on in a toast: a failed form
 * shows its error in the form (Field error or <Alert variant="destructive">).
 */
import { toast, type ExternalToast } from "sonner";

import { errorText } from "@/lib/api";

export const notify = {
  /** Something was saved, sent, added or removed. One short sentence ending in a full stop. */
  success(message: string, options?: ExternalToast) {
    return toast.success(message, options);
  },
  /** A background action failed (an inline save, a button outside a form). Stays longer. */
  error(error: unknown, options?: ExternalToast) {
    return toast.error(typeof error === "string" ? error : errorText(error), { duration: 8000, ...options });
  },
  info(message: string, options?: ExternalToast) {
    return toast.info(message, options);
  },
  dismiss(id?: string | number) {
    toast.dismiss(id);
  },
};
