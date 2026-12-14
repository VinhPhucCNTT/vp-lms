import type { User, UserRole } from "@/types";
import { endApiSession, getApiSession, incompleteSignOutMessage } from "./api-session";

export { getStoredUser, getToken } from "./api-session";
const ANTIFORGERY_HEADER = "X-CSRF-TOKEN";

export function getBaseUrl(): string {
    return import.meta.env.VITE_API_BASE_URL ?? "http://localhost:5039";
}

export class ApiError extends Error {
    constructor(
        public status: number,
        public message: string,
        public body?: unknown,
    ) {
        super(message);
        this.name = "ApiError";
    }
}

type RequestOptions = {
    method?: string;
    body?: unknown;
    headers?: Record<string, string>;
    signal?: AbortSignal;
    skipAuth?: boolean;
    expectedSessionId?: string;
    expireSessionOnAntiforgery401?: boolean;
};

function expiredSession(sessionId?: string) {
    const current = getApiSession();
    // If storage cannot be read, cleanup still targets only the initiating record.
    if (sessionId && (!current || current.id === sessionId) && !endApiSession(sessionId))
        return new ApiError(401, incompleteSignOutMessage);
    return new ApiError(401, "Your session has expired. Please sign in again.");
}

async function getAntiforgeryToken(token: string, signal?: AbortSignal, onUnauthorized?: () => ApiError): Promise<string> {
    const response = await fetch(`${getBaseUrl()}/api/antiforgery/token`, {
        credentials: "include",
        headers: { Authorization: `Bearer ${token}` },
        signal,
    });

    if (response.status === 401) {
        throw onUnauthorized?.() ?? new ApiError(401, "Your session has expired. Please sign in again.");
    }
    if (!response.ok) {
        throw new ApiError(response.status, "Unable to obtain an anti-forgery token.");
    }

    const payload: unknown = await response.json();
    if (!payload || typeof payload !== "object" || !("token" in payload) || typeof payload.token !== "string") {
        throw new ApiError(response.status, "The anti-forgery token response was invalid.");
    }

    return payload.token;
}

async function requestResponse(path: string, opts: RequestOptions = {}): Promise<Response> {
    const { method = "GET", body, headers = {}, signal, skipAuth = false } = opts;

    const url = `${getBaseUrl()}${path}`;
    const requestSession = skipAuth ? null : getApiSession();
    if (opts.expectedSessionId && requestSession?.id !== opts.expectedSessionId)
        throw new ApiError(401, "Your sign-in changed before the request was sent.");
    const requestToken = requestSession?.token;
    const isFormData = typeof FormData !== "undefined" && body instanceof FormData;
    const finalHeaders: Record<string, string> = { ...headers };

    if (!isFormData)
        finalHeaders["Content-Type"] = "application/json";

    if (requestToken) finalHeaders["Authorization"] = `Bearer ${requestToken}`;

    if (requestSession && ["POST", "PUT", "PATCH", "DELETE"].includes(method.toUpperCase())) {
        // Only callers that handle the same-tab session transition opt into clearing credentials here.
        const onUnauthorized = opts.expireSessionOnAntiforgery401 ? () => expiredSession(requestSession.id) : undefined;
        finalHeaders[ANTIFORGERY_HEADER] = await getAntiforgeryToken(requestSession.token, signal, onUnauthorized);
        signal?.throwIfAborted();
        if (getApiSession()?.id !== requestSession.id)
            throw new ApiError(401, "Your sign-in changed before the request was sent.");
    }

    let res: Response;
    try {
        res = await fetch(url, {
            method,
            headers: finalHeaders,
            credentials: "include",
            body: body !== undefined
                ? isFormData
                    ? body as FormData
                    : JSON.stringify(body)
                : undefined,
            signal,
        });
    } catch {
        throw new ApiError(0, "Unable to reach the server. Please check your connection and try again.");
    }

    if (res.status === 401) throw expiredSession(requestSession?.id);

    if (res.status === 403) {
        throw new ApiError(403, "You do not have permission to perform this action.");
    }

    if (res.status === 404) {
        throw new ApiError(404, "The requested resource was not found.");
    }

    if (!res.ok) {
        let errorBody: unknown;
        let message = `Request failed with status ${res.status}`;
        try {
            errorBody = await res.json();
            if (errorBody && typeof errorBody === "object" && "message" in errorBody) {
                message = String((errorBody as Record<string, unknown>).message);
            } else if (typeof errorBody === "string") {
                message = errorBody;
            }
        } catch {
            // response has no JSON body
        }
        throw new ApiError(res.status, message, errorBody);
    }

    return res;
}

async function request<T>(path: string, opts: RequestOptions): Promise<T> {
    const res = await requestResponse(path, opts);
    if (res.status === 204) {
        return undefined as T;
    }

    const text = await res.text();
    if (!text) {
        return undefined as T;
    }
    try {
        return JSON.parse(text) as T;
    } catch {
        return text as unknown as T;
    }
}

export const api = {
    get: <T>(path: string, opts?: Omit<RequestOptions, "method" | "body">) =>
        request<T>(path, { ...opts, method: "GET" }),

    getBlob: async (path: string, opts?: Pick<RequestOptions, "signal" | "expectedSessionId">) =>
        (await requestResponse(path, opts)).blob(),

    post: <T>(path: string, body?: unknown, opts?: Omit<RequestOptions, "method" | "body">) =>
        request<T>(path, { ...opts, method: "POST", body }),

    put: <T>(path: string, body?: unknown, opts?: Omit<RequestOptions, "method" | "body">) =>
        request<T>(path, { ...opts, method: "PUT", body }),

    patch: <T>(path: string, body?: unknown, opts?: Omit<RequestOptions, "method" | "body">) =>
        request<T>(path, { ...opts, method: "PATCH", body }),

    delete: <T>(path: string, opts?: Omit<RequestOptions, "method" | "body">) =>
        request<T>(path, { ...opts, method: "DELETE" }),
};

// Auth DTOs

export interface LoginRequest {
    email: string;
    password: string;
}

export interface AuthResponse {
    token: string;
    email: string;
    firstName: string;
    lastName: string;
    avatarFileId?: string;
    isActive: boolean;
    role: number | string;
}

function decodeToken(token: string): Record<string, unknown> {
    try {
        // Non TS source type enforcement
        if (typeof token !== "string") return {};

        const parts = token.split(".");
        if (parts.length !== 3) return {};

        const encoded = parts[1];
        if (!encoded) return {};

        // Base64URL -> Base64
        const base64 = encoded
            .replace(/-/g, "+")
            .replace(/_/g, "/");

        // Pad to a multiple of 4 (pad count is 0..3)
        const pad = (4 - (base64.length % 4)) % 4;
        const padded = base64 + "=".repeat(pad);

        // Decode to bytes, then UTF-8 decode (handles non-ASCII correctly)
        const binary = atob(padded);
        const bytes = Uint8Array.from(binary, (c) => c.charCodeAt(0));
        const json = new TextDecoder("utf-8", { fatal: true }).decode(bytes);

        const parsed: unknown = JSON.parse(json);
        if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed)) {
            return {};
        }

        return parsed as Record<string, unknown>;
    } catch {
        return {};
    }
}

export function mapAuthUser(response: AuthResponse): User {
    const claims = decodeToken(response.token);

    const rawRole = response.role;
    const role: UserRole = typeof rawRole === "number"
        ? (["student", "instructor", "admin"][rawRole] as UserRole) ?? "student"
        : rawRole.toLowerCase() as UserRole;

    return {
        id: String(claims.sub ?? response.email),
        email: response.email,
        firstName: response.firstName,
        lastName: response.lastName,
        avatarFileId: response.avatarFileId,
        isActive: response.isActive,
        role,
        createdAt: new Date().toISOString(),
        updatedAt: new Date().toISOString(),
    };
}
