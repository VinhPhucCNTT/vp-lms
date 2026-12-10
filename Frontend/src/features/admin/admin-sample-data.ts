import type { User } from "@/types";
import { admins, instructors, students } from "@/shared/data/users";

type SampleUserStatus = "active" | "suspended" | "pending";
type SampleUser = User & { status: SampleUserStatus; studentId?: string };

// These fixtures are display records for the guarded admin prototype only.
const fixtureUsers: SampleUser[] = [...students, ...instructors, ...admins];
export const sampleUsers = fixtureUsers.map((user) => ({
  ...user,
  email: user.email.replace(/@.+$/, "@university.example"),
}));

export type AuditSeverity = "info" | "warning" | "critical";
export type AuditAction = "login" | "logout" | "create" | "update" | "delete" | "view" | "export";

interface AuditLogEntry {
  id: string;
  timestamp: string;
  userId: string;
  userName: string;
  userRole: string;
  action: AuditAction;
  resource: string;
  resourceId: string;
  details: string;
  ipAddress: string;
  severity: AuditSeverity;
  userAgent: string;
}

export const sampleAuditLogs: AuditLogEntry[] = [
  { id: "log-001", timestamp: "2026-01-17 14:32:15", userId: "ins-001", userName: "Dr. Robert Smith", userRole: "instructor", action: "update", resource: "course", resourceId: "cs-101", details: "Updated course description for CS 101", ipAddress: "192.168.1.45", severity: "info", userAgent: "Chrome/120.0" },
  { id: "log-002", timestamp: "2026-01-17 14:28:33", userId: "stu-001", userName: "Alex Chen", userRole: "student", action: "create", resource: "submission", resourceId: "sub-009", details: "Submitted assignment: Algorithm Analysis Practice", ipAddress: "10.0.0.23", severity: "info", userAgent: "Firefox/121.0" },
  { id: "log-003", timestamp: "2026-01-17 14:25:10", userId: "adm-001", userName: "System Administrator", userRole: "admin", action: "create", resource: "user", resourceId: "stu-009", details: "Created new student account: john.doe@university.example", ipAddress: "192.168.1.1", severity: "info", userAgent: "Chrome/120.0" },
  { id: "log-004", timestamp: "2026-01-17 14:20:45", userId: "ins-002", userName: "Prof. Emily Johnson", userRole: "instructor", action: "create", resource: "announcement", resourceId: "ann-004", details: "Created announcement for CS 201", ipAddress: "192.168.1.67", severity: "info", userAgent: "Safari/17.2" },
  { id: "log-005", timestamp: "2026-01-17 14:15:22", userId: "stu-002", userName: "Sarah Johnson", userRole: "student", action: "view", resource: "submission", resourceId: "sub-002", details: "Viewed submission results for Two Sum problem", ipAddress: "10.0.0.45", severity: "info", userAgent: "Chrome/120.0" },
  { id: "log-006", timestamp: "2026-01-17 14:10:18", userId: "unknown", userName: "Unknown User", userRole: "unknown", action: "login", resource: "auth", resourceId: "attempt-001", details: "Failed login attempt for email: admin@university.example", ipAddress: "203.0.113.42", severity: "warning", userAgent: "curl/7.68.0" },
  { id: "log-007", timestamp: "2026-01-17 14:05:55", userId: "admin-001", userName: "System Administrator", userRole: "admin", action: "delete", resource: "submission", resourceId: "sub-010", details: "Deleted duplicate submission", ipAddress: "192.168.1.1", severity: "warning", userAgent: "Chrome/120.0" },
  { id: "log-008", timestamp: "2026-01-17 14:00:30", userId: "ins-003", userName: "Dr. David Williams", userRole: "instructor", action: "update", resource: "assignment", resourceId: "asg-003", details: "Changed due date for Database Design Project", ipAddress: "192.168.1.89", severity: "info", userAgent: "Firefox/121.0" },
  { id: "log-009", timestamp: "2026-01-17 13:55:12", userId: "unknown", userName: "Unknown User", userRole: "unknown", action: "login", resource: "auth", resourceId: "attempt-002", details: "Multiple failed login attempts detected (5+ attempts)", ipAddress: "198.51.100.23", severity: "critical", userAgent: "python-requests/2.28.0" },
  { id: "log-010", timestamp: "2026-01-17 13:50:00", userId: "system", userName: "System", userRole: "system", action: "create", resource: "backup", resourceId: "backup-2026-01-17", details: "Automated daily backup completed successfully", ipAddress: "127.0.0.1", severity: "info", userAgent: "System/Cron" },
  { id: "log-011", timestamp: "2026-01-17 13:45:25", userId: "stu-003", userName: "Michael Brown", userRole: "student", action: "view", resource: "course", resourceId: "cs-301", details: "Accessed course materials for CS 301", ipAddress: "10.0.0.67", severity: "info", userAgent: "Mobile Safari/17.2" },
  { id: "log-012", timestamp: "2026-01-17 13:40:18", userId: "adm-001", userName: "System Administrator", userRole: "admin", action: "export", resource: "report", resourceId: "report-001", details: "Exported user activity report (CSV)", ipAddress: "192.168.1.1", severity: "info", userAgent: "Chrome/120.0" },
];
