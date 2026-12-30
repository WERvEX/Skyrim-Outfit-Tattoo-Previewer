param(
    [string]$Version = "0.2.2",
    [ValidateSet("Both", "Standard", "Standalone")]
    [string]$Target = "Both",
    [switch]$SkipFrontendBuild,
    [switch]$SkipVerify
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$cleanVersion = $Version.Trim()
if ($cleanVersion.StartsWith("v", [System.StringComparison]::OrdinalIgnoreCase)) {
    $cleanVersion = $cleanVersion.Substring(1)
}
if ([string]::IsNullOrWhiteSpace($cleanVersion)) {
    throw "Version cannot be empty."
}
$tagVersion = "v$cleanVersion"

$desktopProj = Join-Path $repoRoot "backend\SkyrimPreview.Desktop\SkyrimPreview.Desktop.csproj"
$frontendDir = Join-Path $repoRoot "frontend"
$wwwRootIndex = Join-Path $repoRoot "backend\SkyrimPreview.Server\wwwroot\index.html"
$publishRoot = Join-Path $repoRoot "publish"
$stagingRoot = Join-Path $publishRoot "_staging"

$rawNormalDir = Join-Path $stagingRoot "raw-normal"
$rawStandaloneDir = Join-Path $stagingRoot "raw-standalone"
$pkgNormalDir = Join-Path $stagingRoot "pkg-normal"
$pkgStandaloneDir = Join-Path $stagingRoot "pkg-standalone"
$emptyDotnetDir = Join-Path $stagingRoot "empty-dotnet-root"

$normalZip = Join-Path $publishRoot "Skyrim-Outfit-Tattoo-Previewer-$tagVersion-win-x64.zip"
$standaloneZip = Join-Path $publishRoot "Skyrim-Outfit-Tattoo-Previewer-$tagVersion-win-x64-standalone.zip"
$shaFile = Join-Path $publishRoot "Skyrim-Outfit-Tattoo-Previewer-$tagVersion-SHA256.txt"

function Invoke-VerifyProcess {
    param(
        [string]$ExePath,
        [string]$WorkingDirectory,
        [string]$Label,
        [bool]$IsolateDotnet
    )

    Write-Host "==> Verifying $Label ($ExePath --verify)..." -ForegroundColor Cyan
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $ExePath
    $psi.Arguments = "--verify"
    $psi.WorkingDirectory = $WorkingDirectory
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true

    if ($IsolateDotnet) {
        if (-not (Test-Path $emptyDotnetDir)) {
            New-Item -ItemType Directory -Path $emptyDotnetDir -Force | Out-Null
        }
        $psi.EnvironmentVariables["DOTNET_ROOT"] = $emptyDotnetDir
        $psi.EnvironmentVariables["DOTNET_ROOT(x86)"] = $emptyDotnetDir
        $psi.EnvironmentVariables["DOTNET_MULTILEVEL_LOOKUP"] = "0"
    }

    $proc = New-Object System.Diagnostics.Process
    $proc.StartInfo = $psi

    try {
        if (-not $proc.Start()) {
            throw "Failed to start $Label verification process."
        }
        $outTask = $proc.StandardOutput.ReadToEndAsync()
        $errTask = $proc.StandardError.ReadToEndAsync()

        if (-not $proc.WaitForExit(60000)) {
            try { $proc.Kill() } catch {}
            throw "$Label verification timed out after 60 seconds."
        }
        $proc.WaitForExit()

        $stdoutText = $outTask.GetAwaiter().GetResult()
        $stderrText = $errTask.GetAwaiter().GetResult()
        if (-not [string]::IsNullOrWhiteSpace($stdoutText)) {
            Write-Host $stdoutText.TrimEnd()
        }
        if (-not [string]::IsNullOrWhiteSpace($stderrText)) {
            Write-Host $stderrText.TrimEnd() -ForegroundColor Yellow
        }

        if ($proc.ExitCode -ne 0) {
            throw "$Label verification failed with exit code $($proc.ExitCode)."
        }

        foreach ($marker in @("NiflyOK=True", "SkiaOK=True", "WebView2LoaderOK=True", "EmbeddedAssetOK=True")) {
            if ($stdoutText -notmatch [regex]::Escape($marker)) {
                throw "$Label verification output missing expected marker: $marker"
            }
        }
    }
    finally {
        $proc.Dispose()
    }
}

try {
    if (Test-Path $stagingRoot) {
        Remove-Item -Path $stagingRoot -Recurse -Force
    }
    New-Item -ItemType Directory -Path $publishRoot -Force | Out-Null
    New-Item -ItemType Directory -Path $rawNormalDir, $rawStandaloneDir, $pkgNormalDir, $pkgStandaloneDir, $emptyDotnetDir -Force | Out-Null

    if (-not $SkipFrontendBuild) {
        Write-Host "==> Building frontend..." -ForegroundColor Cyan
        Push-Location $frontendDir
        try {
            & npm run build
            if ($LASTEXITCODE -ne 0) {
                throw "Frontend build failed with exit code $LASTEXITCODE."
            }
        }
        finally {
            Pop-Location
        }
    }

    if (-not (Test-Path $wwwRootIndex)) {
        throw "Frontend build output not found: $wwwRootIndex"
    }

    $sharedFiles = @("LICENSE", "README.md", "README.en.md")
    $buildStandard = ($Target -eq "Both" -or $Target -eq "Standard")
    $buildStandalone = ($Target -eq "Both" -or $Target -eq "Standalone")

    if ($buildStandard) {
        Write-Host "==> Publishing standard portable folder package ($tagVersion)..." -ForegroundColor Cyan
        & dotnet publish $desktopProj `
            -c Release -r win-x64 --self-contained false `
            -p:PublishSingleFile=false `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -p:Version=$cleanVersion `
            -o $rawNormalDir
        if ($LASTEXITCODE -ne 0) {
            throw "Standard publish failed with exit code $LASTEXITCODE."
        }

        Copy-Item -Path (Join-Path $rawNormalDir "*") -Destination $pkgNormalDir -Recurse -Force
        # Remove debug symbols, XML docs, and non-win-x64 native runtimes to keep the portable folder clean and compact.
        Get-ChildItem -Path $pkgNormalDir -Recurse -Include *.pdb, *.xml -File | Remove-Item -Force
        $runtimesDir = Join-Path $pkgNormalDir "runtimes"
        if (Test-Path $runtimesDir) {
            Get-ChildItem -Path $runtimesDir -Directory | Where-Object { $_.Name -ne "win-x64" } | Remove-Item -Recurse -Force
        }
        foreach ($file in $sharedFiles) {
            $src = Join-Path $repoRoot $file
            if (-not (Test-Path $src)) {
                throw "Required release file missing: $src"
            }
            Copy-Item -Path $src -Destination (Join-Path $pkgNormalDir $file) -Force
        }
    }

    if ($buildStandalone) {
        Write-Host "==> Publishing standalone (self-contained) single-file package ($tagVersion)..." -ForegroundColor Cyan
        & dotnet publish $desktopProj `
            -c Release -r win-x64 --self-contained true `
            -p:PublishSingleFile=true `
            -p:IncludeNativeLibrariesForSelfExtract=true `
            -p:EnableCompressionInSingleFile=true `
            -p:DebugType=none `
            -p:DebugSymbols=false `
            -p:Version=$cleanVersion `
            -o $rawStandaloneDir
        if ($LASTEXITCODE -ne 0) {
            throw "Standalone publish failed with exit code $LASTEXITCODE."
        }

        Copy-Item -Path (Join-Path $rawStandaloneDir "SkyrimPreview.exe") -Destination (Join-Path $pkgStandaloneDir "SkyrimPreview.exe") -Force
        foreach ($file in $sharedFiles) {
            $src = Join-Path $repoRoot $file
            if (-not (Test-Path $src)) {
                throw "Required release file missing: $src"
            }
            Copy-Item -Path $src -Destination (Join-Path $pkgStandaloneDir $file) -Force
        }
    }

    if (-not $SkipVerify) {
        if ($buildStandard) {
            Invoke-VerifyProcess -ExePath (Join-Path $pkgNormalDir "SkyrimPreview.exe") -WorkingDirectory $pkgNormalDir -Label "standard (portable)" -IsolateDotnet $false
        }
        if ($buildStandalone) {
            Invoke-VerifyProcess -ExePath (Join-Path $pkgStandaloneDir "SkyrimPreview.exe") -WorkingDirectory $pkgStandaloneDir -Label "standalone (isolated DOTNET_ROOT)" -IsolateDotnet $true
        }

        foreach ($dir in @($pkgNormalDir, $pkgStandaloneDir)) {
            $cacheInStage = Join-Path $dir "cache"
            if (Test-Path $cacheInStage) {
                Remove-Item -Path $cacheInStage -Recurse -Force
            }
            $logInStage = Join-Path $dir "crash.log"
            if (Test-Path $logInStage) {
                Remove-Item -Path $logInStage -Force
            }
        }
    }

    Write-Host "==> Creating release ZIP archive(s)..." -ForegroundColor Cyan
    if ($buildStandard) {
        if (Test-Path $normalZip) { Remove-Item -Path $normalZip -Force }
        Compress-Archive -Path (Join-Path $pkgNormalDir "*") -DestinationPath $normalZip -CompressionLevel Optimal -Force
    }
    if ($buildStandalone) {
        if (Test-Path $standaloneZip) { Remove-Item -Path $standaloneZip -Force }
        Compress-Archive -Path (Join-Path $pkgStandaloneDir "*") -DestinationPath $standaloneZip -CompressionLevel Optimal -Force
    }

    $shaLines = @()
    if (Test-Path $normalZip) {
        $normalZipItem = Get-Item $normalZip
        $normalHash = (Get-FileHash -Path $normalZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $shaLines += "$normalHash  $($normalZipItem.Name)"
    }
    if (Test-Path $standaloneZip) {
        $standaloneZipItem = Get-Item $standaloneZip
        $standaloneHash = (Get-FileHash -Path $standaloneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        $shaLines += "$standaloneHash  $($standaloneZipItem.Name)"
    }
    [System.IO.File]::WriteAllLines($shaFile, $shaLines, (New-Object System.Text.UTF8Encoding($false)))

    Write-Host ""
    Write-Host "Release package(s) ready ($tagVersion, Target=$Target):" -ForegroundColor Green
    if ($buildStandard) {
        $normalExeSize = (Get-Item (Join-Path $pkgNormalDir "SkyrimPreview.exe")).Length
        $normalZipItem = Get-Item $normalZip
        $normalHash = (Get-FileHash -Path $normalZip -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("  Standard   : {0} (exe: {1:N2} KB, zip: {2:N2} MB)" -f $normalZipItem.Name, ($normalExeSize / 1KB), ($normalZipItem.Length / 1MB))
        Write-Host ("    SHA256   : {0}" -f $normalHash)
    }
    if ($buildStandalone) {
        $standaloneExeSize = (Get-Item (Join-Path $pkgStandaloneDir "SkyrimPreview.exe")).Length
        $standaloneZipItem = Get-Item $standaloneZip
        $standaloneHash = (Get-FileHash -Path $standaloneZip -Algorithm SHA256).Hash.ToLowerInvariant()
        Write-Host ("  Standalone : {0} (exe: {1:N2} MB, zip: {2:N2} MB)" -f $standaloneZipItem.Name, ($standaloneExeSize / 1MB), ($standaloneZipItem.Length / 1MB))
        Write-Host ("    SHA256   : {0}" -f $standaloneHash)
    }
    Write-Host ("  Checksums  : {0}" -f $shaFile)
}
finally {
    if (Test-Path $stagingRoot) {
        Remove-Item -Path $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
