[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    $project = [xml](Get-Content -Raw -LiteralPath 'Orbit\Orbit.csproj')
    $version = $project.Project.PropertyGroup.Version
    $plugin = Get-Content -Raw -Encoding UTF8 -LiteralPath 'marketplace\plugins\shift\plugin.json' | ConvertFrom-Json
    if ($version -ne $plugin.version) { throw 'Project and plugin versions differ.' }

    $out = Join-Path $PSScriptRoot "artifacts\$version"
    $exe = Join-Path $out 'Shift.exe'
    $zip = Join-Path $out 'Shift-for-Codex-win-x64.zip'
    dotnet publish .\Orbit\Orbit.csproj -c Release -r win-x64 --self-contained true -o $out `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true -p:UseSharedCompilation=false -p:DebugType=None
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    $test = Start-Process -FilePath $exe -ArgumentList '--test' -WindowStyle Hidden -Wait -PassThru
    if ($test.ExitCode -ne 0) { throw "Shift tests failed ($($test.ExitCode))." }

    # Include only the installer, documentation and the files used by Codex.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $files = @(
        'install.ps1'
        'README.md'
        'preview.png'
        'preview-compact.png'
        'preview-settings.png'
        'marketplace/.agents/plugins/marketplace.json'
        'marketplace/plugins/shift/plugin.json'
        'marketplace/plugins/shift/hooks/hooks.json'
        'marketplace/plugins/shift/skills/shift-panel/SKILL.md'
    )
    $stream = [IO.File]::Create($zip)
    try {
        $archive = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($file in $files) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, (Join-Path $PSScriptRoot $file), $file)
            }
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $exe,
                'marketplace/plugins/shift/bin/Shift.exe', [IO.Compression.CompressionLevel]::NoCompression)
        } finally { $archive.Dispose() }
    } finally { $stream.Dispose() }

    Get-FileHash -LiteralPath $exe,$zip -Algorithm SHA256 | ForEach-Object {
        '{0}  {1}' -f $_.Hash.ToLowerInvariant(), (Split-Path -Leaf $_.Path)
    } | Set-Content -LiteralPath (Join-Path $out 'SHA256SUMS.txt') -Encoding ASCII
    Write-Host "Shift $version ready in $out"
} finally { Pop-Location }
