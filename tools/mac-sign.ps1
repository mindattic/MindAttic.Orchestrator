<#
.SYNOPSIS
    Signs a macOS app bundle with a Developer ID, notarises it and staples the ticket (M.ORCH-T3959).

.DESCRIPTION
    Runs on a Mac under pwsh, normally from electron-builder's afterSign hook (src\MindAttic.Orchestrator.Electron\mac-after-sign.cjs)
    when `MINDATTIC_MAC_SIGN=1 npm run dist:mac`; or by hand: pwsh tools/mac-sign.ps1 -App path/to/App.app.
    Nothing here runs on Windows: it stops there with a clear error.

    Credentials come from MindAttic.Vault's file store, the same shape the other scripts read (get-nexus-api-key.ps1):
    ~/Library/Application Support/MindAttic/Apple/signing.json (override the path with MINDATTIC_APPLE_SIGNING_JSON), holding
        identity    the signing identity, "Developer ID Application: Name (TEAMID)"; its certificate and private key
                    must already be in a keychain the build user can use
        keyId       App Store Connect API key id
        issuerId    App Store Connect issuer id
        privateKey  the contents of the key's AuthKey_XXXX.p8
    A missing file or field stops the script before anything is signed. Secrets are never printed: the key goes to a 0600 temp
    file that notarytool reads, is stored into a keychain profile and deleted at once; later calls name only the profile.

    Steps: sign every nested Mach-O file and bundle inside-out (hardened runtime, timestamp, entitlements), sign the app,
    zip it, `xcrun notarytool submit --wait`, `xcrun stapler staple`, `spctl -a -vv`.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$App,
    [string]$Entitlements = (Join-Path $PSScriptRoot '..\src\MindAttic.Orchestrator.Electron\build\entitlements.mac.plist'),
    [string]$Profile = 'mindattic-notary'
)

$ErrorActionPreference = 'Stop'

if (-not $IsMacOS) { throw 'mac-sign.ps1 runs on macOS only: signing and notarisation need a Mac with the Developer ID certificate.' }
if (-not (Test-Path -LiteralPath $App -PathType Container) -or $App -notlike '*.app') { throw "Not an app bundle: $App" }
if (-not (Test-Path -LiteralPath $Entitlements)) { throw "Entitlements file not found: $Entitlements" }
$App = (Resolve-Path -LiteralPath $App).Path
$Entitlements = (Resolve-Path -LiteralPath $Entitlements).Path

$vaultFile = $env:MINDATTIC_APPLE_SIGNING_JSON
if (-not $vaultFile) { $vaultFile = Join-Path $HOME 'Library/Application Support/MindAttic/Apple/signing.json' }
if (-not (Test-Path -LiteralPath $vaultFile)) { throw "No Apple signing entry in the Vault store at $vaultFile (fields: identity, keyId, issuerId, privateKey)." }
$secret = Get-Content -LiteralPath $vaultFile -Raw | ConvertFrom-Json
foreach ($field in 'identity', 'keyId', 'issuerId', 'privateKey') {
    if (-not $secret.$field) { throw "$vaultFile has no '$field' field." }
}

function Invoke-Tool {
    param([string]$Tool, [string[]]$Arguments)
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool $($Arguments[0]) failed with exit code $LASTEXITCODE." }
}

function Invoke-CodeSign([string]$Path) {
    Invoke-Tool codesign @('--force', '--options', 'runtime', '--timestamp', '--entitlements', $Entitlements, '--sign', $secret.identity, $Path)
}

$contents = Join-Path $App 'Contents'
$files = & find $contents -type f
$machO = $files | Where-Object { $_ -match '\.(dylib|so|node)$' -or ((& file -b $_) -match 'Mach-O') }
$bundles = & find $contents -type d '(' -name '*.framework' -o -name '*.app' -o -name '*.xpc' ')'
$depth = { ($_ -split '/').Count }

Write-Host "Signing nested code in $App" -ForegroundColor Cyan
foreach ($f in ($machO | Sort-Object $depth -Descending)) { Invoke-CodeSign $f }
foreach ($b in ($bundles | Sort-Object $depth -Descending)) { Invoke-CodeSign $b }
Invoke-CodeSign $App
Invoke-Tool codesign @('--verify', '--deep', '--strict', '--verbose=1', $App)

$work = Join-Path ([IO.Path]::GetTempPath()) ("mac-sign-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null
try {
    $keyFile = Join-Path $work 'key.p8'
    [IO.File]::WriteAllText($keyFile, [string]$secret.privateKey)
    Invoke-Tool chmod @('600', $keyFile)
    Invoke-Tool xcrun @('notarytool', 'store-credentials', $Profile, '--key', $keyFile, '--key-id', $secret.keyId, '--issuer', $secret.issuerId) | Out-Null
    Remove-Item -LiteralPath $keyFile -Force

    $zip = Join-Path $work 'notarise.zip'
    Invoke-Tool ditto @('-c', '-k', '--keepParent', $App, $zip)
    Write-Host 'Submitting for notarisation (waits for Apple)' -ForegroundColor Cyan
    Invoke-Tool xcrun @('notarytool', 'submit', $zip, '--keychain-profile', $Profile, '--wait')
}
finally {
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}

Invoke-Tool xcrun @('stapler', 'staple', $App)
Invoke-Tool spctl @('-a', '-vv', $App)
Write-Host "Signed, notarised and stapled: $App" -ForegroundColor Green
