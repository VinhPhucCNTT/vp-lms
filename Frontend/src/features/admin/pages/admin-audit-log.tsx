import * as React from "react";
import { SearchIcon, ShieldCheckIcon, AlertTriangleIcon, InfoIcon } from "lucide-react";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Avatar, AvatarFallback } from "@/components/ui/avatar";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { PageHeader } from "@/shared/components/page-header";
import { cn } from "@/lib/utils";

import { sampleAuditLogs, type AuditAction, type AuditSeverity } from "../admin-sample-data";

const severityColors: Record<AuditSeverity, string> = {
  info: "bg-info/20 text-info",
  warning: "bg-warning/20 text-warning-foreground",
  critical: "bg-destructive/20 text-destructive",
};

const actionColors: Record<AuditAction, string> = {
  login: "bg-muted text-muted-foreground",
  logout: "bg-muted text-muted-foreground",
  create: "bg-success/20 text-success",
  update: "bg-info/20 text-info",
  delete: "bg-destructive/20 text-destructive",
  view: "bg-secondary text-secondary-foreground",
  export: "bg-warning/20 text-warning-foreground",
};

export function AdminAuditLog() {
  const [search, setSearch] = React.useState("");
  const [actionFilter, setActionFilter] = React.useState("all");
  const [severityFilter, setSeverityFilter] = React.useState("all");

  const filteredLogs = sampleAuditLogs.filter((log) => {
    const matchesSearch = log.userName.toLowerCase().includes(search.toLowerCase()) || log.resource.toLowerCase().includes(search.toLowerCase()) || log.details.toLowerCase().includes(search.toLowerCase());
    const matchesAction = actionFilter === "all" || log.action === actionFilter;
    const matchesSeverity = severityFilter === "all" || log.severity === severityFilter;
    return matchesSearch && matchesAction && matchesSeverity;
  });

  const stats = {
    total: sampleAuditLogs.length,
    info: sampleAuditLogs.filter((l) => l.severity === "info").length,
    warning: sampleAuditLogs.filter((l) => l.severity === "warning").length,
    critical: sampleAuditLogs.filter((l) => l.severity === "critical").length,
  };

  return (
    <div className="space-y-6">
      <PageHeader title="Audit Log" description="Browse and filter sample activity events." breadcrumbs={[{ label: "Dashboard", href: "/admin" }, { label: "Audit Log" }]} actions={<Badge variant="outline">Interface prototype · Sample data</Badge>} />

      <div className="grid gap-4 md:grid-cols-4">
        <Card>
          <CardHeader className="pb-2"><CardTitle className="text-sm font-medium flex items-center gap-2"><InfoIcon className="size-4" />Total Events</CardTitle></CardHeader>
          <CardContent><p className="text-2xl font-bold">{stats.total}</p></CardContent>
        </Card>
        <Card>
          <CardHeader className="pb-2"><CardTitle className="text-sm font-medium">Info</CardTitle></CardHeader>
          <CardContent><p className="text-2xl font-bold">{stats.info}</p></CardContent>
        </Card>
        <Card>
          <CardHeader className="pb-2"><CardTitle className="text-sm font-medium flex items-center gap-2"><AlertTriangleIcon className="size-4 text-warning" />Warnings</CardTitle></CardHeader>
          <CardContent><p className="text-2xl font-bold">{stats.warning}</p></CardContent>
        </Card>
        <Card>
          <CardHeader className="pb-2"><CardTitle className="text-sm font-medium flex items-center gap-2"><ShieldCheckIcon className="size-4 text-destructive" />Critical</CardTitle></CardHeader>
          <CardContent><p className="text-2xl font-bold">{stats.critical}</p></CardContent>
        </Card>
      </div>

      <div className="flex items-center gap-4">
        <div className="relative flex-1 max-w-md">
          <SearchIcon className="absolute left-3 top-1/2 -translate-y-1/2 size-4 text-muted-foreground" />
          <Input aria-label="Search sample audit events" placeholder="Search logs..." value={search} onChange={(e) => setSearch(e.target.value)} className="pl-9" />
        </div>
        <Select value={actionFilter} onValueChange={setActionFilter}>
          <SelectTrigger className="w-40" aria-label="Audit action"><SelectValue placeholder="Action" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Actions</SelectItem>
            <SelectItem value="login">Login</SelectItem>
            <SelectItem value="logout">Logout</SelectItem>
            <SelectItem value="create">Create</SelectItem>
            <SelectItem value="update">Update</SelectItem>
            <SelectItem value="delete">Delete</SelectItem>
            <SelectItem value="view">View</SelectItem>
            <SelectItem value="export">Export</SelectItem>
          </SelectContent>
        </Select>
        <Select value={severityFilter} onValueChange={setSeverityFilter}>
          <SelectTrigger className="w-40" aria-label="Audit severity"><SelectValue placeholder="Severity" /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All Severities</SelectItem>
            <SelectItem value="info">Info</SelectItem>
            <SelectItem value="warning">Warning</SelectItem>
            <SelectItem value="critical">Critical</SelectItem>
          </SelectContent>
        </Select>
      </div>

      <Card>
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead className="w-32">Timestamp</TableHead>
              <TableHead>User</TableHead>
              <TableHead>Action</TableHead>
              <TableHead>Resource</TableHead>
              <TableHead>Details</TableHead>
              <TableHead>IP Address</TableHead>
              <TableHead>Severity</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {filteredLogs.map((log) => (
              <TableRow key={log.id} className={cn(log.severity === "critical" && "bg-destructive/5", log.severity === "warning" && "bg-warning/5")}>
                <TableCell className="font-mono text-xs text-muted-foreground">{log.timestamp}</TableCell>
                <TableCell>
                  <div className="flex items-center gap-2">
                    <Avatar size="sm"><AvatarFallback>{log.userName.split(" ").map((n) => n[0]).join("").slice(0, 2)}</AvatarFallback></Avatar>
                    <div>
                      <p className="font-medium text-sm">{log.userName}</p>
                      <p className="text-xs text-muted-foreground capitalize">{log.userRole}</p>
                    </div>
                  </div>
                </TableCell>
                <TableCell><Badge variant="outline" className={cn(actionColors[log.action], "capitalize")}>{log.action}</Badge></TableCell>
                <TableCell>
                  <div>
                    <p className="text-sm font-medium capitalize">{log.resource}</p>
                    <p className="text-xs text-muted-foreground">{log.resourceId}</p>
                  </div>
                </TableCell>
                <TableCell className="max-w-xs"><p className="text-sm truncate">{log.details}</p></TableCell>
                <TableCell className="font-mono text-xs">{log.ipAddress}</TableCell>
                <TableCell><Badge className={cn(severityColors[log.severity], "capitalize")}>{log.severity}</Badge></TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </Card>
    </div>
  );
}
