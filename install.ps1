$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath "$PSScriptRoot\marketplace\plugins\shift\bin\Shift.exe")) { & "$PSScriptRoot\build.ps1" }
$cli = Join-Path (Get-AppxPackage -Name OpenAI.Codex).InstallLocation 'app\resources\codex.exe'
& $cli plugin marketplace add "$PSScriptRoot\marketplace" --json
if ($LASTEXITCODE -ne 0) { throw 'Ошибка регистрации локального каталога Shift.' }
& $cli plugin add shift@orbit-local --json
if ($LASTEXITCODE -ne 0) { throw 'Ошибка установки Shift.' }
Write-Host 'В Codex откройте настройки Hooks и проверьте SessionStart у Shift.'
