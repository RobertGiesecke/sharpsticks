# Publishes the app for the system it runs on, with the editor and without, starts each once, and packs both.
# The page of the editor is the same for all systems, so it is built once (-PageOnly) and given to the others (-Page).
param(
    [Parameter(Mandatory)][string] $Version,
    # Such as win-x64. Native code is only built for the system and the processor that this runs on.
    [string] $Runtime,
    [string] $Page,
    [switch] $PageOnly,
    [string] $Output = 'artifacts/downloads'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Invoke-DotNet {
    & dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet $args failed ($LASTEXITCODE)" }
}

Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    $properties = @('-p:Configuration=Release', "-p:MinVerVersionOverride=$Version", '-p:ContinuousIntegrationBuild=true')
    New-Item -ItemType Directory -Force packages/local-feed, $Output | Out-Null
    $Output = (Resolve-Path $Output).Path
    if ($PageOnly) {
        Invoke-DotNet msbuild src/App '-t:Restore' @properties
        Invoke-DotNet msbuild src/App '-t:PublishEditor' '-p:TargetFramework=net11.0' "-p:PublishDir=$Output/" @properties
        if (!(Test-Path "$Output/editor/index.html")) { throw 'The page is not there' }
        return
    }
    if (!$Runtime) { throw 'Which -Runtime?' }
    if (!$Page -or !(Test-Path "$Page/index.html")) { throw "There is no page in '$Page'" }

    $work = Join-Path (Get-Location) "artifacts/app-$Runtime"
    $program = $Runtime.StartsWith('win') ? 'sharpsticks.exe' : 'sharpsticks'
    foreach ($name in 'sharpsticks', 'sharpsticks-noeditor') {
        $isSmall = $name -ne 'sharpsticks'
        $full = "$name-$Version-$Runtime"
        # What is unpacked is called the same in each version, so that a newer one takes its place.
        $folder = "$work/$full/$name"
        if (Test-Path "$work/$full") { Remove-Item -Recurse -Force "$work/$full" }
        Invoke-DotNet publish src/App -r $Runtime -f net11.0 -o $folder '-p:PublishEditor=false' "-p:WithoutEditor=$isSmall" '-p:CopyOutputSymbolsToPublishDirectory=true' @properties

        New-Item -ItemType Directory -Force "$work/symbols/$full" | Out-Null
        Get-ChildItem $folder -File | Where-Object Extension -In '.pdb', '.dbg' | Move-Item -Destination "$work/symbols/$full" -Force
        Get-ChildItem $folder -File -Filter *.xml | Remove-Item
        Copy-Item LICENSE $folder
        if (!$isSmall) { Copy-Item -Recurse $Page "$folder/editor" }

        # The only proof that it runs on this system. This profile needs no device, and "check" opens none.
        $answer = & "$folder/$program" check examples/profiles/keys-to-scroll-wheel.json 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { throw "$full doesn't run ($LASTEXITCODE): $answer" }
        Write-Host "$full says: $($answer.Trim())"
        # An exe for windows is not waited for, unless its output is read.
        $editor = & "$folder/$program" allow examples/profiles/keys-to-scroll-wheel.json 2>&1 | Out-String
        if ($LASTEXITCODE -ne 0) { throw "$full can't look for extensions ($LASTEXITCODE): $editor" }

        if ($Runtime.StartsWith('win')) {
            $archive = "$Output/$full.zip"
            if (Test-Path $archive) { Remove-Item $archive }
            [System.IO.Compression.ZipFile]::CreateFromDirectory("$work/$full", $archive, 'SmallestSize', $false)
        }
        else {
            # It keeps the right to be executed, which a .zip doesn't.
            $archive = "$Output/$full.tar.gz"
            & tar -czf $archive -C "$work/$full" $name
            if ($LASTEXITCODE -ne 0) { throw 'tar failed' }
        }
        Write-Host ('{0}: {1:n1} MB' -f (Split-Path $archive -Leaf), ((Get-Item $archive).Length / 1MB))
    }
}
finally { Pop-Location }
