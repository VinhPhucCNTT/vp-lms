# Controlled two-host Python judge verification

Use only the disposable database `vp_lms_judge_verify`, AMQP vhost `vp_lms_8a2`, and operator-provisioned durable quorum queue `judge.submissions`. This setup uses a restricted development network and disposable credentials. Both applications default to execution disabled. This procedure starts the opt-in worker first, then the loopback-only API. Keep other worker binaries stopped.

## Network and image

The operator last verified Ubuntu at 172.31.107.174 and Windows at 172.31.96.1. A stale interface binding on the existing Windows firewall rule interrupted remote PostgreSQL authentication until the operator corrected it. Check the current binding with `Get-NetFirewallRule -DisplayName 'VP-LMS-Judge-VM-Inbound' | Get-NetFirewallInterfaceFilter`. Limit the existing rule to the Default Switch, the guest address, and TCP 5432/5672.

On Windows check the current Default Switch IPv4 address with `Get-NetIPAddress -InterfaceAlias 'vEthernet (Default Switch)' -AddressFamily IPv4`. On Ubuntu run `ip -4 route get "$(ip -4 route show default | awk 'NR==1 {print $3}')"`. Compare gateway and source with the prepared firewall and PostgreSQL /32 rules. Use the operator's existing update procedure if they changed. Keep Docker on the Ubuntu Unix socket. No management ports or additional grants are needed for this setup.

## Ubuntu worker

Use the clean Gate B checkout and the same account and protected execution settings used for Gate A. No image rebuild is needed for Gate B. Run in Bash with tracing off.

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
  export ConnectionStrings__DefaultConnection="Host=$host_ip;Port=5432;Database=vp_lms_judge_verify;Username=vp8_worker;Timeout=5"
  # Use the existing protected passfile, or enter the worker DB password in this subshell.
  if [ ! -r "${PGPASSFILE:-$HOME/.pgpass}" ]; then
    read -rs -p 'PostgreSQL worker password: ' PGPASSWORD
    echo
    export PGPASSWORD
  fi
  psql -X -w -h "$host_ip" -U vp8_worker -d vp_lms_judge_verify -Atc 'select current_database(),current_user,inet_client_addr()'
  encoded=$(python3 -c 'import getpass,urllib.parse; print(urllib.parse.quote(getpass.getpass("RabbitMQ worker password: "),safe=""))')
  export RabbitMq__BrokerUri="amqp://vp8_worker:$encoded@$host_ip:5672/vp_lms_8a2"
  unset encoded
  export RabbitMq__QueueName=judge.submissions RabbitMq__PrefetchCount=1 JudgeIntegration__Enabled=true
  dotnet run --project Backend/Backend.JudgeWorker -c Release --no-launch-profile
)
```

Check the worker's safe attached-vhost/queue message. On Windows, verify one consumer and its identity with `rabbitmqctl.bat list_queues -p vp_lms_8a2 name type messages consumers` and `rabbitmqctl.bat list_connections user vhost protocol`. A stopped or failed preflight means execution remains unavailable on that worker. Inspect the safe stage and existing installation resources before retrying.

## Windows API

Use a dedicated PowerShell 7 terminal. The owner connection uses the operator's existing PostgreSQL passfile. The Development seeder runs against the explicit disposable target. Use the prepared RabbitMQ password locally.

```powershell
Set-Location D:\vp-lms
$env:ConnectionStrings__DefaultConnection = 'Host=127.0.0.1;Port=5432;Database=vp_lms_judge_verify;Username=vp8_owner;Timeout=5'
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -Atc 'select current_database(),current_user'
if ($LASTEXITCODE) { throw 'Verification database unavailable' }
$encoded = [uri]::EscapeDataString((Read-Host 'RabbitMQ API password' -MaskInput))
$env:RabbitMq__BrokerUri = "amqp://vp8_api:${encoded}@127.0.0.1:5672/vp_lms_8a2"
Remove-Variable encoded
$env:RabbitMq__QueueName = 'judge.submissions'
$env:JudgeIntegration__Enabled = 'true'
$env:ASPNETCORE_ENVIRONMENT = $env:DOTNET_ENVIRONMENT = 'Development'
try {
    dotnet run --project Backend/Backend.Api -c Release --no-launch-profile -- --urls http://127.0.0.1:51839
} finally {
    Remove-Item Env:RabbitMq__BrokerUri,Env:JudgeIntegration__Enabled
}
```

## First reviewed submission

In a second Windows PowerShell 7 terminal, use the existing enrolled fixture student login. The verification database previously returned activity Sqid `PKH3z`. Fetch its current profile from the authorized detail route. Keep the token and cookies in this session.

```powershell
$base = 'http://127.0.0.1:51839'
$login = @{email='dev.student@vp-lms.local'; password=(Read-Host 'Seeded student password' -MaskInput)}
$auth = Invoke-RestMethod "$base/api/auth/login" -Method Post -ContentType application/json -Body ($login | ConvertTo-Json)
Remove-Variable login
$headers = @{Authorization="Bearer $($auth.token)"}
$csrf = Invoke-RestMethod "$base/api/antiforgery/token" -Headers $headers -SessionVariable cookies
$headers['X-CSRF-TOKEN'] = $csrf.token
$detail = Invoke-RestMethod "$base/api/coding-problems/PKH3z" -Headers $headers
if ($detail.title -ne 'Add Two Numbers' -or $detail.compilerProfiles.Count -ne 1) { throw 'Unexpected fixture' }
$body = @{profileId=$detail.compilerProfiles[0].id; sourceCode='import sys; print(sum(map(int, sys.stdin.read().split())))'} | ConvertTo-Json
$accepted = Invoke-WebRequest "$base/api/coding-submissions/$($detail.activityId)" -Method Post -ContentType application/json -Body $body -Headers $headers -WebSession $cookies
if ($accepted.StatusCode -ne 202) { throw 'No accepted receipt' }
$location = $accepted.Headers.Location | Select-Object -First 1
$until = [DateTime]::UtcNow.AddMinutes(3)
do {
    $result = Invoke-RestMethod "$base$location" -Headers $headers
    $result.status
    if ($result.status -notin 'Running','Queued') { break }
    Start-Sleep -Seconds 1
} while ([DateTime]::UtcNow -lt $until)
if ($result.status -ne 'Accepted') { throw 'Expected a persisted Accepted verdict' }
$result | Select-Object id,status,visibleResults,hiddenResults
```

Save the relative Location. After restarting both processes, authenticate again and GET the same Location. The original ID, terminal verdict, and captured outcomes must survive restart.

## Acceptance checks

- Repeat the POST and poll with reviewed programs sequentially. Use `print(0)` for wrong output, `raise ValueError("controlled")` for runtime failure, `import time; time.sleep(3)` for per-case timeout, and `print("x"*32769)` for overflow. The public result is Failed, with bounded visible diagnostics and hidden outcomes only. Observe the six-request fixed window and await terminal results between submissions.
- For hidden-only failure, use a reviewed program that calculates the sum for nonnegative inputs and raises an exception with a known test marker for negative inputs. Expect a visible pass, public Failed, and a hidden Failed outcome with no subtype or diagnostic. Verify the marker is absent from result columns and ordinary API/worker logs. Source text is stored intentionally.
- A worker stopped before POST leaves confirmed submissions Queued. Verify an immediate second submission conflicts. Restart within the 120-second queue lease to process it, or after expiry GET the original Location to observe SystemError. An abrupt worker loss after claim must not reopen Running on redelivery. After its 45-second lease, authorized reads can recover it. Check image/workspace reconciliation before further work. Graceful cancellation may already have committed SystemError.
- Use the existing deterministic tests for lost confirmation, concurrent admission across problems, failure/claim races, whole-job exhaustion with Unevaluated cases, late finalization and cleanup quarantine. Record these separately from real observations. Verify broker retry accounting in a separately controlled pre-claim transient-failure run by observing failed delivery counts and the queue's limit-three policy. An empty queue alone does not demonstrate bounded retry.
- A missing image at startup must stop the worker during preflight. Preserve the verified image; a deliberately absent immutable ID in a temporary worker environment suffices. Restore the accepted ID for subsequent runs.
- Stop the verification processes after testing. Confirm independently on Windows with the commands below. Check the installation-filtered Docker inventory and the installation directory on Ubuntu. Preserve any unresolved cleanup markers for inspection.

```powershell
rabbitmqctl.bat list_queues -p vp_lms_8a2 name type messages_ready messages_unacknowledged consumers
rabbitmqctl.bat list_policies -p vp_lms_8a2
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c 'select status,count(*) from problem_submissions group by status'
psql -X -w -h 127.0.0.1 -U vp8_owner -d vp_lms_judge_verify -c 'select count(*) as hidden_diagnostic_rows from problem_test_results where captured_visible=false and (has_student_diagnostics or runtime_output is not null or runtime_error is not null)'
```

```sh
installation=$(printf '%s' "$JudgeOptions__InstallationId" | tr -d '-' | tr 'A-F' 'a-f')
docker ps --all --no-trunc --filter "label=org.vp-lms.python-judge.installation=$installation"
find "$JudgeOptions__WorkspaceRoot/vp-lms-python-$installation" -mindepth 1 -print
```
