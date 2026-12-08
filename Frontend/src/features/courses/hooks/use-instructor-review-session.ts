import { useSyncExternalStore } from "react";
import { useAuth } from "@/features/auth/auth-context";
import { getStoredUser, getToken } from "@/lib/api-client";

function subscribe(listener: () => void) {
  window.addEventListener("storage", listener);
  return () => window.removeEventListener("storage", listener);
}

export function useInstructorReviewSession() {
  const { user } = useAuth();
  const token = useSyncExternalStore(subscribe, getToken);
  return user?.role === "instructor" && getStoredUser()?.id === user.id ? token : null;
}
