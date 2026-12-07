import { getBaseUrl } from "@/lib/api-client";
import { isSubmissionId } from "./judge-api";

const receiptChanged = "coding-submission-receipt-change";
const inFlight = new Set<string>();
const fallbackReceipts = new Map<string, string>();

export function receiptScope(userId: string, activityId: string) {
  const apiTarget = new URL(getBaseUrl() || "/", window.location.origin).href.replace(/\/$/, "");
  return `coding-submission:${JSON.stringify([apiTarget, userId, activityId])}`;
}

export function subscribeToReceipts(listener: () => void) {
  window.addEventListener("storage", listener);
  window.addEventListener(receiptChanged, listener);
  return () => {
    window.removeEventListener("storage", listener);
    window.removeEventListener(receiptChanged, listener);
  };
}

function notifyReceipts() {
  window.dispatchEvent(new Event(receiptChanged));
}

export function readReceipt(scope: string) {
  const fallback = fallbackReceipts.get(scope) ?? null;
  try {
    const id: unknown = localStorage.getItem(scope);
    return fallback ?? (isSubmissionId(id) ? id : null);
  } catch {
    return fallback;
  }
}

export function isSubmitting(scope: string) {
  return inFlight.has(scope);
}

export function beginSubmission(scope: string) {
  if (inFlight.has(scope)) return false;
  inFlight.add(scope);
  notifyReceipts();
  return true;
}

export function endSubmission(scope: string) {
  inFlight.delete(scope);
  notifyReceipts();
}

export function rememberReceipt(scope: string, submissionId: string, previousId: string | null) {
  // Another tab may have learned a newer receipt while this POST was in flight.
  if (readReceipt(scope) !== previousId) return;
  try {
    localStorage.setItem(scope, submissionId);
    fallbackReceipts.delete(scope);
  } catch {
    fallbackReceipts.set(scope, submissionId);
  }
  notifyReceipts();
}
