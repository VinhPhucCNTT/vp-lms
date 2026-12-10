import { useState } from "react";
import { SearchIcon } from "lucide-react";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import { Card } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { PageHeader } from "@/shared/components/page-header";
import { EmptyState } from "@/shared/components/api-states";
import { problems } from "@/shared/data/problems";

const difficultyVariants = { easy: "success", medium: "warning", hard: "destructive" } as const;

// This read-only instructor catalog uses local fixtures. Student judging uses its own API-backed routes.
export function InstructorCodingProblems() {
  const [search, setSearch] = useState("");
  const [difficulty, setDifficulty] = useState("all");
  const query = search.trim().toLowerCase();
  const filteredProblems = problems.filter((problem) =>
    (difficulty === "all" || problem.difficulty === difficulty) &&
    (problem.title.toLowerCase().includes(query) || problem.tags.some((tag) => tag.toLowerCase().includes(query)))
  );

  return (
    <div className="space-y-6">
      <PageHeader
        title="Coding Problems"
        description="Browse a read-only catalog of sample problems."
        breadcrumbs={[{ label: "Dashboard", href: "/instructor" }, { label: "Coding Problems" }]}
        actions={<Badge variant="outline">Interface prototype · Sample data</Badge>}
      />
      <div className="flex flex-wrap items-center gap-3">
        <div className="relative min-w-48 max-w-md flex-1">
          <SearchIcon className="absolute left-3 top-1/2 size-4 -translate-y-1/2 text-muted-foreground" />
          <Input aria-label="Search sample problems" placeholder="Search problems or tags..." value={search}
            onChange={(event) => setSearch(event.target.value)} className="pl-9" />
        </div>
        <Select value={difficulty} onValueChange={setDifficulty}>
          <SelectTrigger className="w-40" aria-label="Problem difficulty"><SelectValue /></SelectTrigger>
          <SelectContent>
            <SelectItem value="all">All difficulties</SelectItem>
            <SelectItem value="easy">Easy</SelectItem>
            <SelectItem value="medium">Medium</SelectItem>
            <SelectItem value="hard">Hard</SelectItem>
          </SelectContent>
        </Select>
      </div>
      {filteredProblems.length === 0 ? (
        <EmptyState message="No sample problems match your filters." />
      ) : (
        <Card>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Title</TableHead>
                <TableHead>Difficulty</TableHead>
                <TableHead>Examples</TableHead>
                <TableHead>Tags</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {filteredProblems.map((problem) => (
                <TableRow key={problem.id}>
                  <TableCell className="font-medium">{problem.title}</TableCell>
                  <TableCell><Badge variant={difficultyVariants[problem.difficulty]} className="capitalize">{problem.difficulty}</Badge></TableCell>
                  <TableCell className="text-muted-foreground">{problem.examples.length}</TableCell>
                  <TableCell>
                    <div className="flex flex-wrap gap-1">
                      {problem.tags.map((tag) => <Badge key={tag} variant="outline">{tag}</Badge>)}
                    </div>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Card>
      )}
    </div>
  );
}