param([Parameter(Mandatory)][string]$ISCC,[Parameter(Mandatory)][string]$Payload)
$ErrorActionPreference='Stop'
$root = Join-Path $env:TEMP ('VaultSetupQA-' + [guid]::NewGuid().ToString('N'))
$version = ([xml](Get-Content "$PSScriptRoot\..\CodexAccounts.csproj" -Raw)).Project.PropertyGroup.Version
$app = Join-Path $env:LOCALAPPDATA 'Programs\Codex VaultMigrationTest'
$data = Join-Path $env:LOCALAPPDATA 'CodexAccountsMigrationTest'
$key = 'HKCU:\Software\CodexVaultMigrationTest'
$value = 'CodexAccountsMigrationTest'
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Codex VaultMigrationTest.lnk'
$reg = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\PARALICHEVSKY.CodexVaultMigrationTest_is1'
foreach($path in $app,$data,$key,$link,$reg){if(Test-Path -LiteralPath $path){throw "Existing test path: $path"}}
New-Item $root -ItemType Directory | Out-Null
Write-Output "Logs: $root"
& $ISCC /Q /DTestBuild "/DAppVersion=$version" "/DPayloadDir=$Payload" "/O$root" "$PSScriptRoot\CodexVault.iss"
if ($LASTEXITCODE){throw 'Test setup compilation failed'}
$installer=Join-Path $root 'CodexAccounts.exe'
Copy-Item -LiteralPath "$root\Codex-Vault-Setup-$version-win-x64.exe" -Destination $installer
function Invoke-VaultTestSetup([string]$Stage,[string]$Path=$installer,[bool]$ExpectFailure=$false) {
    $proc = Start-Process -FilePath $Path -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',('/LOG="' + $root + '\' + $Stage + '.log"')) -WindowStyle Hidden -Wait -PassThru
    if (($proc.ExitCode -ne 0) -ne $ExpectFailure){throw "$Stage exited with $($proc.ExitCode)"}
    Write-Output "$Stage exit $($proc.ExitCode)"
}
$files = 'settings.json','accounts.vault','sharing.bin','timed-message.bin','timed-message-a531c6d8942e403090879860adbb01cd.bin','timed-message-752d89077629478c8717ad0362212502.bin'
New-Item $data -ItemType Directory | Out-Null
foreach ($name in $files){[IO.File]::WriteAllText("$data\$name","synthetic-$name")}
New-Item $key | Out-Null
Set-ItemProperty $key -Name $value -Value '"C:\QA\old\CodexAccounts.exe" --tray'
$mutex = [Threading.Mutex]::new($true,'Local\CodexAccounts_v1MigrationTest')
try {Invoke-VaultTestSetup busy $installer $true} finally {$mutex.Dispose()}
if(Test-Path "$app\CodexAccounts.exe"){throw 'Active instance guard failed'}
[IO.File]::WriteAllText("$data\Backups",'blocked')
Invoke-VaultTestSetup blocked $installer $true
if(Test-Path "$app\CodexAccounts.exe"){throw 'Installed despite backup failure'}
Remove-Item -LiteralPath "$data\Backups"
$handle = [IO.File]::OpenRead($installer)
try { Invoke-VaultTestSetup migration } finally { $handle.Dispose() }
if (!(Test-Path $link) -or (Get-ItemPropertyValue $reg DisplayVersion) -ne $version){throw 'Windows integration failed'}
if ((Get-ItemPropertyValue $key $value) -ne ('"' + $app + '\CodexAccounts.exe" --tray')){throw 'Startup migration failed'}
foreach ($file in Get-ChildItem -LiteralPath $Payload -File -Recurse) {
    $dest = $app + $file.FullName.Substring($Payload.Length)
    if ((Get-FileHash -LiteralPath $dest).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash){throw "Mismatch: $dest"}
}
$verify=Join-Path $root 'verify'
$p=Start-Process -FilePath "$app\CodexAccounts.exe" -ArgumentList @('--verify',('"' + $verify + '"')) -WindowStyle Hidden -Wait -PassThru
if($p.ExitCode -or !(Test-Path "$verify\result.txt") -or (Get-Content "$verify\result.txt" -First 1) -notmatch '^PASS:'){throw 'Installed app tests failed'}
Invoke-VaultTestSetup repair
Invoke-VaultTestSetup uninstall "$app\unins000.exe"
if ((Test-Path $link) -or (Test-Path $reg) -or (Test-Path "$app\CodexAccounts.exe") -or ((Get-ItemProperty -LiteralPath $key -ErrorAction SilentlyContinue).$value)){throw 'Uninstall failed'}
$copies = @(Get-ChildItem "$data\Backups" -Directory)
if ($copies.Count -ne 2){throw 'Wrong backup count'}
foreach ($folder in @($data) + $copies.FullName) {
    foreach ($name in $files){
        if ([IO.File]::ReadAllText("$folder\$name") -ne "synthetic-$name"){throw 'Data changed'}
    }
}
foreach ($folder in @($data) + $copies.FullName) {
    foreach ($name in $files){Remove-Item -LiteralPath "$folder\$name"}
}
foreach($folder in $copies){[IO.Directory]::Delete($folder.FullName)}
[IO.Directory]::Delete("$data\Backups")
[IO.Directory]::Delete($data)
Remove-Item -LiteralPath $key
Write-Output 'PASS: busy, failed backup, migration, startup, all payload hashes, installed app, repair, uninstall and data retention'
