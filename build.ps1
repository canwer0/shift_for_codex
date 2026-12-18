$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet publish .\Orbit\Orbit.csproj -c Release -p:UseSharedCompilation=false -o .\marketplace\plugins\shift\bin
    if ($LASTEXITCODE -ne 0) { throw 'Ошибка сборки Shift.' }
    $test = Start-Process -FilePath .\marketplace\plugins\shift\bin\Shift.exe -ArgumentList '--test' -Wait -WindowStyle Hidden -PassThru
    if ($test.ExitCode -ne 0) { throw "Ошибка теста $($test.ExitCode)" }
    Write-Host 'Shift.exe собран. Проверки пройдены.'
} finally { Pop-Location }
