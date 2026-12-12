import * as React from "react";
import { SearchIcon } from "lucide-react";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import { Card } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import { PageHeader } from "@/shared/components/page-header";
import { EmptyState } from "@/shared/components/api-states";
import type { UserRole } from "@/types";
import { sampleUsers } from "../admin-sample-data";
import { cn } from "@/lib/utils";
import { CreateAccountDialog } from "../components/create-account-dialog";
import { useAuth } from "@/features/auth/auth-context";

const roleColors: Record<UserRole, string> = {
  student: "bg-info text-info-foreground",
  instructor: "bg-success text-success-foreground",
  admin: "bg-primary text-primary-foreground",
};

const statusColors: Record<(typeof sampleUsers)[number]["status"], string> = {
  active: "bg-success/20 text-success",
  suspended: "bg-destructive/20 text-destructive",
  pending: "bg-warning/20 text-warning-foreground",
};

export function UserManagement() {
  const { user } = useAuth();
  const [saved, setSaved] = React.useState<{
    firstName: string; lastName: string; email: string; role: number;
  } | null>(null);
  React.useLayoutEffect(() => setSaved(null), [user]);
  const [search, setSearch] = React.useState("");
  const [roleFilter, setRoleFilter] = React.useState<string>("all");
  const [statusFilter, setStatusFilter] = React.useState<string>("all");
  const query = search.trim().toLowerCase();
  const filteredUsers = sampleUsers.filter((user) =>
    (roleFilter === "all" || user.role === roleFilter) &&
    (statusFilter === "all" || user.status === statusFilter) &&
    (`${user.firstName} ${user.lastName} ${user.email}`.toLowerCase().includes(query))
  );

  return (
    <div className="space-y-6">
      <PageHeader title="User Management"
        breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: "Users" }]}
        actions={<CreateAccountDialog onCreated={setSaved} onOpen={() => setSaved(null)} />} />

      {saved && <Card className="gap-1 p-4" role="status">
        <p className="font-medium">Account created</p>
        <p>{saved.firstName} {saved.lastName} · {saved.email} · {saved.role === 0 ? "Student" : "Instructor"}</p>
      </Card>}

      <Badge variant="outline">Directory prototype · Sample data</Badge>

      <div className="flex flex-wrap items-center gap-4">
        <div className="relative flex-1 max-w-md">
          <SearchIcon className="absolute left-3 top-1/2 -translate-y-1/2 size-4 text-muted-foreground" />
          <Input aria-label="Search sample users" placeholder="Search users..." value={search} onChange={(e) => setSearch(e.target.value)} className="pl-9" />
        </div>
        <Select value={roleFilter} onValueChange={setRoleFilter}>
          <SelectTrigger className="w-32" aria-label="User role"><SelectValue placeholder="Role" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Roles</SelectItem>
            <SelectItem value="student">Students</SelectItem>
            <SelectItem value="instructor">Instructors</SelectItem>
            <SelectItem value="admin">Admins</SelectItem>
          </SelectContent>
        </Select>
        <Select value={statusFilter} onValueChange={setStatusFilter}>
          <SelectTrigger className="w-32" aria-label="User status"><SelectValue placeholder="Status" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Status</SelectItem>
            <SelectItem value="active">Active</SelectItem>
            <SelectItem value="suspended">Suspended</SelectItem>
            <SelectItem value="pending">Pending</SelectItem>
          </SelectContent>
        </Select>
      </div>

      {filteredUsers.length === 0 ? (
        <EmptyState message="No sample users match your filters." />
      ) : (
        <Card>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>User</TableHead>
                <TableHead>Email</TableHead>
                <TableHead>Role</TableHead>
                <TableHead>Status</TableHead>
                <TableHead>Joined</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {filteredUsers.map((user) => (
                <TableRow key={user.id}>
                  <TableCell>
                    <div className="flex items-center gap-3">
                      <Avatar size="sm"><AvatarFallback>{user.firstName[0]}{user.lastName[0]}</AvatarFallback></Avatar>
                      <div>
                        <p className="font-medium">{user.firstName} {user.lastName}</p>
                        {user.role === "student" && user.studentId && <p className="text-xs text-muted-foreground">{user.studentId}</p>}
                      </div>
                    </div>
                  </TableCell>
                  <TableCell className="text-muted-foreground">{user.email}</TableCell>
                  <TableCell><Badge className={cn(roleColors[user.role])}>{user.role}</Badge></TableCell>
                  <TableCell><Badge variant="outline" className={cn(statusColors[user.status])}>{user.status}</Badge></TableCell>
                  <TableCell className="text-muted-foreground">{user.createdAt}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
      )}
    </div>
  );
}
