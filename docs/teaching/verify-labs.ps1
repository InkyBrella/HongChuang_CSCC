<#
.SYNOPSIS
    One-click environment check and automated verification script for HongChuang-Link OS Teaching Labs (Lab 1..3).
.DESCRIPTION
    Runs standalone zero-phone verification on any Windows or Linux (pwsh) host with .NET 10 SDK:
      1. Check .NET 10 SDK availability;
      2. Zero-warning build (-warnaserror) and full xUnit test suite (skipped when -SkipBuild is set);
      3. Lab 1 (--crash-enumerate) durability & crash-consistency check;
      4. Lab 2 (--key-tier) persistent key storage tier probe;
      5. Lab 1..3 shared benchmark suite (--run-benchmarks) JSON artifact validation.
#>
param(
    [int]$Rounds = 1,
    [string]$OutDir = "",
    [switch]$SkipBuild
)

$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path (Join-Path $PSScriptRoot "..") "..")).Path
$callerDir = (Get-Location).ProviderPath
if ([string]::IsNullOrWhiteSpace($OutDir)) {
    $OutDir = Join-Path $RepoRoot "lab-verify-out"
} elseif (-not [System.IO.Path]::IsPathRooted($OutDir)) {
    $OutDir = [System.IO.Path]::GetFullPath((Join-Path $callerDir $OutDir))
} else {
    $OutDir = [System.IO.Path]::GetFullPath($OutDir)
}

$runningOnWindows = ($env:OS -eq "Windows_NT") -or ($PSVersionTable.Platform -eq "Win32NT")

Write-Host "=== [1/5] Checking .NET 10 SDK ===" -ForegroundColor Cyan
$dotnetVersion = (& dotnet --version 2>&1 | Out-String).Trim()
if ($LASTEXITCODE -ne 0) {
    throw "No usable .NET SDK detected. Please install .NET 10 SDK first. Output: $dotnetVersion"
}
if ($dotnetVersion -notmatch '^(?<major>\d+)\.' -or [int]$Matches['major'] -lt 10) {
    throw "Detected .NET SDK '$dotnetVersion', but .NET 10 SDK (major >= 10) is required."
}
Write-Host "Detected .NET SDK: $dotnetVersion"

Push-Location $RepoRoot
try {
    if (-not $SkipBuild) {
        Write-Host "`n=== [2/5] Zero-warning build and xUnit test suite ===" -ForegroundColor Cyan
        if ($runningOnWindows) {
            & dotnet build windows/HongChuangLink.slnx -c Release -warnaserror
        } else {
            & dotnet build windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release -warnaserror
        }
        if ($LASTEXITCODE -ne 0) { throw "dotnet build failed (exit=$LASTEXITCODE)." }

        & dotnet test windows/HongChuangLink.Tests/HongChuangLink.Tests.csproj -c Release --no-build --logger "console;verbosity=minimal"
        if ($LASTEXITCODE -ne 0) { throw "dotnet test failed (exit=$LASTEXITCODE)." }
    } else {
        Write-Host "`n=== [2/5] SKIPPED (-SkipBuild) ===" -ForegroundColor Yellow
    }

    New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

    Write-Host "`n=== [3/5] Lab 1: Crash-state enumerator (--crash-enumerate) ===" -ForegroundColor Cyan
    $crashJsonPath = Join-Path $OutDir "lab1-crash.json"
    & dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release --no-build -- --crash-enumerate --json $crashJsonPath
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $crashJsonPath)) {
        throw "Lab 1 --crash-enumerate failed."
    }
    Write-Host "OK: generated $crashJsonPath"

    Write-Host "`n=== [4/5] Lab 2: Key storage tier probe (--key-tier) ===" -ForegroundColor Cyan
    & dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release --no-build -- --key-tier
    if ($LASTEXITCODE -ne 0) {
        throw "Lab 2 --key-tier failed."
    }

    Write-Host "`n=== [5/5] Lab 1..3: Shared benchmark suite (--run-benchmarks --rounds $Rounds) ===" -ForegroundColor Cyan
    $benchDir = Join-Path $OutDir "benchmarks"
    & dotnet run --project windows/HongChuangLink.Probe/HongChuangLink.Probe.csproj -c Release --no-build -- --run-benchmarks --out $benchDir --rounds $Rounds
    if ($LASTEXITCODE -ne 0) {
        throw "Benchmark suite --run-benchmarks failed."
    }

    $requiredFiles = @(
        "p5-e1-session-reuse-5rounds.json",
        "p5-e2-commit-intervals-5rounds.json",
        "p5-e3-crash-enumerate.json",
        "p5-e4-fault-recovery-5rounds.json",
        "p5-e5-share-and-io-5rounds.json",
        "p5-e8-ack-congestion-5rounds.json",
        "p5-e10-cross-plane-limiter-5rounds.json",
        "p5-e11-powerloss-resume-5rounds.json"
    )
    if ($runningOnWindows) {
        $requiredFiles += "p5-e7-decode-simd-5rounds.json"
    }

    foreach ($file in $requiredFiles) {
        $fullPath = Join-Path $benchDir $file
        if (-not (Test-Path $fullPath)) {
            throw "Missing expected benchmark output file: $fullPath"
        }
        $parsed = Get-Content -Path $fullPath -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -eq $parsed) {
            throw "Generated benchmark JSON is empty or invalid: $fullPath"
        }
    }

    Write-Host "`nALL LABS VERIFIED: Lab 1..3 checks passed. Output directory: $OutDir" -ForegroundColor Green
}
finally {
    Pop-Location
}
