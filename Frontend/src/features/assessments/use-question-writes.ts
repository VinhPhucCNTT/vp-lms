import * as React from "react";
import { ApiError } from "@/lib/api-client";

type Phase = "queued" | "saving" | "failed" | "conflict" | "review" | "saved";

interface QuestionWrite<Value, Saved> {
  draft: Value;
  saved: Saved;
  phase: Phase;
  message?: string;
}

export function attemptErrorCode(error: unknown) {
  return error instanceof ApiError && typeof error.body === "object" && error.body && "code" in error.body
    ? error.body.code : null;
}

interface Options<Value, Saved> {
  send: (id: string, draft: Value, saved: Saved) => Promise<Saved>;
  valueOf: (saved: Saved) => Value;
  canSend: () => boolean;
  onClosed: () => void;
}

// One request at a time per channel. Drafts and acknowledgements are tracked per question.
export function useQuestionWrites<Value, Saved>({ send, valueOf, canSend, onClosed }: Options<Value, Saved>) {
  const entries = React.useRef<Record<string, QuestionWrite<Value, Saved>>>({});
  const [states, setStates] = React.useState(entries.current);
  const ready = React.useRef(new Set<string>());
  const timers = React.useRef(new Map<string, ReturnType<typeof setTimeout>>());
  const running = React.useRef<Promise<void> | null>(null);
  const mounted = React.useRef(false);

  React.useEffect(() => {
    const pendingTimers = timers.current;
    mounted.current = true;
    return () => {
      mounted.current = false;
      pendingTimers.forEach(clearTimeout);
      pendingTimers.clear();
    };
  }, []);

  function update(id: string, entry: QuestionWrite<Value, Saved>) {
    entries.current = { ...entries.current, [id]: entry };
    setStates(entries.current);
  }

  function cancelTimer(id: string) {
    const timer = timers.current.get(id);
    if (timer !== undefined) clearTimeout(timer);
    timers.current.delete(id);
  }

  function drain(): Promise<void> {
    if (running.current) return running.current;
    if (!ready.current.size) return Promise.resolve();
    running.current = Promise.resolve().then(async () => {
      try {
        while (mounted.current && ready.current.size && canSend()) {
          const id = ready.current.values().next().value!;
          ready.current.delete(id);
          const sent = entries.current[id];
          if (sent.phase !== "queued") continue;

          update(id, { ...sent, phase: "saving" });
          try {
            const saved = await send(id, sent.draft, sent.saved);
            if (!mounted.current) return;
            const current = entries.current[id];
            if (current.draft === sent.draft) {
              cancelTimer(id);
              ready.current.delete(id);
              update(id, { saved, draft: valueOf(saved), phase: "saved" });
            } else {
              update(id, { ...current, saved, phase: "queued" });
            }
          } catch (error) {
            if (!mounted.current) return;
            cancelTimer(id);
            ready.current.delete(id);
            const code = attemptErrorCode(error);
            update(id, {
              ...entries.current[id],
              phase: code === "answer.conflict" ? "conflict" : "failed",
              message: error instanceof Error ? error.message : "Unable to save the change.",
            });
            if (code === "attempt.expired" || code === "attempt.not_active") onClosed();
          }
        }
      } finally {
        running.current = null;
      }
    });
    return running.current;
  }

  function flush(id?: string) {
    for (const questionId of id === undefined ? Object.keys(entries.current) : [id]) {
      if (entries.current[questionId]?.phase !== "queued") continue;
      cancelTimer(questionId);
      ready.current.add(questionId);
    }
    return drain();
  }

  function edit(id: string, draft: Value, initial: Saved, debounceMs = 0) {
    const current = entries.current[id] ?? { saved: initial, draft: valueOf(initial), phase: "saved" };
    if (draft === current.draft) return;
    if (current.phase === "failed" || current.phase === "conflict" || current.phase === "review") {
      update(id, { ...current, draft });
      return;
    }

    update(id, { ...current, draft, phase: "queued" });
    cancelTimer(id);
    if (debounceMs > 0) {
      ready.current.delete(id);
      timers.current.set(id, setTimeout(() => void flush(id), debounceMs));
    } else {
      void flush(id);
    }
  }

  function retry(id: string) {
    const current = entries.current[id];
    if (current?.phase !== "failed" && current?.phase !== "review") return;
    update(id, { ...current, phase: "queued", message: undefined });
    void flush(id);
  }

  function review(id: string, saved: Saved) {
    update(id, { ...entries.current[id], saved, phase: "review", message: undefined });
  }

  function useSaved(id: string) {
    const current = entries.current[id];
    update(id, { saved: current.saved, draft: valueOf(current.saved), phase: "saved" });
  }

  function hasUnresolved() {
    return Object.values(entries.current).some((entry) => entry.phase !== "saved");
  }

  return { states, edit, flush, retry, review, useSaved, hasUnresolved };
}
