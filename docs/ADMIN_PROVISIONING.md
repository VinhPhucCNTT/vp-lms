# Administrator account provisioning

The existing login page serves all three roles. The local operator creates the initial administrator once. An administrator then creates Student and Instructor accounts through **Users → Create account** and can find persisted accounts in the live directory.

## Configure the API signing secret

HTTP startup requires an explicitly configured `Jwt:Key` with at least 32 bytes in UTF-8. Use an environment-specific, cryptographically random secret and keep it stable across restarts. For a disposable PowerShell session, generate 32 random bytes and supply them as hex without printing the value.

```powershell
$env:Jwt__Key = [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet run --project Backend/Backend.Api --launch-profile http
```

For a persistent environment, generate a replacement once, store it in the deployment's existing private configuration, and supply it as `Jwt__Key` or `Jwt:Key` when starting the API. Keep it out of source files, command arguments, logs, and recordings. Issuer, audience, and lifetime settings continue to apply.

The previously committed signing key is compromised. Replace it anywhere it was effective, stop API instances that still use it, and require fresh sign-ins. If such an environment was accessible to untrusted users, have the operator review existing administrator accounts and potentially unauthorized account changes before trusting the environment again. The key is removed from current configuration. It remains in repository history.

For a controlled judge demonstration on the updated API, supply the replacement `Jwt__Key` in the API's launch environment and sign the synthetic student in again. The worker does not use the signing key. Existing judge enablement, broker, loopback, worker isolation and database requirements still apply.

## Provision the first administrator

From a trusted local terminal at the repository root, explicitly supply the connection for the intended, already-migrated database. Use a disposable environment and synthetic accounts for acceptance. The example assumes PowerShell 7.

```powershell
$env:ConnectionStrings__DefaultConnection = Read-Host 'Connection string for the intended migrated database' -MaskInput
dotnet run --project Backend/Backend.Api --no-launch-profile -- --provision-initial-admin
```

Check the host, port, and database shown in the prompt. Type `PROVISION` only if the target is correct. Enter the email, names, and password twice at the masked prompts. Escape cancels a password prompt. The command sets Admin and active state internally. It exits before HTTP startup or development seeding and requires no JWT key. Apply migrations separately before running it.

Exit code `0` confirms creation, `2` indicates refusal, validation failure or cancellation at a prompt, and `1` means the operation could not be confirmed. Verify database state before retrying an unconfirmed operation. The command refuses an existing administrator even if inactive or soft-deleted, a retained email collision, and reserved development fixture emails. It does not replace or reactivate accounts.

## Creation API

`POST /api/user` accepts a UTF-8 JSON body up to 8 KiB with `email`, `firstName`, `lastName`, `password`, and `role`. Send the administrator bearer token and the existing antiforgery cookie and `X-CSRF-TOKEN` header. The role is the case-sensitive string `"Student"` or `"Instructor"`. Numeric roles, omitted roles and Admin are invalid.

Email and names are trimmed. Email matching keeps its exact case, and retained soft-deleted emails remain reserved. Names allow up to 100 characters and email up to 255. The password allows 15–128 Unicode characters on one line, including spaces and passphrases, and requires a non-whitespace character. Account fields reject embedded NUL characters. The server hashes the exact password with Argon2 and creates an active account.

HTTP `201` returns `id`, `email`, `firstName`, `lastName`, `role` (0 for Student or 1 for Instructor), `avatarFileId`, and `createdAt`. `Location` points to the restricted account detail. Invalid input or antiforgery returns `400`, anonymous requests return `401`, non-admins receive `403`, duplicate email returns `409`, and Kestrel rejects oversized bodies with `413`. There is no public registration route. An interrupted reply can leave the outcome uncertain, and the UI sends no automatic retry.

The minimum password length applies to newly provisioned accounts. Existing credentials, including development fixture passwords, continue to use the existing login verification.

## Live user directory

Open **Users** to search for accounts by name or email, filter by role or active status, and browse the results. A confirmed creation refreshes the current page and keeps the existing filters. If the account is outside those filters or that page, search for its email. For an unconfirmed creation, a directory match establishes that an account is listed. The interrupted operation and intended password remain unconfirmed. [Milestone 12B acceptance](../PROJECT_STATUS.md#milestone-12b--live-administrator-user-directory)

## Milestone 12A operator acceptance checklist

This checklist records the original 12A acceptance scope, when the directory displayed labeled sample data.

1. Provision an administrator in a disposable migrated environment. Confirm the prompts are masked and that a repeat invocation refuses to create a second administrator.
2. Start the API with the configured signing secret and judge execution disabled. Start the frontend, sign in as the administrator, and open **Users**. Confirm the sample directory label remains visible.
3. Cancel a partially filled form and reopen it with a blank password. Exercise an invalid password, then create a Student and an Instructor with synthetic identities. Confirm each saved-account summary is separate from the sample directory. Try the same email again and confirm the duplicate message.
4. Double-submit and separately interrupt a request in a disposable browser session. Verify there is at most one account for the email and that only a confirmed response produces a success summary.
5. Sign in as each new account in a fresh session and confirm its own dashboard loads. Direct navigation to `/admin/users` should redirect each user to their role dashboard. Restart the API with the same key and verify both accounts can sign in again. With fixtures available, spot-check student course access and instructor My Courses.
