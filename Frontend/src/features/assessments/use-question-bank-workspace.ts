import { useEffect, useRef, useState, useSyncExternalStore } from "react";
import { ApiError, getBaseUrl } from "@/lib/api-client";
import { getApiSession, subscribeApiSession } from "@/lib/api-session";

type ReadState<T> =
  | { kind: "loading" }
  | { kind: "ready"; value: T }
  | { kind: "error"; unavailable: boolean };

// A new bank page waits for a write started by a previous page before reading.
const pendingWrites = new Map<string, Promise<unknown>>();

export function useQuestionBankSession() {
  const session = useSyncExternalStore(subscribeApiSession, getApiSession);
  const target = getBaseUrl();
  return session?.user.role === "instructor" ? { id: session.id, key: JSON.stringify([target, session.id]) } : null;
}

export function useQuestionBankWorkspace<T>(
  session: { id: string; key: string }, read: (signal: AbortSignal) => Promise<T>,
) {
  const { id, key } = session;
  const mounted = useRef(false);
  const [state, setState] = useState<ReadState<T>>({ kind: "loading" });
  const [version, setVersion] = useState(0);
  const [saving, setSaving] = useState(false);
  const [needsRead, setNeedsRead] = useState(false);
  const [problem, setProblem] = useState("");
  const [notice, setNotice] = useState("");

  useEffect(() => {
    mounted.current = true;
    return () => { mounted.current = false; };
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const { signal } = controller;
    async function load() {
      await pendingWrites.get(key)?.catch(() => undefined);
      if (signal.aborted || getApiSession()?.id !== id) return;
      try {
        const value = await read(signal);
        if (!signal.aborted && getApiSession()?.id === id) {
          setState({ kind: "ready", value });
          setNeedsRead(false);
        }
      } catch (failure) {
        if (!signal.aborted && getApiSession()?.id === id) {
          setState({ kind: "error", unavailable: failure instanceof ApiError && [403, 404].includes(failure.status) });
        }
      }
    }
    void load();
    return () => controller.abort();
  }, [id, key, read, version]);

  function reload() {
    setState({ kind: "loading" });
    setProblem("");
    setVersion(current => current + 1);
  }

  const canWrite = state.kind === "ready" && !saving && !needsRead;
  async function write<TSaved>(send: () => Promise<TSaved>, onSave: (saved: TSaved) => void, message: string,
    closeUncertain: () => void) {
    if (!canWrite || pendingWrites.has(key) || getApiSession()?.id !== id) return;
    setSaving(true);
    setProblem("");
    setNotice("");
    const pending = Promise.resolve().then(send);
    pendingWrites.set(key, pending);
    const stillCurrent = () => mounted.current && getApiSession()?.id === id;
    try {
      const saved = await pending;
      if (stillCurrent()) {
        onSave(saved);
        setNotice(message);
        reload();
      }
    } catch (failure) {
      if (!stillCurrent()) return;
      if (failure instanceof ApiError && [400, 401, 403, 413, 415].includes(failure.status)) {
        setProblem(failure.status === 413 ? "The request is too large. Reduce the content before saving." : failure.message);
      } else {
        closeUncertain();
        setNeedsRead(true);
        setProblem(failure instanceof ApiError && failure.status === 404
          ? "The selected bank or question is unavailable. Check saved content to continue."
          : "The change could not be confirmed. Check saved content before trying another change.");
      }
    } finally {
      pendingWrites.delete(key);
      if (stillCurrent()) setSaving(false);
    }
  }

  return { state, reload, canWrite, saving, needsRead, problem, notice, write };
}
