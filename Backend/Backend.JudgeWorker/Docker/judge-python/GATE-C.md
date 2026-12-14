# Controlled two-host Python judge verification

> Historical Python-only verification. For the current multilingual deployment, use the [matched worker launch instructions](../judge-native/README.md#checkpoint-16c-controlled-application-acceptance).

Use only the disposable database `vp_lms_judge_verify`, AMQP vhost `vp_lms_8a2`, and operator-provisioned durable quorum queue `judge.submissions`. This setup uses a restricted development network and disposable credentials. Both applications default to execution disabled. For the successful path, start the opt-in worker first and then the loopback-only API. The lifecycle probes below deliberately vary the order. Keep other worker binaries stopped. Preserve prior verification rows, pending deliveries and reconciliation markers.

## Network and image

Gate C observed Ubuntu at `172.24.206.203` and Windows at `172.24.192.1`. Default Switch addresses can change. Verify existing key-based access with `ssh -o BatchMode=yes vp-lms-worker hostname`, retaining normal host-key checking. Check the active firewall rule by internal name using `Get-NetFirewallRule -Name 'VP-LMS-Judge-VM-Inbound' -PolicyStore ActiveStore`. Inspect its interface, address and port filters. The rule should be scoped to the Default Switch, the current Windows and guest addresses, and TCP 5432 and 5672.

On Windows check the current Default Switch IPv4 address with `Get-NetIPAddress -InterfaceAlias 'vEthernet (Default Switch)' -AddressFamily IPv4`. On Ubuntu run `ip -4 route get "$(ip -4 route show default | awk 'NR==1 {print $3}')"`. Compare gateway and source with the firewall and PostgreSQL `/32` rules. Confirm TCP 5432 and 5672 are reachable and broker management and distribution ports are unavailable from Ubuntu. Use the operator's existing update procedure if addresses changed. Keep Docker on the Ubuntu Unix socket. Before starting, verify revision `6b23ff65e1b27561a39c3b5b7ac346afb8d8f503` on both hosts, inspect the queue and worker resources, and investigate any unexpected active rows, messages or consumers.

## Ubuntu worker

Use the clean Gate B checkout and the existing non-secret installation settings. The host lock binds the installation ID and workspace. Independent SSH sessions may need those settings supplied explicitly. Preserve the lock and its binding. Reuse the accepted image. Run in Bash with tracing off and read credentials only within the dedicated process environment.

```sh
set +x
(
  set -eu
  cd ~/vp-lms-gate-b
  : "${JudgeOptions__InstallationId:?}" "${JudgeOptions__WorkspaceRoot:?}" "${JudgeOptions__PythonImageId:?}"
  test "$JudgeOptions__PythonImageId" = sha256:fd0c620fe03e642782b74bb700f84d7290a014207ba557893977bcd2c37a79c6
  test "$(docker image inspect --format '{{.Config.User}}' "$JudgeOptions__PythonImageId")" = '10001:10001'
  test -f /run/lock/vp-lms-python-judge/host.lock
  host_ip=$(ip -4 route show default | awk 'NR==1 {print $3}')
  ip -4 route get "$host_ip"
  export PGPASSFILE="${PGPASSFILE:-$HOME/.pgpass}"
  test "$(stat -c '%a:%u' "$PGPASSFILE")" = "600:$(id -u)"
  export ConnectionStrings__DefaultConnection="Host=$host_ip;Port=5432;Database=vp_lms_judge_verify;Username=vp8_worker;Timeout=5;Passfile=$PGPASSFILE"
  psql -X -w -h "$host_ip" -U vp8_worker -d vp_lms_judge_verify -Atc 'select current_database(),current_user,inet_client_addr()'
  test "$(stat -c '%a:%u' "$HOME/.config/vp-lms-gate-c")" = "700:$(id -u)"
  test "$(stat -c '%a:%u' "$HOME/.config/vp-lms-gate-c/rabbitmq-worker.password")" = "600:$(id -u)"
  export RabbitMq__QueueName=judge.submissions RabbitMq__PrefetchCount=1 JudgeIntegration__Enabled=true
  export RabbitMq__BrokerUri
  RabbitMq__BrokerUri=$(python3 - "$host_ip" <<'PY'
from pathlib import Path
from sys import argv
from urllib.parse import quote, urlunsplit

password = Path.home().joinpath('.config/vp-lms-gate-c/rabbitmq-worker.password').read_text().rstrip('\r\n')
if not password:
    raise SystemExit('Worker broker credential is empty')
authority = f'vp8_worker:{quote(password, safe="")}@{argv[1]}:5672'
print(urlunsplit(('amqp', authority, '/vp_lms_8a2', '', '')))
PY
  )
  cd Backend/Backend.JudgeWorker
  exec dotnet bin/Release/net10.0/Backend.JudgeWorker.dll
)
```

Check the worker's safe attached-vhost/queue message. On Windows, verify one consumer and its identity with `rabbitmqctl.bat list_queues -p vp_lms_8a2 name type messages consumers` and `rabbitmqctl.bat list_connections user vhost protocol`. A stopped or failed preflight means execution remains unavailable on that worker. Inspect the safe stage and existing installation resources before retrying.

## Windows API

Use a dedicated PowerShell 7 terminal. Both launch examples assume the verified checkout already has Release binaries. The owner connection uses the existing PostgreSQL passfile. The Development seeder runs against the explicit disposable target. Import the broker credential under the Windows account that created the DPAPI-protected file.

```powershell
Set-PSDebug -Off
Set-Location D:\vp-lms\Backend\Backend.Api
$env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=5432;Database=vp_lms_judge_verify;Username=vp8_owner;Timeout=5'
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -Atc 'select current_database(),current_user'
if ($LASTEXITCODE) { throw 'Verification database unavailable' }
$credential = Import-Clixml (Join-Path $env:LOCALAPPDATA 'vp-lms-gate-c/rabbitmq-api.xml')
if ($credential -isnot [pscredential] -or $credential.UserName -cne 'vp8_api' -or $credential.Password.Length -eq 0) { throw 'Unexpected API broker credential' }
$broker = [UriBuilder]::new('amqp', '127.0.0.1', 5672, 'vp_lms_8a2')
$broker.UserName = $credential.UserName
$broker.Password = [uri]::EscapeDataString($credential.GetNetworkCredential().Password)
$env:RabbitMq__BrokerUri = $broker.Uri.AbsoluteUri
Remove-Variable broker,credential
$env:RabbitMq__QueueName = 'judge.submissions'
$env:JudgeIntegration__Enabled = 'true'
$env:ASPNETCORE_ENVIRONMENT = $env:DOTNET_ENVIRONMENT = 'Development'
try {
    dotnet bin/Release/net10.0/Backend.Api.dll --urls http://127.0.0.1:51839
} finally {
    Remove-Item Env:RabbitMq__BrokerUri,Env:JudgeIntegration__Enabled
}
```

## First reviewed submission

In a second Windows PowerShell 7 terminal, use the existing enrolled fixture student login. The verification database previously returned activity Sqid `PKH3z`. Fetch its current profile from the authorized detail route. Keep the token and cookies in this session.

```powershell
$base = 'http://127.0.0.1:51839'
Set-PSDebug -Off
$student = Import-Clixml (Join-Path $env:LOCALAPPDATA 'vp-lms-gate-c/student.xml')
if ($student -isnot [pscredential] -or $student.UserName -cne 'dev.student@vp-lms.local' -or $student.Password.Length -eq 0) { throw 'Unexpected student credential' }
$login = @{email=$student.UserName; password=$student.GetNetworkCredential().Password}
$auth = Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType application/json -Body ($login | ConvertTo-Json)
Remove-Variable login,student
$headers = @{Authorization="Bearer $($auth.token)"}
$csrf = Invoke-RestMethod "$base/api/antiforgery/token" -Headers $headers -SessionVariable cookies
$headers['X-CSRF-TOKEN'] = $csrf.token
$detail = Invoke-RestMethod "$base/api/coding-problems/PKH3z" -Headers $headers
if ($detail.title -ne 'Add Two Numbers' -or $detail.compilerProfiles.Count -ne 1) { throw 'Unexpected fixture' }
$body = @{profileId=$detail.compilerProfiles[0].id; sourceCode='import sys; print(sum(map(int, sys.stdin.read().split())))'} | ConvertTo-Json
$accepted = Invoke-WebRequest "$base/api/coding-submissions/$($detail.activityId)" -Method Post -ContentType application/json -Body $body -Headers $headers -WebSession $cookies -MaximumRedirection 0 -TimeoutSec 15
if ($accepted.StatusCode -ne 202) { throw 'No accepted receipt' }
$receipt = $accepted.Content | ConvertFrom-Json
$location = [string]($accepted.Headers.Location | Select-Object -First 1)
if (-not $location -or -not $receipt.submissionId) { throw 'Missing durable receipt' }
$target = [Uri]::new([uri]$base, $location)
$segments = @($target.AbsolutePath.TrimStart('/').Split('/') | ForEach-Object { [uri]::UnescapeDataString($_) })
$expected = @('api', 'coding-submissions', $detail.activityId, $receipt.submissionId)
if ($target.Scheme -cne 'http' -or $target.Host -cne '127.0.0.1' -or $target.Port -ne 51839 -or
    $target.UserInfo -or $target.Query -or $target.Fragment -or $segments.Count -ne $expected.Count) { throw 'Unexpected Location target' }
for ($index = 0; $index -lt $expected.Count; $index++) {
    if ($segments[$index] -cne $expected[$index]) { throw 'Unexpected Location route' }
}
[pscustomobject]@{ Http = $accepted.StatusCode; SubmissionId = $receipt.submissionId; Status = $receipt.status; Location = $location }
$until = [DateTime]::UtcNow.AddMinutes(3)
do {
    $result = Invoke-RestMethod -Uri $target -Headers $headers -MaximumRedirection 0 -TimeoutSec 8
    $result.status
    if ($result.status -notin 'Running','Queued') { break }
    Start-Sleep -Seconds 1
} while ([DateTime]::UtcNow -lt $until)
if ($result.status -ne 'Accepted') { throw 'Expected a persisted Accepted verdict' }
$result | Select-Object id,status,visibleResults,hiddenResults
```

Save the original Location header and the opaque submission ID as returned. After restarting both processes, authenticate again, apply the same target validation, and GET that Location. The original ID, terminal verdict, and captured outcomes must survive restart.

## Acceptance checks

- Repeat the POST and poll with reviewed programs sequentially. Use `print(0)` for wrong output, `raise ValueError("controlled")` for runtime failure, `import time; time.sleep(3)` for per-case timeout, and `print("x"*32769)` for overflow. The public result is Failed, with bounded visible diagnostics and hidden outcomes only. Observe the six-request fixed window and await terminal results between submissions.
- For hidden-only failure, use a reviewed program that calculates the sum for nonnegative inputs and raises an exception with a known test marker for negative inputs. Expect a visible pass, public Failed, and a hidden Failed outcome with no subtype or diagnostic. Verify the marker is absent from result columns and ordinary API/worker logs. Source text is stored intentionally.
- With the worker stopped and a fresh API rate window, send one reviewed valid submission and verify HTTP 202 Queued. Send a second valid request and verify 409 `judge.active_submission`. Four authenticated blank-source requests should receive 400 and the seventh request should receive 429. Verify one durable row and start the worker before the actual 120-second lease expires. Use a separate submission for expiry. Keep its worker stopped, check the deadline using the database clock, then GET the original Location to trigger SystemError. Start the worker and verify that the obsolete delivery clears without captured results or a row change.
- For abrupt loss, use a bounded reviewed program and interrupt only the identified worker after verifying a committed Running claim. Graceful cancellation can finalize SystemError independently. Check broker requeue and preserve installation-owned resources and markers for startup reconciliation. After the original 45-second Running deadline, GET the saved Location to recover SystemError. Compare captured outcomes and row versions around recovery and redelivery.
- For terminal replay, publish one copy of an existing terminal submission's ID and dispatch token with the verification publish-only identity and the current message contract. Keep the dispatch token private. Compare verdict, captured rows, row versions, and installation-labelled Docker events before and after consumer settlement.
- For broker retry accounting, isolate a transient pre-claim fault to the worker process. Gate C routed its PostgreSQL connection to an unused Ubuntu loopback port and observed AMQP metadata through a temporary loopback relay. Retain only delivery-count annotations and dispositions. Verify the initial transfer, counts 1, 2 and 3, and `Modified` with `delivery-failed=true` on each transfer. Confirm the exhausted message is gone, the row has no claimed cases, and its original Location recovers it after the actual Queued deadline. Restore the healthy configuration between probes. An empty queue alone does not demonstrate bounded retry.
- For definite publication failure, point only the temporary verification API process at an unused Windows loopback AMQP port that refuses connections. Verify durable HTTP 503 `judge.dispatch_failed`, original Location, SystemError, and release of the active slot. Restore the healthy API broker configuration. Leave shared services and permissions in place.
- Use the existing deterministic tests for ambiguous confirmation, concurrent admission across problems, failure/claim races, whole-job exhaustion with Unevaluated cases, late finalization and cleanup quarantine. Record these separately from live observations. The lost database bookkeeping reply and its `Unknown` receipt fallback have source-review evidence.
- A missing image at startup must stop the worker during preflight. Preserve the verified image; a deliberately absent immutable ID in a temporary worker environment suffices. Restore the accepted ID for subsequent runs.
- Stop only the verification processes and any temporary relay after testing. Confirm independently on Windows with the commands below and check that port 51839 has no listener. Check the installation-filtered Docker inventory and the installation directory on Ubuntu. Preserve verification records and unresolved cleanup markers.

```powershell
rabbitmqctl.bat list_queues -p vp_lms_8a2 name type messages_ready messages_unacknowledged consumers
rabbitmqctl.bat list_policies -p vp_lms_8a2
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c 'select status,count(*) from problem_submissions group by status'
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c "select count(*) as active from problem_submissions where status in ('Queued','Running')"
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c 'select count(*) filter (where captured_order is not null) as captured, count(*) filter (where captured_visible=false and (has_student_diagnostics or runtime_output is not null or runtime_error is not null or execution_time_ms is not null or memory_used_kb is not null)) as hidden_diagnostic_rows from problem_test_results'
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c 'select count(*) as other_sessions from pg_stat_activity where datname=current_database() and pid<>pg_backend_pid()'
Get-NetTCPConnection -LocalPort 51839 -State Listen -ErrorAction SilentlyContinue
```

```sh
installation=$(printf '%s' "$JudgeOptions__InstallationId" | tr -d '-' | tr 'A-F' 'a-f')
docker ps --all --no-trunc --filter "label=org.vp-lms.python-judge.installation=$installation"
find "$JudgeOptions__WorkspaceRoot/vp-lms-python-$installation" -mindepth 1 -print
```
