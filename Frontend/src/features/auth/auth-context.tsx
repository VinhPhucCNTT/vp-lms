import * as React from "react";
import type { User, UserRole } from "@/types";
import {
    api,
    type LoginRequest,
    type AuthResponse,
    mapAuthUser,
    ApiError,
} from "@/lib/api-client";
import {
    endApiSession, getApiSession, hasPendingApiSessionCleanup, incompleteSignOutMessage,
    retryApiSessionCleanup, startApiSession, subscribeApiSession,
} from "@/lib/api-session";
import { Alert, AlertDescription } from "@/components/ui/alert";
import { Button } from "@/components/ui/button";

type AuthContextType = {
    user: User | null;
    isAuthenticated: boolean;
    login: (email: string, password: string, _role: UserRole) => Promise<boolean>;
    logout: () => void;
    // switchRole: (role: UserRole) => void;
    loginError: string | null;
};

const AuthContext = React.createContext<AuthContextType | undefined>(undefined);

function AuthProvider({ children }: { children: React.ReactNode }) {
    const session = React.useSyncExternalStore(subscribeApiSession, getApiSession);
    const cleanupPending = React.useSyncExternalStore(subscribeApiSession, hasPendingApiSessionCleanup);
    const user = session?.user ?? null;
    const [loginError, setLoginError] = React.useState<string | null>(null);

    const login = React.useCallback(async (email: string, password: string, _role: UserRole): Promise<boolean> => {
        setLoginError(null);
        try {
            const payload: LoginRequest = { email, password };
            const res = await api.post<AuthResponse>("/api/auth/login", payload, { skipAuth: true });
            startApiSession(res.token, mapAuthUser(res));
            return true;
        } catch (err: unknown) {
            const body = err instanceof ApiError ? err.body : undefined;
            const code = body && typeof body === "object" && "code" in body ? body.code : undefined;
            let message = "Unable to sign in right now. Please try again.";
            if (err instanceof ApiError && err.status === 0) {
                message = "Unable to reach the server. Please check your connection and try again.";
            } else if (err instanceof ApiError && err.status === 400) {
                if (code === "auth.invalid_credentials") {
                    message = "Invalid email or password.";
                } else if (code === "auth.required_fields") {
                    message = "Email and password are required.";
                } else {
                    message = "The sign-in request could not be validated. Check your email and password and try again.";
                }
            }
            setLoginError(message);
            return false;
        }
    }, []);

    const logout = React.useCallback(() => {
        if (session) endApiSession(session.id);
    }, [session]);

    // // switchRole is kept for API compatibility but is a no-op in real auth
    // const switchRole = React.useCallback((_role: UserRole) => {
    //   // no-op: role is determined by the backend
    // }, []);

    return (
        <AuthContext.Provider value={{ user, isAuthenticated: !!user, login, logout, loginError }}>
            {cleanupPending && (
                <Alert variant="destructive">
                    <AlertDescription>
                        {incompleteSignOutMessage}
                        <Button type="button" variant="outline" onClick={retryApiSessionCleanup}>Retry sign-out</Button>
                    </AlertDescription>
                </Alert>
            )}
            <React.Fragment key={session?.id}>{children}</React.Fragment>
        </AuthContext.Provider>
    );
}

function useAuth() {
    const context = React.useContext(AuthContext);
    if (context === undefined) throw new Error("useAuth must be used within an AuthProvider");
    return context;
}

export { AuthProvider, useAuth };
