import * as React from "react";
import { SearchIcon } from "lucide-react";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import { PageHeader } from "@/shared/components/page-header";
import { EmptyState, ErrorState, LoadingState } from "@/shared/components/api-states";
import { cn } from "@/lib/utils";
import { getStoredUser, getToken } from "@/lib/api-client";
import { useApi } from "@/lib/use-api";
import { CreateAccountDialog } from "../components/create-account-dialog";
import { useAuth } from "@/features/auth/auth-context";
import { adminUserApi, type DirectoryRole, type UserDirectoryQuery } from "../admin-api";

const roleColors: Record<DirectoryRole, string> = {
  Student: "bg-info text-info-foreground",
  Instructor: "bg-success text-success-foreground",
  Admin: "bg-primary text-primary-foreground",
};

type StatusFilter = "all" | "active" | "inactive";

function subscribeToSession(listener: () => void) {
  window.addEventListener("storage", listener);
  return () => window.removeEventListener("storage", listener);
}

export function UserManagement() {
  const { user, logout } = useAuth();
  const token = React.useSyncExternalStore(subscribeToSession, getToken);
  const storedUser = getStoredUser();
  if (!token || user?.role !== "admin" || storedUser?.role !== "admin" || storedUser.id !== user.id) {
    return <SessionUnavailable onSignIn={logout} />;
  }
  return <UserDirectory key={token} token={token} />;
}

function SessionUnavailable({ onSignIn }: { onSignIn: () => void }) {
  return <div className="space-y-3">
    <p>Sign in as an administrator to view the directory.</p>
    <Button onClick={onSignIn}>Sign in</Button>
  </div>;
}

function UserDirectory({ token }: { token: string }) {
  const [saved, setSaved] = React.useState<{
    firstName: string; lastName: string; email: string; role: number;
  } | null>(null);
  const [search, setSearch] = React.useState("");
  const [debouncedSearch, setDebouncedSearch] = React.useState("");
  const [roleFilter, setRoleFilter] = React.useState<"all" | DirectoryRole>("all");
  const [statusFilter, setStatusFilter] = React.useState<StatusFilter>("all");
  const [page, setPage] = React.useState(1);
  const [revision, setRevision] = React.useState(0);
  const term = search.trim();
  React.useEffect(() => {
    const timer = window.setTimeout(() => setDebouncedSearch(term), 300);
    return () => window.clearTimeout(timer);
  }, [term]);

  const query: UserDirectoryQuery = {
    pageNumber: page,
    search: debouncedSearch,
    role: roleFilter === "all" ? undefined : roleFilter,
    isActive: statusFilter === "all" ? undefined : statusFilter === "active",
  };

  return (
    <div className="space-y-6">
      <PageHeader title="User Management"
        breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: "Users" }]}
        actions={<CreateAccountDialog onCreated={(account) => {
          setSaved(account);
          setRevision((value) => value + 1);
        }} onOpen={() => setSaved(null)} />} />

      {saved && <Card className="gap-1 p-4" role="status">
        <p className="font-medium">Account created</p>
        <p>{saved.firstName} {saved.lastName} · {saved.email} · {saved.role === 0 ? "Student" : "Instructor"}</p>
      </Card>}

      <div className="flex flex-wrap items-center gap-4">
        <div className="relative flex-1 max-w-md">
          <SearchIcon className="absolute left-3 top-1/2 -translate-y-1/2 size-4 text-muted-foreground" />
          <Input aria-label="Search users by name or email" placeholder="Search users..." maxLength={255}
            value={search} onChange={(event) => { setSearch(event.target.value); setPage(1); }} className="pl-9" />
        </div>
        <Select value={roleFilter} onValueChange={(value) => { setRoleFilter(value as "all" | DirectoryRole); setPage(1); }}>
          <SelectTrigger className="w-32" aria-label="User role"><SelectValue placeholder="Role" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Roles</SelectItem>
            <SelectItem value="Student">Students</SelectItem>
            <SelectItem value="Instructor">Instructors</SelectItem>
            <SelectItem value="Admin">Admins</SelectItem>
          </SelectContent>
        </Select>
        <Select value={statusFilter} onValueChange={(value) => { setStatusFilter(value as StatusFilter); setPage(1); }}>
          <SelectTrigger className="w-32" aria-label="User status"><SelectValue placeholder="Status" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Statuses</SelectItem>
            <SelectItem value="active">Active</SelectItem>
            <SelectItem value="inactive">Inactive</SelectItem>
          </SelectContent>
        </Select>
      </div>

      {term !== debouncedSearch ? <LoadingState label="Loading users…" /> :
        <DirectoryResults key={JSON.stringify([query, revision])} token={token} query={query} onPageChange={setPage} />}
    </div>
  );
}

function DirectoryResults({ token, query, onPageChange }: {
  token: string;
  query: UserDirectoryQuery;
  onPageChange: (page: number) => void;
}) {
  const { logout } = useAuth();
  const { data, loading, error, reload } = useApi((signal) => adminUserApi.getDirectory(query, signal));
  if (getToken() !== token) {
    return <SessionUnavailable onSignIn={() => { if (!getToken()) logout(); }} />;
  }
  if (loading) return <LoadingState label="Loading users…" />;
  if (error) return <ErrorState message={`Could not load the user directory. ${error}`} onRetry={reload} />;
  if (!data) return null;

  const { pageNumber, pageSize, maxCount } = data;
  const lastPage = Math.max(1, Math.ceil(maxCount / pageSize));
  const filtered = Boolean(query.search || query.role || query.isActive !== undefined);

  return (
    <div className="space-y-4">
      <p className="text-sm text-muted-foreground" role="status">{maxCount} {maxCount === 1 ? "account" : "accounts"}</p>
      {data.data.length === 0 ? (
        <EmptyState message={maxCount > 0 ? "There are no accounts on this page." :
          filtered ? "No accounts match your search and filters." : "There are no accounts in the directory."} />
      ) : (
        <Card>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>User</TableHead>
                <TableHead>Email</TableHead>
                <TableHead>Role</TableHead>
                <TableHead>Status</TableHead>
                <TableHead>Created</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {data.data.map((user) => (
                <TableRow key={user.id}>
                  <TableCell>
                    <div className="flex items-center gap-3">
                      <Avatar size="sm"><AvatarFallback>{user.firstName[0]}{user.lastName[0]}</AvatarFallback></Avatar>
                      <div>
                        <p className="font-medium">{user.firstName} {user.lastName}</p>
                      </div>
                    </div>
                  </TableCell>
                  <TableCell className="text-muted-foreground">{user.email}</TableCell>
                  <TableCell><Badge className={cn(roleColors[user.role])}>{user.role}</Badge></TableCell>
                  <TableCell><Badge variant="outline" className={user.isActive ? "bg-success/20 text-success" : undefined}>
                    {user.isActive ? "Active" : "Inactive"}
                  </Badge></TableCell>
                  <TableCell className="text-muted-foreground">
                    <time dateTime={user.createdAt}>{new Date(user.createdAt).toLocaleDateString()}</time>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
      )}
      {(lastPage > 1 || pageNumber > 1) && (
        <div className="flex items-center justify-center gap-3">
          <Button size="sm" variant="outline" disabled={pageNumber <= 1}
            onClick={() => onPageChange(Math.min(lastPage, pageNumber - 1))}>Previous</Button>
          <span className="text-sm">{pageNumber <= lastPage ? `Page ${pageNumber} of ${lastPage}` : `Page ${pageNumber}`}</span>
          <Button size="sm" variant="outline" disabled={pageNumber >= lastPage}
            onClick={() => onPageChange(pageNumber + 1)}>Next</Button>
        </div>
      )}
    </div>
  );
}
