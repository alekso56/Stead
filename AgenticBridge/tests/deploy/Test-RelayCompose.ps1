# Static checks of the relay Compose project (contract M3d-C1 §2-§3; tests T-S15-01 to T-S15-03).
# Runs `docker compose config` only: it reads the files and contacts no Docker engine.
# Exit code 0 when every check passes. Usage: powershell -File tests\deploy\Test-RelayCompose.ps1
[CmdletBinding()]
param(
    # The folder holding compose.yaml, compose.lan.yaml and .env.example; default deploy\relay in this repository.
    [string]$DeployDir = '')

$ErrorActionPreference = 'Stop'
# Windows PowerShell 5.1 leaves $PSScriptRoot empty in parameter defaults, so the default is set here.
if (-not $DeployDir) { $DeployDir = Join-Path $PSScriptRoot '..\..\deploy\relay' }
$DeployDir = (Resolve-Path $DeployDir).Path
$production = Join-Path $DeployDir 'compose.yaml'
$lan = Join-Path $DeployDir 'compose.lan.yaml'
$cloudflaredImage = 'cloudflare/cloudflared:2026.11.0@sha256:b94b96edf2c9c4360f8879c8580cfaa99077f19c849ec595ca2f711b27d4f344'
$defaultSubnet = '172.30.218.0/28'
$script:failures = 0
$script:passes = 0

function Test-That([string]$Id, [string]$What, [bool]$Ok, [string]$Detail = '') {
    if ($Ok) { $script:passes++; Write-Output "PASS $Id $What" }
    else { $script:failures++; Write-Output "FAIL $Id $What $Detail" }
}

function New-EnvFile([hashtable]$Values) {
    $path = Join-Path ([IO.Path]::GetTempPath()) ("rmb-compose-test-" + [Guid]::NewGuid().ToString('N') + '.env')
    $lines = $Values.GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }
    [IO.File]::WriteAllLines($path, [string[]]@($lines), (New-Object Text.UTF8Encoding($false)))
    return $path
}

# Runs `docker compose config` with only the given variables and returns exit code, JSON and error text.
function Invoke-ComposeConfig([hashtable]$Values, [string[]]$Files) {
    $envFile = New-EnvFile $Values
    $names = 'RELAY_PUBLIC_HOST', 'CLOUDFLARE_TUNNEL_TOKEN_FILE', 'RELAY_INTERNAL_SUBNET', 'RELAY_LAN_PORT',
        'RELAY_CLAIM_LIMIT_PER_HOUR', 'RELAY_CREATE_LIMIT_PER_HOUR', 'COMPOSE_PROFILES', 'COMPOSE_FILE', 'COMPOSE_PROJECT_NAME', 'RELAY_IMAGE'
    $saved = @{}
    foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name); [Environment]::SetEnvironmentVariable($name, $null) }
    $errFile = [IO.Path]::GetTempFileName()
    try {
        $arguments = @('compose', '-p', 'rmb-relay-test', '--env-file', $envFile)
        foreach ($file in $Files) { $arguments += @('-f', $file) }
        $arguments += @('config', '--format', 'json')
        # Windows PowerShell turns native stderr into errors; Compose writes warnings there.
        $ErrorActionPreference = 'Continue'
        $out = & docker @arguments 2> $errFile
        $code = $LASTEXITCODE
        $json = $null
        if ($code -eq 0) { $json = ($out -join "`n") | ConvertFrom-Json }
        return [pscustomobject]@{ Code = $code; Json = $json; Error = (Get-Content -Raw $errFile) }
    }
    finally {
        foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name]) }
        Remove-Item $envFile, $errFile -ErrorAction SilentlyContinue
    }
}

function Get-Names($Object) {
    if ($null -eq $Object) { return @() }
    return @($Object.PSObject.Properties | ForEach-Object { $_.Name })
}

function Get-Prop($Object, [string]$Name) {
    if ($null -eq $Object) { return $null }
    $property = $Object.PSObject.Properties[$Name]
    if ($null -eq $property) { return $null }
    return $property.Value
}

function Test-MemLimit($Value, [long]$Bytes) {
    if ($null -eq $Value) { return $false }
    $text = "$Value".ToLowerInvariant()
    return $text -eq "$Bytes" -or $text -eq ("{0}m" -f ($Bytes / 1MB))
}

# Least-privilege rules shared by both services (§2.3, §2.4).
function Test-LeastPrivilege([string]$Id, [string]$Name, $Service, [int]$Pids, [long]$Memory) {
    Test-That $Id "$Name has no published ports" ($null -eq (Get-Prop $Service 'ports') -or @(Get-Prop $Service 'ports').Count -eq 0)
    Test-That $Id "$Name has a read-only root filesystem" ((Get-Prop $Service 'read_only') -eq $true)
    Test-That $Id "$Name drops all capabilities" ((@(Get-Prop $Service 'cap_drop') -join ',') -eq 'ALL')
    Test-That $Id "$Name adds no capabilities" ($null -eq (Get-Prop $Service 'cap_add'))
    Test-That $Id "$Name sets no-new-privileges" (@(Get-Prop $Service 'security_opt') -contains 'no-new-privileges:true')
    Test-That $Id "$Name is not privileged" ((Get-Prop $Service 'privileged') -ne $true)
    Test-That $Id "$Name uses no host network, pid or ipc mode" (
        $null -eq (Get-Prop $Service 'network_mode') -and $null -eq (Get-Prop $Service 'pid') -and $null -eq (Get-Prop $Service 'ipc'))
    Test-That $Id "$Name has no devices" ($null -eq (Get-Prop $Service 'devices'))
    Test-That $Id "$Name does not override the image user" ($null -eq (Get-Prop $Service 'user'))
    Test-That $Id "$Name has pids_limit $Pids" ((Get-Prop $Service 'pids_limit') -eq $Pids) "(got $(Get-Prop $Service 'pids_limit'))"
    Test-That $Id "$Name has mem_limit $($Memory / 1MB)m" (Test-MemLimit (Get-Prop $Service 'mem_limit') $Memory) "(got $(Get-Prop $Service 'mem_limit'))"
    Test-That $Id "$Name restarts unless stopped" ((Get-Prop $Service 'restart') -eq 'unless-stopped')
    $socket = @(Get-Prop $Service 'volumes') | Where-Object { $_ -and ("$($_.source)" -match 'docker\.sock' -or "$($_.target)" -match 'docker\.sock') }
    Test-That $Id "$Name mounts no Docker socket" (@($socket).Count -eq 0)
}

$productionValues = @{
    RELAY_PUBLIC_HOST            = 'relay.example.com'
    CLOUDFLARE_TUNNEL_TOKEN_FILE = '/mnt/pool/rmb-relay/secrets/tunnel-token'
}

# T-S15-01: production mode.
$result = Invoke-ComposeConfig $productionValues @($production)
Test-That 'T-S15-01' 'production config is valid' ($result.Code -eq 0) $result.Error
if ($result.Code -eq 0) {
    $config = $result.Json
    Test-That 'T-S15-01' 'exactly the services relay and cloudflared' (((Get-Names $config.services) | Sort-Object) -join ',' -eq 'cloudflared,relay')
    $relay = $config.services.relay
    $tunnel = $config.services.cloudflared

    Test-LeastPrivilege 'T-S15-01' 'relay' $relay 200 512MB
    Test-That 'T-S15-01' 'relay is built from src/Rmb.Relay/Dockerfile' (
        $null -ne $relay.build -and ("$($relay.build.dockerfile)" -replace '\\', '/') -match '(^|/)src/Rmb\.Relay/Dockerfile$') "(got $($relay.build.dockerfile))"
    # M3e-C2 §4: the gate deploys a verified image by name with --no-build; without RELAY_IMAGE the local build's name.
    Test-That 'T-DC-R1' 'relay image defaults to rmb-relay:local' ($relay.image -eq 'rmb-relay:local') "(got $($relay.image))"
    Test-That 'T-S15-01' 'relay is on the internal network only' (((Get-Names $relay.networks) -join ',') -eq 'internal')
    $volumes = @($relay.volumes)
    $data = $volumes | Where-Object { $_.target -eq '/data' }
    $updates = $volumes | Where-Object { $_.target -eq '/updates' }
    Test-That 'T-S15-01' 'relay has exactly two volumes' ($volumes.Count -eq 2)
    Test-That 'T-S15-01' 'relay-data is a named read-write volume at /data' (
        $data -and $data.type -eq 'volume' -and $data.source -eq 'relay-data' -and $data.read_only -ne $true)
    Test-That 'T-S15-01' 'relay-updates is a named read-only volume at /updates' (
        $updates -and $updates.type -eq 'volume' -and $updates.source -eq 'relay-updates' -and $updates.read_only -eq $true)
    Test-That 'T-S15-01' 'relay has tmpfs /tmp' (@($relay.tmpfs) -contains '/tmp')
    $environment = $relay.environment
    Test-That 'T-S15-01' 'relay public host comes from the env file (D5)' ((Get-Prop $environment 'RELAY_PUBLIC_HOST') -eq 'relay.example.com')
    Test-That 'T-S15-01' 'relay reads the client address from CF-Connecting-IP' ((Get-Prop $environment 'RELAY_CLIENT_ADDRESS_HEADER') -eq 'CF-Connecting-IP')
    Test-That 'T-S15-01' 'relay trusts only the internal subnet' ((Get-Prop $environment 'RELAY_TRUSTED_PROXIES') -eq $defaultSubnet) "(got $(Get-Prop $environment 'RELAY_TRUSTED_PROXIES'))"
    Test-That 'T-S15-01' 'relay pairing limits keep their defaults' (
        (Get-Prop $environment 'RELAY_CLAIM_LIMIT_PER_HOUR') -eq '20' -and (Get-Prop $environment 'RELAY_CREATE_LIMIT_PER_HOUR') -eq '10')
    Test-That 'T-S15-01' 'relay keeps its /healthz health check' ((@($relay.healthcheck.test) -join ' ') -match '/healthz')

    Test-LeastPrivilege 'T-S15-01' 'cloudflared' $tunnel 100 256MB
    Test-That 'T-S15-01' 'cloudflared image is pinned by digest' ($tunnel.image -eq $cloudflaredImage) "(got $($tunnel.image))"
    Test-That 'T-S15-01' 'cloudflared is not built locally' ($null -eq $tunnel.build)
    Test-That 'T-S15-01' 'cloudflared runs tunnel --no-autoupdate run' ((@($tunnel.command) -join ' ') -eq 'tunnel --no-autoupdate run') "(got $(@($tunnel.command) -join ' '))"
    $tunnelEnvironment = Get-Names $tunnel.environment
    Test-That 'T-S15-01' 'cloudflared environment is exactly TUNNEL_TOKEN_FILE and TUNNEL_METRICS' ((($tunnelEnvironment | Sort-Object) -join ',') -eq 'TUNNEL_METRICS,TUNNEL_TOKEN_FILE') "(got $($tunnelEnvironment -join ','))"
    Test-That 'T-S15-01' 'cloudflared reads the token from /run/secrets/tunnel_token' ((Get-Prop $tunnel.environment 'TUNNEL_TOKEN_FILE') -eq '/run/secrets/tunnel_token')
    Test-That 'T-S15-01' 'cloudflared metrics listen on loopback only' ((Get-Prop $tunnel.environment 'TUNNEL_METRICS') -eq '127.0.0.1:20241')
    $secret = @($tunnel.secrets) | Where-Object { $_.source -eq 'tunnel_token' }
    Test-That 'T-S15-01' 'cloudflared gets the tunnel_token secret' ($null -ne $secret -and @($tunnel.secrets).Count -eq 1 -and ($null -eq $secret.target -or $secret.target -eq '/run/secrets/tunnel_token'))
    Test-That 'T-S15-01' 'the tunnel_token secret is the configured TrueNAS file' (("$($config.secrets.tunnel_token.file)" -replace '\\', '/') -match '/mnt/pool/rmb-relay/secrets/tunnel-token$') "(got $($config.secrets.tunnel_token.file))"
    Test-That 'T-S15-01' 'cloudflared has no volumes' ($null -eq $tunnel.volumes -or @($tunnel.volumes).Count -eq 0)
    Test-That 'T-S15-01' 'cloudflared is on internal and egress' ((((Get-Names $tunnel.networks) | Sort-Object) -join ',') -eq 'egress,internal')
    Test-That 'T-S15-01' 'cloudflared waits for a healthy relay' ((Get-Prop (Get-Prop $tunnel.depends_on 'relay') 'condition') -eq 'service_healthy')
    Test-That 'T-S15-01' 'cloudflared health check is tunnel ready on loopback metrics' (
        (@($tunnel.healthcheck.test) -join ' ') -eq 'CMD cloudflared tunnel --metrics 127.0.0.1:20241 ready') "(got $(@($tunnel.healthcheck.test) -join ' '))"
    Test-That 'T-S15-01' 'cloudflared health check timing' (
        $tunnel.healthcheck.interval -eq '15s' -and $tunnel.healthcheck.timeout -eq '5s' -and $tunnel.healthcheck.retries -eq 4 -and $tunnel.healthcheck.start_period -eq '20s')

    Test-That 'T-S15-01' 'exactly the networks internal and egress' ((((Get-Names $config.networks) | Sort-Object) -join ',') -eq 'egress,internal')
    $internal = $config.networks.internal
    Test-That 'T-S15-01' 'internal network has no route outside' ($internal.internal -eq $true)
    Test-That 'T-S15-01' 'internal network has IPv6 off' ($internal.enable_ipv6 -eq $false)
    Test-That 'T-S15-01' 'internal network uses the default subnet' ((@($internal.ipam.config | ForEach-Object { $_.subnet }) -join ',') -eq $defaultSubnet)
    Test-That 'T-S15-01' 'egress network has IPv6 off' ($config.networks.egress.enable_ipv6 -eq $false)
    Test-That 'T-S15-01' 'egress network is not internal' ($config.networks.egress.internal -ne $true)
    Test-That 'T-S15-01' 'volumes relay-data and relay-updates are declared' ((((Get-Names $config.volumes) | Sort-Object) -join ',') -eq 'relay-data,relay-updates')
}

# T-S15-01: the internal subnet setting moves both the network and the trusted proxies.
$custom = $productionValues.Clone(); $custom['RELAY_INTERNAL_SUBNET'] = '10.250.7.0/28'
$result = Invoke-ComposeConfig $custom @($production)
Test-That 'T-S15-01' 'RELAY_INTERNAL_SUBNET sets the subnet and the trusted proxies' (
    $result.Code -eq 0 -and (@($result.Json.networks.internal.ipam.config | ForEach-Object { $_.subnet }) -join ',') -eq '10.250.7.0/28' -and
    (Get-Prop $result.Json.services.relay.environment 'RELAY_TRUSTED_PROXIES') -eq '10.250.7.0/28') $result.Error

# T-DC-R1: RELAY_IMAGE names the image to run (the gate's verified tag); the build settings stay for local builds.
$custom = $productionValues.Clone(); $custom['RELAY_IMAGE'] = 'rmb-relay-verified:0123456789ab'
$result = Invoke-ComposeConfig $custom @($production)
Test-That 'T-DC-R1' 'RELAY_IMAGE sets the relay image and keeps the build settings' (
    $result.Code -eq 0 -and $result.Json.services.relay.image -eq 'rmb-relay-verified:0123456789ab' -and $null -ne $result.Json.services.relay.build) $result.Error

# T-S15-02: required settings.
foreach ($missing in 'RELAY_PUBLIC_HOST', 'CLOUDFLARE_TUNNEL_TOKEN_FILE') {
    $values = $productionValues.Clone(); $values.Remove($missing)
    $result = Invoke-ComposeConfig $values @($production)
    Test-That 'T-S15-02' "production refuses to start without $missing" ($result.Code -ne 0 -and $result.Error -match $missing) "(exit $($result.Code))"
}

# T-S15-02: the token never appears as a value in the Compose files or the example env file.
$texts = @($production, $lan, (Join-Path $DeployDir '.env.example')) | Where-Object { Test-Path $_ } | ForEach-Object { Get-Content -Raw $_ }
Test-That 'T-S15-02' 'no TUNNEL_TOKEN variable and no token-like value in the deploy files' (
    -not ($texts | Where-Object { $_ -cmatch '(?m)^[ \t]*-?[ \t]*TUNNEL_TOKEN[ \t]*[:=]' -or $_ -cmatch 'eyJ[A-Za-z0-9_-]{20,}' -or $_ -cmatch '--token(\s|=)' }))

# T-S15-03: LAN mode. cloudflared doesn't run, but Compose interpolates the whole file, so the token path is /dev/null.
$result = Invoke-ComposeConfig @{ RELAY_PUBLIC_HOST = '192.168.1.20'; RELAY_LAN_PORT = '18480'; CLOUDFLARE_TUNNEL_TOKEN_FILE = '/dev/null' } @($production, $lan)
Test-That 'T-S15-03' 'LAN config is valid with the token path set to /dev/null' ($result.Code -eq 0) $result.Error
if ($result.Code -eq 0) {
    $config = $result.Json
    $relay = $config.services.relay
    Test-That 'T-S15-03' 'cloudflared is not active in LAN mode' (-not ((Get-Names $config.services) -contains 'cloudflared'))
    $ports = @($relay.ports)
    Test-That 'T-S15-03' 'relay publishes RELAY_LAN_PORT to 8080' (
        $ports.Count -eq 1 -and "$($ports[0].published)" -eq '18480' -and "$($ports[0].target)" -eq '8080') "(got $($ports | ConvertTo-Json -Compress))"
    Test-That 'T-S15-03' 'relay is on internal and lan' ((((Get-Names $relay.networks) | Sort-Object) -join ',') -eq 'internal,lan')
    Test-That 'T-S15-03' 'lan network is not internal' ($config.networks.lan.internal -ne $true)
    Test-That 'T-S15-03' 'client address header is off in LAN mode' ([string]::IsNullOrEmpty((Get-Prop $relay.environment 'RELAY_CLIENT_ADDRESS_HEADER')))
    Test-That 'T-S15-03' 'relay keeps a read-only root filesystem' ($relay.read_only -eq $true)
    Test-That 'T-S15-03' 'relay keeps cap_drop ALL' ((@($relay.cap_drop) -join ',') -eq 'ALL')
    Test-That 'T-S15-03' 'relay keeps no-new-privileges' (@($relay.security_opt) -contains 'no-new-privileges:true')
}

$result = Invoke-ComposeConfig @{ RELAY_PUBLIC_HOST = '192.168.1.20'; CLOUDFLARE_TUNNEL_TOKEN_FILE = '/dev/null' } @($production, $lan)
Test-That 'T-S15-03' 'LAN mode refuses to start without RELAY_LAN_PORT' ($result.Code -ne 0 -and $result.Error -match 'RELAY_LAN_PORT') "(exit $($result.Code))"

Write-Output "Checks: $($script:passes + $script:failures), passed: $($script:passes), failed: $($script:failures)"
if ($script:failures -gt 0) { exit 1 }
exit 0
