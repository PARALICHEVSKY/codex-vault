[CmdletBinding()]
param(
    [string]$Dotnet,
    [string]$OutputRoot,
    [string]$ISCC,
    [switch]$Verify
)
$ErrorActionPreference = 'Stop'
$project = Join-Path $PSScriptRoot 'CodexAccounts.csproj'
$localSdk = Join-Path $PSScriptRoot 'dotnet.local.txt'
if (-not $Dotnet -and (Test-Path -LiteralPath $localSdk)) {
    $candidate = (Get-Content -LiteralPath $localSdk -Raw -Encoding UTF8).Trim()
    if (Test-Path -LiteralPath $candidate -PathType Leaf) { $Dotnet = $candidate }
}
if (-not $Dotnet) { $Dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop).Source }
if (-not $OutputRoot) { $OutputRoot = Join-Path $PSScriptRoot 'bin\VaultRelease' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
$version = ([xml](Get-Content -LiteralPath $project -Raw -Encoding UTF8)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Expected a three-part project version.' }
$release = Join-Path $OutputRoot $version
$oldRoot = $env:DOTNET_ROOT
Push-Location -LiteralPath $PSScriptRoot
try {
    $env:DOTNET_ROOT = Split-Path -Parent (Get-Item -LiteralPath $Dotnet).FullName
    $sdk = & $Dotnet --version
    if ($LASTEXITCODE -ne 0 -or [int]($sdk.Split('.')[0]) -lt 10) { throw 'Use the .NET 10 SDK for Windows x64, or pass -Dotnet with the full path to dotnet.exe.' }
    Write-Output "SDK $sdk | Codex Vault $version"
    if (!$ISCC) {
        $ISCC = @($env:ISCC, "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe") |
            Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Select-Object -First 1
        if (!$ISCC) { $ISCC = (Get-Command ISCC.exe -CommandType Application -ErrorAction Stop).Source }
    }
    $payload = Join-Path $OutputRoot ('artifacts\payload-' + [guid]::NewGuid().ToString('N'))
    & $Dotnet publish $project -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false --artifacts-path (Join-Path $OutputRoot 'artifacts') -p:PublishSingleFile=false -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $exe = Join-Path $payload 'CodexAccounts.exe'
    Copy-Item -LiteralPath 'ThirdPartyNotices.txt' -Destination $payload
    Write-Output "Payload: $payload"
    if ($Verify) {
        $test = Join-Path $OutputRoot ('verify-' + [guid]::NewGuid().ToString('N').Substring(0,8))
        $proc = Start-Process -FilePath $exe -ArgumentList @('--verify', ('"' + $test + '"')) -WindowStyle Hidden -WorkingDirectory $payload -Wait -PassThru
        $result = Join-Path $test 'result.txt'
        Write-Output "Test report: $result"
        if ($proc.ExitCode -ne 0 -or !(Test-Path -LiteralPath $result) -or (Get-Content -LiteralPath $result -TotalCount 1) -notmatch '^PASS:') { throw 'Verification failed. See the test report.' }
        Write-Output 'PASS'
    }
    $setup = Join-Path $release "Codex-Vault-Setup-$version-win-x64.exe"
    & $ISCC /Q "/DAppVersion=$version" "/DPayloadDir=$payload" "/O$release" "$PSScriptRoot\installer\CodexVault.iss"
    if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $setup)) { throw 'Installer build failed.' }
    (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash | Set-Content -LiteralPath ($setup + '.sha256') -Encoding Ascii
    Write-Output "Installer: $setup"
}
finally {
    Pop-Location
    $env:DOTNET_ROOT = $oldRoot
}
