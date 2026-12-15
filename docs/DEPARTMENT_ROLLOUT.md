# Milestone 19 department rollout

Department management requires migration `20261214230742_DepartmentNameUniqueness`. PostgreSQL must support ICU collations. The migration applies the ICU root collation `und-u-ks-level2` with `deterministic = false` to `departments.name` and adds the unique B-tree index `ux_departments_name`. PostgreSQL column equality, ordering and uniqueness use that collation. Case differences compare equal, accents remain distinct, and ICU also recognizes canonical Unicode equivalence. The service preserves submitted display case and internal whitespace. It rejects control characters before trimming, then accepts 1–200 Unicode scalar values after trimming.

A case-only rename keeps the department ID. An unused department is physically deleted and its name can be reused. The existing nondeferrable `NO ACTION` course foreign key rejects deletion when **any** course still references the department, including retained soft-deleted courses. Renaming a department leaves course associations and course timestamps intact.

## Read-only preflight on the intended target

Use a read-only account on the intended database and run psql with `-X -v ON_ERROR_STOP=1`. Independently verify the output of the identity query before exporting. Treat the export as internal operational data. Do this close to rollout with department writes paused, and review any flagged rows with the operator.

```sql
BEGIN READ ONLY;
SELECT current_database(), current_user, inet_server_addr(), inet_server_port();
\copy (SELECT id, name FROM public.departments ORDER BY id) TO 'm19-department-names.csv' WITH (FORMAT csv, HEADER true, ENCODING 'UTF8')
COMMIT;
```

Run the comparison in a separate disposable database with the same PostgreSQL and ICU versions as the rollout target. The collation must exist to compare with the exact index rule. The following setup writes only to that disposable database. Run it in one psql session and use the export path from the preceding step.

```sql
CREATE SCHEMA m19_preflight;
CREATE COLLATION m19_preflight.department_name_ci
    (provider = icu, locale = 'und-u-ks-level2', deterministic = false);
CREATE TABLE m19_preflight.names (id bigint PRIMARY KEY, name text NOT NULL);
\copy m19_preflight.names FROM 'm19-department-names.csv' WITH (FORMAT csv, HEADER true, ENCODING 'UTF8')

-- Existing stored names that would prevent creating the unique index.
SELECT array_agg(id ORDER BY id) AS ids, array_agg(name COLLATE "C" ORDER BY id) AS names
FROM m19_preflight.names
GROUP BY name COLLATE m19_preflight.department_name_ci
HAVING count(*) > 1;

-- Authoring validation issues and stored names differing from the trimmed form.
WITH checked AS (
    SELECT id, name,
           btrim(name, U&'\0009\000A\000B\000C\000D\0020\0085\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000') AS trimmed,
           name COLLATE "C" ~ U&'[\0001-\001F\007F-\009F]' AS has_control
    FROM m19_preflight.names
)
SELECT id, name, has_control, char_length(trimmed) AS trimmed_length,
       (name COLLATE "C" <> trimmed COLLATE "C") AS has_outer_whitespace
FROM checked
WHERE has_control OR char_length(trimmed) NOT BETWEEN 1 AND 200
   OR name COLLATE "C" <> trimmed COLLATE "C"
ORDER BY id;
```

The first query predicts migration-blocking collisions. The second flags authoring concerns and leading or trailing whitespace for review. PostgreSQL text cannot contain NUL. Legacy rows can remain as stored if they do not block the index and the operator has reviewed them. The unique index compares values as stored. If a legacy row has outer whitespace, review whether it would collide with another name after trimming before editing that row. The migration performs no data cleanup. Review any edits explicitly and re-run preflight before applying the migration.

## Apply and verify

Use direct EF update. **Always supply the verified target with `--connection`.** The repository's `AppDbContextFactory` hard-codes a local development connection and ignores the API runtime override. Set a separate explicit `ConnectionStrings__DefaultConnection` for the API. A private Npgsql passfile keeps the password out of the EF command arguments. Verify the chosen host, port, database, and role with psql before applying any command, then verify the latest migration in that same database.

```powershell
dotnet ef database update --project Backend/Backend.Persistence --startup-project Backend/Backend.Api --connection $verifiedDepartmentMigrationConnection
```

## Read-only check after the accidental ordinary-development migration

During Milestone 19 verification, an EF command omitted `--connection`. The design-time factory selected ordinary development despite the separate API runtime override. The logs showed Milestone 19 applied there. The first rollback attempt failed because the generated rollback tried to drop the collation before releasing the column dependency. After correcting the order, EF reported a successful revert. The state immediately after that rollback was not independently verified. On December 15, 2026, the operator later applied the intended migration before the documented preflight and confirmed the deployed schema in read-only transactions. The hard-coded design-time connection remains an operational risk for technical remediation.

If you want to confirm the current state, connect to the operator-verified ordinary development target with read-only credentials and run these queries. They inspect present state and cannot establish whether the migration was briefly applied. Compare against your known migration baseline if there have been other deployments.

```sql
BEGIN READ ONLY;

SELECT current_database(), current_user, inet_server_addr(), inet_server_port();

SELECT migration_id, product_version
FROM public."__EFMigrationsHistory"
ORDER BY migration_id DESC
LIMIT 5;

SELECT EXISTS (
    SELECT 1
    FROM public."__EFMigrationsHistory"
    WHERE migration_id = '20261214230742_DepartmentNameUniqueness'
) AS milestone_19_recorded;

SELECT to_regclass('public.ux_departments_name') AS department_name_index,
       pg_get_indexdef(to_regclass('public.ux_departments_name')) AS index_definition;

SELECT indexname, indexdef
FROM pg_indexes
WHERE schemaname = 'public' AND tablename = 'departments'
ORDER BY indexname;

SELECT to_regcollation('public.department_name_ci') AS milestone_19_collation,
       a.attcollation::regcollation AS department_name_column_collation
FROM pg_attribute AS a
WHERE a.attrelid = to_regclass('public.departments')
  AND a.attname = 'name' AND NOT a.attisdropped;

SELECT convalidated, condeferrable, pg_get_constraintdef(oid) AS foreign_key
FROM pg_constraint
WHERE conrelid = to_regclass('public.courses')
  AND conname = 'fk_courses_departments_department_id';

ROLLBACK;
```

At the Milestone 18 baseline, the latest migration is `20261214213049_LessonAttachments`. A target currently at the rolled-back baseline should show `milestone_19_recorded` to be false, the name index and custom collation to be absent, the name column to use the default collation, and the department foreign key to remain validated, nondeferrable and without a cascading delete action.

## Reduced operator acceptance

Use synthetic data in a disposable environment for the operator check. Confirm the listener processes, effective API database and role, migration history and separate storage root before opening the frontend. Keep both judge flags disabled and the worker stopped. [Milestone verification record](../PROJECT_STATUS.md#milestone-19--department-management-and-course-association)

1. As Admin, create two departments, reject a case-equivalent duplicate, rename one, and reload.
2. As Instructor, create a course with the first department, publish it and open enrollment. Enroll as a student, then close enrollment as the owner. Reassign the published course to the second department and confirm the saved label in Instructor My Courses, Student Explore, Student My Courses, and the student workspace after refresh.
3. Confirm the enrolled student can still open the workspace. As Admin, attempt removal while the department is referenced, then clear the association as the owner and remove the now-unused department. Restart the disposable API and verify the cleared association, renamed department and removal persist. The guarded suite provides retained-reference and concurrency coverage.
