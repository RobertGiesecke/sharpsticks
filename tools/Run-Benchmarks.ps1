<#
.SYNOPSIS
    Measures Runtime.ProcessFrame cost under JIT and NativeAOT.

.DESCRIPTION
    Builds src/Benchmarks once per mode, runs every scenario in -Runs separate
    processes (a JIT process can settle on different optimized code each start)
    and merges them into <OutputDirectory>/<Label>-<mode>.json. Compare two
    labels with -Compare, e.g. a baseline taken before a refactor against one
    after it; the noise column is how far the per-process medians spread.

.EXAMPLE
    ./tools/Run-Benchmarks.ps1 -Label baseline
    ./tools/Run-Benchmarks.ps1 -Label sources
    ./tools/Run-Benchmarks.ps1 -Compare baseline, sources
#>
param(
    [string] $Label,
    [ValidateSet('jit', 'aot')][string[]] $Mode = @('jit', 'aot'),
    [string[]] $Scenario = @(),
    [int] $Samples = 21,
    [int] $SampleMs = 100,
    [int] $WarmupMs = 2000,
    [int] $Runs = 3,
    # Pin to one logical processor (fewer migrations, steadier numbers). Omit to let the OS schedule.
    [Nullable[int]] $Core,
    [string] $OutputDirectory = 'artifacts/bench',
    # Two labels: compares <first>-<mode>.json against <second>-<mode>.json for each mode.
    [string[]] $Compare
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Invoke-Checked {
    & $args[0] @($args | Select-Object -Skip 1)
    if ($LASTEXITCODE -ne 0) { throw "$($args[0]) $($args[1..($args.Count - 1)]) failed ($LASTEXITCODE)" }
}

Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $project = 'src/Benchmarks/Benchmarks.csproj'
    $jitExe = 'src/Benchmarks/bin/Release/net11.0/SharpSticks.Benchmarks'
    $aotDirectory = Join-Path $OutputDirectory 'build-aot'
    $aotExe = Join-Path $aotDirectory 'SharpSticks.Benchmarks'

    if ($Compare) {
        $Compare = @($Compare | ForEach-Object { $_ -split ',' } | Where-Object { $_ })
        if ($Compare.Count -ne 2) { throw '-Compare takes exactly two labels: baseline, candidate' }
        Invoke-Checked dotnet build $project -c Release -v:quiet -nologo
        foreach ($m in $Mode) {
            $baseline = Join-Path $OutputDirectory "$($Compare[0])-$m.json"
            $candidate = Join-Path $OutputDirectory "$($Compare[1])-$m.json"
            if (!(Test-Path $baseline) -or !(Test-Path $candidate)) {
                Write-Warning "Skipping ${m}: $baseline or $candidate is missing"
                continue
            }
            Invoke-Checked $jitExe compare $baseline $candidate
            Write-Host ''
        }
        return
    }

    if (!$Label) {
        $Label = git rev-parse --short HEAD
        if (git status --porcelain --untracked-files=no) { $Label += '-dirty' }
    }

    $runArgs = @('run', '--samples', $Samples, '--sample-ms', $SampleMs, '--warmup-ms', $WarmupMs)
    foreach ($s in $Scenario) { $runArgs += @('--scenario', $s) }
    if ($null -ne $Core) { $runArgs += @('--core', $Core) }

    foreach ($m in $Mode) {
        if ($m -eq 'jit') {
            Invoke-Checked dotnet build $project -c Release -v:quiet -nologo
            $exe = $jitExe
        }
        else {
            $rid = [System.Runtime.InteropServices.RuntimeInformation]::RuntimeIdentifier
            Invoke-Checked dotnet publish $project -c Release -f net11.0 -r $rid -o $aotDirectory -v:quiet -nologo
            $exe = $aotExe
        }

        $runFiles = @()
        for ($run = 1; $run -le $Runs; $run++) {
            $runFile = Join-Path $OutputDirectory "runs/$Label-$m-$run.json"
            Invoke-Checked $exe @runArgs --label "$Label" --out $runFile
            $runFiles += $runFile
        }
        Invoke-Checked $exe merge (Join-Path $OutputDirectory "$Label-$m.json") @runFiles
        Write-Host ''
    }
}
finally { Pop-Location }
