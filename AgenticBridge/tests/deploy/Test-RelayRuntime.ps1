# Runtime checks of the relay containers on the TrueNAS (contract M3d-C1 §2-§3; tests T-S15-04 and T-S15-05).
# Starts a throwaway Compose project, inspects it and removes it again (containers, volumes, network, built image).
# Production mode uses a placeholder token, so cloudflared must start, read the file and fail to authenticate.
# Usage: powershell -File tests\deploy\Test-RelayRuntime.ps1 -Mode Production|Lan [-LanPort 18481] [-Context <docker context>] [-Image <relay image>]
# With -Image (the deployment gate's verified image, contract M3e-C4), the relay runs that image and nothing is built.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Production', 'Lan')][string]$Mode,
    [int]$LanPort = 18481,
    [string]$Context = 'my-server',
    [string]$HostAddress = '192.168.1.20',
    [string]$Image = '')

$ErrorActionPreference = 'Stop'
if ($Image) { $env:RELAY_IMAGE = $Image }
$deploy = (Resolve-Path (Join-Path $PSScriptRoot '..\..\deploy\relay')).Path
$project = 'rmb-relay-m3d-' + $Mode.ToLowerInvariant()
$remoteTokenDir = "/tmp/$project"
$remoteToken = "$remoteTokenDir/tunnel-token"
$script:failures = 0
$script:passes = 0

function Test-That([string]$Id, [string]$What, [bool]$Ok, [string]$Detail = '') {
    if ($Ok) { $script:passes++; Write-Output "PASS $Id $What" }
    else { $script:failures++; Write-Output "FAIL $Id $What $Detail" }
}

# Runs docker on the TrueNAS context; returns stdout lines and leaves $LASTEXITCODE.
function Invoke-Docker([string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $out = & docker --context $Context @Arguments 2>&1
    return @($out | ForEach-Object { "$_" })
}

function Invoke-Compose([string[]]$Arguments) {
    $files = @('-f', (Join-Path $deploy 'compose.yaml'))
    if ($Mode -eq 'Lan') { $files += @('-f', (Join-Path $deploy 'compose.lan.yaml')) }
    return Invoke-Docker (@('compose', '-p', $project, '--env-file', $envFile) + $files + $Arguments)
}

function Get-Container([string]$Service) {
    $id = (Invoke-Compose @('ps', '-a', '-q', $Service)) | Select-Object -First 1
    if (-not $id) { throw "No container for $Service" }
    return ((Invoke-Docker @('inspect', $id)) -join "`n" | ConvertFrom-Json)[0]
}

$envFile = Join-Path ([IO.Path]::GetTempPath()) "$project.env"
$id = if ($Mode -eq 'Production') { 'T-S15-04' } else { 'T-S15-05' }
# Own subnets, so the check can run while the production relay holds the default one (M3d-C1 §3).
$subnet = if ($Mode -eq 'Production') { '172.30.220.0/28' } else { '172.30.221.0/28' }
$lines = @("RELAY_PUBLIC_HOST=relay.m3d-test.invalid", "RELAY_INTERNAL_SUBNET=$subnet")
if ($Mode -eq 'Production') { $lines += "CLOUDFLARE_TUNNEL_TOKEN_FILE=$remoteToken" }
else { $lines += @('CLOUDFLARE_TUNNEL_TOKEN_FILE=/dev/null', "RELAY_LAN_PORT=$LanPort") }
[IO.File]::WriteAllLines($envFile, [string[]]$lines, (New-Object Text.UTF8Encoding($false)))

try {
    if ($Mode -eq 'Production') {
        # A placeholder token file on the TrueNAS, owned by cloudflared's user, as the operator guide says.
        Invoke-Docker @('run', '--rm', '-v', '/tmp:/host-tmp', 'busybox:1.37.0', 'sh', '-c',
            "mkdir -p /host-tmp/$project && printf placeholder-not-a-token > /host-tmp/$project/tunnel-token && chown 65532:65532 /host-tmp/$project/tunnel-token && chmod 0400 /host-tmp/$project/tunnel-token") | Out-Null
        Test-That $id 'placeholder token file created on the TrueNAS' ($LASTEXITCODE -eq 0)
    }

    $build = if ($Image) { '--no-build' } else { '--build' }
    $up = Invoke-Compose @('up', '-d', $build, '--wait', '--wait-timeout', '120', 'relay')
    if ($Image) {
        $running = (Invoke-Docker @('compose', '-p', $project, 'ps', '-q', 'relay')) | Select-Object -First 1
        $runningImage = ((Invoke-Docker @('inspect', '--format', '{{.Image}}', $running)) -join '').Trim()
        $wanted = ((Invoke-Docker @('image', 'inspect', '--format', '{{.Id}}', $Image)) -join '').Trim()
        Test-That $id 'relay runs the given image' ($runningImage -ne '' -and $runningImage -eq $wanted) "(running $runningImage, wanted $wanted)"
    }
    Test-That $id 'relay starts and becomes healthy' ($LASTEXITCODE -eq 0) ($up | Select-Object -Last 5 | Out-String)

    $relay = Get-Container 'relay'
    $user = "$($relay.Config.User)"
    Test-That $id 'relay image user is not root' ($user -ne '' -and $user -notmatch '^(0|root)(:|$)') "(User=$user)"
    $uid = (Invoke-Docker @('exec', $relay.Id, 'id', '-u')) | Select-Object -First 1
    Test-That $id 'relay process runs as a non-zero UID' ($uid -match '^\d+$' -and $uid -ne '0') "(uid=$uid)"
    Test-That $id 'relay root filesystem is read-only' ($relay.HostConfig.ReadonlyRootfs -eq $true)
    Test-That $id 'relay drops all capabilities' (@($relay.HostConfig.CapDrop) -contains 'ALL')
    Test-That $id 'relay adds no capabilities' (@($relay.HostConfig.CapAdd | Where-Object { $_ }).Count -eq 0)
    Test-That $id 'relay has no-new-privileges' (@($relay.HostConfig.SecurityOpt) -contains 'no-new-privileges:true')
    Test-That $id 'relay is not privileged' ($relay.HostConfig.Privileged -eq $false)
    Test-That $id 'relay pids limit 200' ($relay.HostConfig.PidsLimit -eq 200)
    Test-That $id 'relay memory limit 512 MiB' ($relay.HostConfig.Memory -eq 536870912)
    $mounts = @($relay.Mounts)
    Test-That $id 'relay mounts no Docker socket and no bind mount' (-not ($mounts | Where-Object { $_.Type -eq 'bind' -or "$($_.Source)$($_.Destination)" -match 'docker\.sock' }))
    Test-That $id 'relay /data is writable, /updates read-only' (
        [bool]($mounts | Where-Object { $_.Destination -eq '/data' -and $_.RW -eq $true }) -and
        ($mounts | Where-Object { $_.Destination -eq '/updates' -and $_.RW -eq $false }) -and $mounts.Count -eq 2)
    $writeRoot = Invoke-Docker @('exec', $relay.Id, 'bash', '-c', 'touch /app/probe 2>/dev/null && echo writable || echo refused')
    Test-That $id 'relay cannot write to its image files' (($writeRoot -join '') -eq 'refused')
    $networks = @($relay.NetworkSettings.Networks.PSObject.Properties.Name)
    $internalName = "${project}_internal"
    $internal = ((Invoke-Docker @('network', 'inspect', $internalName)) -join "`n" | ConvertFrom-Json)[0]
    Test-That $id 'internal network has no route outside and no IPv6' ($internal.Internal -eq $true -and $internal.EnableIPv6 -eq $false)
    Test-That $id 'relay health check passes from another container on the internal network' (
        (Invoke-Docker @('run', '--rm', '--network', $internalName, 'busybox:1.37.0', 'wget', '-q', '-O', '-', 'http://relay:8080/healthz')) -join '' -match '"status":"ok"')
    # Windows PowerShell mangles nested quotes in native arguments, so the probe is one bash -c argument without them.
    Invoke-Docker @('exec', $relay.Id, 'timeout', '5', 'bash', '-c', 'exec 3<>/dev/tcp/1.1.1.1/443') | Out-Null
    $egress = if ($LASTEXITCODE -eq 0) { 'open' } else { 'blocked' }
    if ($Mode -eq 'Production') {
        Test-That $id 'relay is on the internal network only' (($networks -join ',') -eq $internalName) "(got $($networks -join ','))"
        Test-That $id 'relay cannot reach the internet' (($egress -join '') -eq 'blocked')
        Test-That $id 'relay publishes no port' (-not ($relay.HostConfig.PortBindings.PSObject.Properties | Where-Object { $_.Value }))

        Invoke-Compose @('up', '-d', 'cloudflared') | Out-Null
        Start-Sleep -Seconds 20
        $tunnel = Get-Container 'cloudflared'
        Test-That $id 'cloudflared runs as 65532:65532' ("$($tunnel.Config.User)" -eq '65532:65532') "(User=$($tunnel.Config.User))"
        Test-That $id 'cloudflared root filesystem is read-only' ($tunnel.HostConfig.ReadonlyRootfs -eq $true)
        Test-That $id 'cloudflared drops all capabilities' (@($tunnel.HostConfig.CapDrop) -contains 'ALL')
        Test-That $id 'cloudflared has no-new-privileges' (@($tunnel.HostConfig.SecurityOpt) -contains 'no-new-privileges:true')
        Test-That $id 'cloudflared publishes no port' (-not ($tunnel.HostConfig.PortBindings.PSObject.Properties | Where-Object { $_.Value }))
        Test-That $id 'cloudflared has no TUNNEL_TOKEN in its environment' (-not (@($tunnel.Config.Env) | Where-Object { $_ -like 'TUNNEL_TOKEN=*' }))
        Test-That $id 'cloudflared gets the token file read-only at /run/secrets/tunnel_token' ([bool](
            @($tunnel.Mounts) | Where-Object { $_.Destination -eq '/run/secrets/tunnel_token' -and $_.RW -eq $false }))
        Test-That $id 'cloudflared is on internal and egress' (
            ((@($tunnel.NetworkSettings.Networks.PSObject.Properties.Name) | Sort-Object) -join ',') -eq "${project}_egress,$internalName")
        $logs = (Invoke-Compose @('logs', '--no-color', 'cloudflared')) -join "`n"
        Test-That $id 'cloudflared read the token file and refused the placeholder' (
            $logs -match 'Provided Tunnel token is not valid' -and $logs -notmatch '(?i)(failed to read token file|no such file|permission denied)') ($logs.Substring(0, [Math]::Min(600, $logs.Length)))
        Test-That $id 'cloudflared is not healthy with a placeholder token' ("$($tunnel.State.Health.Status)" -ne 'healthy' -or $tunnel.State.Running -eq $false)
    }
    else {
        Test-That $id 'relay is on internal and lan' (((($networks) | Sort-Object) -join ',') -eq "$internalName,${project}_lan") "(got $($networks -join ','))"
        Test-That $id 'cloudflared is not created in LAN mode' (-not ((Invoke-Compose @('ps', '-a', '--services')) -contains 'cloudflared'))
        $health = $null
        try { $health = Invoke-RestMethod "http://${HostAddress}:$LanPort/healthz" -TimeoutSec 10 } catch { $health = $null }
        Test-That $id "relay answers on http://${HostAddress}:$LanPort/healthz" ($health -and $health.status -eq 'ok' -and $health.publicHost -eq 'relay.m3d-test.invalid')
    }
}
finally {
    Invoke-Compose @('down', '-v', '--rmi', 'local', '--remove-orphans') | Out-Null
    if ($Mode -eq 'Production') {
        Invoke-Docker @('run', '--rm', '-v', '/tmp:/host-tmp', 'busybox:1.37.0', 'rm', '-rf', "/host-tmp/$project") | Out-Null
    }
    Remove-Item $envFile -ErrorAction SilentlyContinue
}

Write-Output "Checks: $($script:passes + $script:failures), passed: $($script:passes), failed: $($script:failures)"
if ($script:failures -gt 0) { exit 1 }
exit 0
