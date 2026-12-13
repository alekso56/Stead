[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Version,

    [string] $EnvFile = (Join-Path $PSScriptRoot 'client.env'),

    [Parameter(Mandatory)]
    [string] $Output
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-DotNet {
    param([string[]] $Arguments)

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet $($Arguments[0]) failed with exit code $LASTEXITCODE."
    }
}

function Read-ClientEnvironment {
    param([string] $Path)

    $settings = @{}
    foreach ($line in Get-Content -LiteralPath $Path) {
        $entry = $line.Trim()
        if ($entry -eq '' -or $entry.StartsWith('#')) {
            continue
        }

        if ($entry -notmatch '^([A-Z][A-Z0-9_]*)\s*=\s*(.*)$') {
            throw 'Expected NAME=value in the client environment file.'
        }

        $name = $Matches[1]
        $value = $Matches[2].Trim()
        if ($settings.ContainsKey($name)) {
            throw "Duplicate client environment setting $name."
        }

        if ($value.Length -ge 2 -and (($value.StartsWith('"') -and $value.EndsWith('"')) -or
                ($value.StartsWith("'") -and $value.EndsWith("'")))) {
            $value = $value.Substring(1, $value.Length - 2)
        }
        $settings[$name] = $value
    }
    return $settings
}

if ($Version -cnotmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*)(?:\.(?:0|[1-9]\d*|\d*[A-Za-z-][0-9A-Za-z-]*))*)?(?:\+[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*)?$') {
    throw 'Version must be a SemVer 2 version.'
}

$settings = Read-ClientEnvironment -Path $EnvFile
$relayHost = $settings['RELAY_PUBLIC_HOST']
$allowInsecureRelay = '0'
if ($settings.ContainsKey('RELAY_ALLOW_INSECURE')) {
    $allowInsecureRelay = $settings['RELAY_ALLOW_INSECURE']
}
$publicKey = $settings['UPDATE_PUBLIC_KEY']
$baseUrl = $settings['UPDATE_BASE_URL']
$allowHttp = $settings['UPDATE_ALLOW_HTTP']

[uri] $relayUri = $null
if ($relayHost -notmatch '^[a-zA-Z0-9.\[\]:-]+$' -or
    -not [uri]::TryCreate("https://$relayHost/", [UriKind]::Absolute, [ref] $relayUri) -or
    $relayUri.AbsolutePath -ne '/') {
    throw 'Set RELAY_PUBLIC_HOST to a relay host name with an optional port.'
}
if ($allowInsecureRelay -notin @('0', '1')) {
    throw 'RELAY_ALLOW_INSECURE must be 0 or 1.'
}
if ($publicKey -cnotmatch '^[A-Za-z0-9+/]+={0,2}$') {
    throw 'Set UPDATE_PUBLIC_KEY to the base64 release public key.'
}
if ($allowHttp -notin @($null, '', '0', '1')) {
    throw 'UPDATE_ALLOW_HTTP must be 0 or 1.'
}
if ($baseUrl) {
    [uri] $updateUri = $null
    if ($baseUrl -notmatch '^https?://[a-zA-Z0-9.\[\]:/_~-]+$' -or
        -not [uri]::TryCreate($baseUrl, [UriKind]::Absolute, [ref] $updateUri) -or
        ($updateUri.Scheme -ne 'https' -and $allowHttp -ne '1')) {
        throw 'Set UPDATE_BASE_URL to an absolute HTTPS folder URL. LAN builds can use HTTP with UPDATE_ALLOW_HTTP=1.'
    }
    $baseUrl = $updateUri.AbsoluteUri.TrimEnd('/') + '/'
}

$outputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
$repository = Split-Path -Parent $PSScriptRoot
$temporaryRoot = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd([char[]] '\/')
$staging = Join-Path $temporaryRoot ('rmb-package-' + [guid]::NewGuid().ToString('N'))
[System.IO.Directory]::CreateDirectory($staging) | Out-Null
$publishArguments = @(
    '-c', 'Release', '-r', 'win-x64', '--self-contained', '-m:1', "-p:Version=$Version",
    "-p:RELAY_PUBLIC_HOST=$relayHost", "-p:RELAY_ALLOW_INSECURE=$allowInsecureRelay", "-p:UPDATE_PUBLIC_KEY=$publicKey",
    "-p:UPDATE_BASE_URL=$baseUrl", "-p:UPDATE_ALLOW_HTTP=$allowHttp"
)
$products = @(
    @{
        Folder = 'host'
        Project = 'src/Rmb.Host.App/Rmb.Host.App.csproj'
        Id = 'RemoteHelp'
        Title = 'Remote help'
        Exe = 'RemoteHelp.exe'
        Companions = @()
    },
    @{
        Folder = 'bridge'
        Project = 'src/Rmb.Bridge.Tray/Rmb.Bridge.Tray.csproj'
        Id = 'RemoteMcpBridge'
        Title = 'Remote MCP Bridge'
        Exe = 'Rmb.Bridge.Tray.exe'
        Companions = @('Rmb.Bridge.exe', 'rmb-mcp.exe')
    }
)

Push-Location -LiteralPath $repository
try {
    Invoke-DotNet -Arguments @('tool', 'restore')
    foreach ($product in $products) {
        $publishDirectory = Join-Path $staging $product.Folder
        Invoke-DotNet -Arguments (@('publish', $product.Project, '-o', $publishDirectory) + $publishArguments)
        foreach ($executable in @($product.Exe) + $product.Companions) {
            if (-not (Test-Path -LiteralPath (Join-Path $publishDirectory $executable) -PathType Leaf)) {
                throw "The publish output is missing $executable."
            }
        }

        Invoke-DotNet -Arguments @(
            'vpk', 'pack', '--packId', $product.Id, '--packTitle', $product.Title,
            '--mainExe', $product.Exe, '--icon', (Join-Path $repository 'src/Rmb.Ui.Theme/Logo/logo.ico'), '--packVersion', $Version, '--runtime', 'win-x64', '--packDir', $publishDirectory,
            '--outputDir', (Join-Path $outputDirectory $product.Folder), '--delta', 'None'
        )
    }
}
finally {
    Pop-Location
    $stagingPath = [System.IO.Path]::GetFullPath($staging)
    if ([System.IO.Path]::GetDirectoryName($stagingPath) -eq $temporaryRoot -and
        [System.IO.Path]::GetFileName($stagingPath).StartsWith('rmb-package-')) {
        Remove-Item -LiteralPath $stagingPath -Recurse -Force
    }
}
