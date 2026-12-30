# Local builds replace only the verified executable. Use package-release.ps1 for distribution.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'backend/SkyrimPreview.Desktop'
$output = Join-Path $project 'obj/local-preview'
$exe = Join-Path $output 'SkyrimPreview.exe'
$target = Join-Path $root 'SkyrimPreview.exe'

Push-Location (Join-Path $root 'frontend')
try {
    npm run build
    if ($LASTEXITCODE) { throw 'Frontend build failed' }
}
finally { Pop-Location }

dotnet publish $project -c Release -r win-x64 --self-contained true -o $output `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false
if ($LASTEXITCODE) { throw 'Desktop publish failed' }

$check = Start-Process -FilePath $exe -ArgumentList '--verify' -WindowStyle Hidden -Wait -PassThru
if ($check.ExitCode -ne 0) { throw 'Verification failed. Existing executable preserved.' }
if (Test-Path -LiteralPath $target) {
    [System.IO.File]::Replace($exe, $target, [System.Management.Automation.Language.NullString]::Value)
} else {
    Move-Item -LiteralPath $exe -Destination $target
}
Write-Host "Updated $target"
