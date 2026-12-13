import type { User } from "@/types";

const ACTIVE_KEY = "lms-auth-session";
const RECORD_PREFIX = `${ACTIVE_KEY}:`;
const CLEANUP_PREFIX = `${ACTIVE_KEY}-cleanup:`;
const CLEANUP_MARKER = "1";
const LEGACY_KEYS = ["lms-token", "lms-user"];
const sessionIdPattern = /^[0-9a-f]{32}$/;
const listeners = new Set<() => void>();

type ApiSession = Readonly<{ id: string; token: string; user: User }>;
let cached: { raw: string; session: ApiSession } | null = null;
const pendingCleanup = new Set<string>();

export const incompleteSignOutMessage =
    "Sign-out is incomplete. This session is blocked in this tab, but the saved sign-in could not be fully cleared.";

function hasReloadMarker(id: string) {
    try {
        return window.sessionStorage.getItem(CLEANUP_PREFIX + id) === CLEANUP_MARKER;
    } catch {
        return false;
    }
}

export function getApiSession(): ApiSession | null {
    try {
        const storage = window.localStorage;
        for (let attempt = 0; attempt < 2; attempt++) {
            const id = storage.getItem(ACTIVE_KEY);
            if (!id || !sessionIdPattern.test(id) || pendingCleanup.has(id) || hasReloadMarker(id)) break;
            const raw = storage.getItem(RECORD_PREFIX + id);
            // Retry if another tab replaced the selector while its former record was being read.
            if (storage.getItem(ACTIVE_KEY) !== id) continue;
            if (!raw || raw === CLEANUP_MARKER) break;
            if (cached?.session.id === id && cached.raw === raw) return cached.session;
            const record = JSON.parse(raw) as Partial<ApiSession> | null;
            if (record?.id === id && typeof record.token === "string" && record.token &&
                typeof record.user?.id === "string" && record.user.id) {
                const session = { id, token: record.token, user: record.user };
                cached = { raw, session };
                return session;
            }
            break;
        }
    } catch {
        // A tab that cannot verify the shared session must discard its cached authentication.
    }
    if (cached) {
        cached = null;
        // A request can discover unavailable storage before a browser event arrives.
        queueMicrotask(notify);
    }
    return null;
}

export const getToken = () => getApiSession()?.token ?? null;
export const getStoredUser = () => getApiSession()?.user ?? null;

function notify() {
    listeners.forEach(listener => listener());
}

function removeStored(key: string) {
    try {
        window.localStorage.removeItem(key);
        return true;
    } catch {
        return false;
    }
}

function collectPendingCleanup() {
    try {
        const storage = window.sessionStorage;
        for (let i = 0; i < storage.length; i++) {
            const key = storage.key(i);
            if (!key?.startsWith(CLEANUP_PREFIX) || storage.getItem(key) !== CLEANUP_MARKER) continue;
            const id = key.slice(CLEANUP_PREFIX.length);
            if (sessionIdPattern.test(id)) pendingCleanup.add(id);
        }
    } catch {
        // Identities already known in this tab remain blocked.
    }
    const shared = getSharedCleanupIdentity();
    if (shared) pendingCleanup.add(shared);
}

function getSharedCleanupIdentity() {
    try {
        const storage = window.localStorage;
        const id = storage.getItem(ACTIVE_KEY);
        return id && sessionIdPattern.test(id) && storage.getItem(RECORD_PREFIX + id) === CLEANUP_MARKER ? id : null;
    } catch {
        return null;
    }
}

export function hasPendingApiSessionCleanup() {
    return pendingCleanup.size > 0 || getSharedCleanupIdentity() !== null;
}

function clearCredentialRecord(id: string) {
    const removed = removeStored(RECORD_PREFIX + id);
    if (removed) pendingCleanup.delete(id);
    else {
        // Where writes still work, replace only the affected credential record with a shared marker.
        try {
            window.localStorage.setItem(RECORD_PREFIX + id, CLEANUP_MARKER);
        } catch {
            // The tab marker and in-memory exclusion still apply where available.
        }
    }
    try {
        const storage = window.sessionStorage;
        if (removed) storage.removeItem(CLEANUP_PREFIX + id);
        else storage.setItem(CLEANUP_PREFIX + id, CLEANUP_MARKER);
    } catch {
        // The in-memory exclusion still applies after failed credential removal.
    }
    return removed;
}

export function retryApiSessionCleanup() {
    collectPendingCleanup();
    for (const id of pendingCleanup) clearCredentialRecord(id);
    notify();
}

function storageChanged(event: StorageEvent) {
    if (event.key === ACTIVE_KEY) {
        const former = event.oldValue;
        // IDs are never reused. This also cleans the superseded record when two tabs sign in together.
        if (former && former !== event.newValue && sessionIdPattern.test(former)) removeStored(RECORD_PREFIX + former);
    }
    if (event.key === null || event.key === ACTIVE_KEY || event.key.startsWith(RECORD_PREFIX)) notify();
}

export function subscribeApiSession(listener: () => void) {
    const first = listeners.size === 0;
    listeners.add(listener);
    if (first) {
        window.addEventListener("storage", storageChanged);
        window.addEventListener("pageshow", retryApiSessionCleanup);
        window.addEventListener("focus", retryApiSessionCleanup);
        retryApiSessionCleanup();
    }
    return () => {
        listeners.delete(listener);
        if (listeners.size === 0) {
            window.removeEventListener("storage", storageChanged);
            window.removeEventListener("pageshow", retryApiSessionCleanup);
            window.removeEventListener("focus", retryApiSessionCleanup);
        }
    };
}

export function startApiSession(token: string, user: User) {
    const storage = window.localStorage;
    const former = storage.getItem(ACTIVE_KEY);
    const id = Array.from(crypto.getRandomValues(new Uint8Array(16)), byte => byte.toString(16).padStart(2, "0")).join("");
    // Stage an entire credential record, then select it with a single storage update.
    storage.setItem(RECORD_PREFIX + id, JSON.stringify({ id, token, user }));
    try {
        storage.setItem(ACTIVE_KEY, id);
    } catch (error) {
        removeStored(RECORD_PREFIX + id);
        throw error;
    }
    if (former && sessionIdPattern.test(former)) removeStored(RECORD_PREFIX + former);
    // Old split credentials lack a session identity. Require sign-in once rather than adopting them.
    LEGACY_KEYS.forEach(removeStored);
    notify();
}

export function endApiSession(id: string) {
    if (!sessionIdPattern.test(id)) return false;
    pendingCleanup.add(id);
    const removed = clearCredentialRecord(id);
    notify();
    return removed;
}
