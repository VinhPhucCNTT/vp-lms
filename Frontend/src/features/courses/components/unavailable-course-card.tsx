import { Badge } from "@/components/ui/badge";
import { Card, CardHeader, CardTitle } from "@/components/ui/card";

export function UnavailableCourseCard() {
  return (
    <Card>
      <CardHeader className="flex flex-row flex-wrap items-center justify-between gap-2">
        <CardTitle>Enrolled course</CardTitle>
        <Badge variant="secondary">Unavailable</Badge>
      </CardHeader>
    </Card>
  );
}
