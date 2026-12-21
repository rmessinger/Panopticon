<#
.SYNOPSIS
    Combined Windows D3D11 run for X2-01 (native memory) and X2-02 (allocation owners).

.DESCRIPTION
    Runs the MassBattleCapacityProbe scenario of Panopticon.Tools.TestHarness once and
    collects, in one session:

      - X2-01 native evidence: memory-samples.csv, one row every -SampleIntervalSeconds
        with WorkingSet64, PrivateMemorySize64, PagedMemorySize64, and best-effort GPU
        process memory (Dedicated and Shared Usage counters). Empty GPU columns mean the
        counters were unavailable.
      - X2-02 owner evidence: alloc.nettrace from dotnet-trace with GC and
        GCSampledObjectAllocationHigh keywords (0x200001), so allocation stacks are
        recorded. Open alloc.nettrace in PerfView (Memory > GC Heap Alloc Ignore Free
        (Coarse Sampling)) or another nettrace analyzer. Group allocation stacks by caller
        and look for ModelInstance, ModelMeshInstance, ModelMeshPartInstance,
        ConstantBuffer`1, ResourceSet, and ParticleSystem.

    The probe runs with a 9000-frame budget by default. The probe report is written to
    probe-report.json in the output directory.

.PARAMETER GeneratorsPath
    Generals install directory. Exported to the child as CNC_GENERALS_PATH. Defaults to
    $env:CNC_GENERALS_PATH. Required.

.PARAMETER OutputDir
    Output directory. Defaults to ./x2-02-windows-<yyyyMMdd-HHmmss>.

.PARAMETER FrameBudget
    Value for MassBattleCapacityProbeFrameBudget. Default 9000.

.PARAMETER SampleIntervalSeconds
    Seconds between memory samples. Default 5.

.PARAMETER Configuration
    Build configuration. Default Release.

.PARAMETER SkipBuild
    Skip "dotnet build"; the existing built TestHarness is used.

.PARAMETER SkipTrace
    Run the probe directly (no dotnet-trace, no alloc.nettrace). Memory sampling still runs.

.PARAMETER ScreenshotPath
    Optional screenshot file. Passed to the probe as MassBattleCapacityProbeScreenshotPath.
    The probe captures it only after the measured interval ends, because capture calls
    WaitForIdle and can mask the defect. No capture happens during sampling.

.PARAMETER ProfileScale
    Factor applied to the committed capacity-probe profile to produce profile-metric.json.
    Default 0.3048 (feet to metres). The committed profile uses legacy feet coordinates;
    on current main (after the H2b metric-core cutover) the probe fails to deploy units
    ("airfield anchor ... is outside the map", 0 units spawned) with the unscaled profile.
    Set 1 to disable scaling. Drop this parameter once the committed profile is fixed.
    Scaled fields: each side's zone x/y/width/height, each airfieldAnchors x/y,
    capacity.minPitch, and reachability.arrivalRadius.

.INPUTS
    None.

.OUTPUTS
    None. The script exits with the probe's exit code.

.NOTES
    Prerequisites:
      - .NET SDK on PATH (dotnet).
      - dotnet-trace on PATH unless -SkipTrace:
            dotnet tool install --global dotnet-trace
      - dotnet-gcdump is optional and not used.
      - Windows with a D3D11 GPU. PowerShell 7 or Windows PowerShell 5.1.
      - Generals install with CNC_GENERALS_PATH or -GeneratorsPath.

    Outputs (in OutputDir):
      - testharness-config.json      config passed to the probe via --config
      - profile-metric.json          scaled capacity-probe profile (see -ProfileScale)
      - probe-report.json            probe report (MassBattleCapacityProbeReportPath)
      - alloc.nettrace               allocation trace (omitted with -SkipTrace)
      - memory-samples.csv           X2-01 native memory samples
      - probe-stdout.log / probe-stderr.log
      - summary.txt                  exit code, peak and final memory, git rev, environment
      - screenshot (only with -ScreenshotPath)

    Exit codes: the probe's exit code. Exit 5 comes from the pre-existing "no aircraft
    completed a second sortie" check. It is expected on Linux and is treated as a
    recorded result, not a script failure. The script records the launcher's exit code
    (dotnet-trace when tracing).

    Known issue: the committed profile src/Panopticon.Tools.TestHarness/mass-battle-deepdivide-capacity-probe.json
    uses legacy feet coordinates. On current main (after the H2b metric-core cutover) the
    probe fails to deploy ("airfield anchor ... is outside the map", 0 units spawned). This
    script handles it by writing profile-metric.json scaled by -ProfileScale and pointing
    MassBattleCapacityProbeProfilePath at it. The profile itself needs a separate fix.

    Screenshot note: -ScreenshotPath is captured after the measured interval ends.
    Capture calls WaitForIdle and can mask the defect, so it is never taken during sampling.

    The GC heap column is omitted: it is not cheaply reachable from this script.

.EXAMPLE
    pwsh -File scripts\x2-windows-probe.ps1 -GeneratorsPath 'C:\Games\Command and Conquer Generals Zero Hour'

.EXAMPLE
    pwsh -File scripts\x2-windows-probe.ps1 -GeneratorsPath $env:CNC_GENERALS_PATH -SkipTrace -ScreenshotPath .\probe.png
#>
[CmdletBinding()]
param(
    [string]$GeneratorsPath = $env:CNC_GENERALS_PATH,
    [string]$OutputDir,
    [int]$FrameBudget = 9000,
    [int]$SampleIntervalSeconds = 5,
    [string]$Configuration = 'Release',
    [switch]$SkipBuild,
    [switch]$SkipTrace,
    [string]$ScreenshotPath,
    [double]$ProfileScale = 0.3048
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$invariant = [System.Globalization.CultureInfo]::InvariantCulture
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)

function Format-ProcessArgument([string]$Value) {
    if ($Value -match '[\s"]') {
        return '"' + ($Value -replace '"', '\"') + '"'
    }
    return $Value
}

# ---- Required inputs -------------------------------------------------------

if ([string]::IsNullOrWhiteSpace($GeneratorsPath)) {
    throw 'GeneratorsPath is required. Pass -GeneratorsPath or set CNC_GENERALS_PATH.'
}
if (-not (Test-Path -LiteralPath $GeneratorsPath -PathType Container)) {
    throw "GeneratorsPath does not exist or is not a directory: $GeneratorsPath"
}
$GeneratorsPath = (Resolve-Path -LiteralPath $GeneratorsPath).Path

# ---- Tools -----------------------------------------------------------------

$dotnetCmd = Get-Command dotnet -ErrorAction SilentlyContinue
if (-not $dotnetCmd) {
    throw 'dotnet was not found on PATH. Install the .NET SDK.'
}
$dotnetExe = $dotnetCmd.Source

$traceTool = $null
if (-not $SkipTrace) {
    $traceCmd = Get-Command dotnet-trace -ErrorAction SilentlyContinue
    if (-not $traceCmd) {
        Write-Host 'dotnet-trace was not found on PATH. Install it with:'
        Write-Host '    dotnet tool install --global dotnet-trace'
        Write-Host 'Or rerun with -SkipTrace to skip allocation stacks.'
        throw 'dotnet-trace is required unless -SkipTrace is given.'
    }
    $traceTool = $traceCmd.Source
}

if (Get-Command dotnet-gcdump -ErrorAction SilentlyContinue) {
    Write-Host 'dotnet-gcdump: found (optional, not used by this script).'
} else {
    Write-Host 'dotnet-gcdump: not found (optional, not used by this script).'
}

# ---- Paths -----------------------------------------------------------------

$repoRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $repoRoot 'src/Panopticon.Tools.TestHarness/Panopticon.Tools.TestHarness.csproj'

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path (Get-Location).Path ('x2-02-windows-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
}
New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = (Resolve-Path -LiteralPath $OutputDir).Path

# ---- Build -----------------------------------------------------------------

Push-Location $repoRoot
try {
    if (-not $SkipBuild) {
        & $dotnetExe build $project -c $Configuration
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet build failed with exit code $LASTEXITCODE."
        }
    }

    $dllOutput = & $dotnetExe msbuild $project -nologo "-property:Configuration=$Configuration" -getProperty:TargetPath
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet msbuild could not resolve TargetPath (exit code $LASTEXITCODE)."
    }
    $dll = ([string](@($dllOutput) | Select-Object -Last 1)).Trim()
} finally {
    Pop-Location
}

if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
    throw "Built TestHarness not found: $dll"
}

# ---- Metric profile (see -ProfileScale) -----------------------------------

$dllDir = Split-Path -Parent $dll
$profileSource = Join-Path $dllDir 'mass-battle-deepdivide-capacity-probe.json'
if (-not (Test-Path -LiteralPath $profileSource -PathType Leaf)) {
    $profileSource = Join-Path $repoRoot 'src/Panopticon.Tools.TestHarness/mass-battle-deepdivide-capacity-probe.json'
}

$profile = Get-Content -Raw -LiteralPath $profileSource | ConvertFrom-Json
$scale = $ProfileScale
foreach ($side in $profile.sides) {
    $side.zone.x = [double]$side.zone.x * $scale
    $side.zone.y = [double]$side.zone.y * $scale
    $side.zone.width = [double]$side.zone.width * $scale
    $side.zone.height = [double]$side.zone.height * $scale
    foreach ($anchor in $side.airfieldAnchors) {
        $anchor.x = [double]$anchor.x * $scale
        $anchor.y = [double]$anchor.y * $scale
    }
}
$profile.capacity.minPitch = [double]$profile.capacity.minPitch * $scale
$profile.reachability.arrivalRadius = [double]$profile.reachability.arrivalRadius * $scale

$profilePath = Join-Path $OutputDir 'profile-metric.json'
[System.IO.File]::WriteAllText($profilePath, ($profile | ConvertTo-Json -Depth 32), $utf8NoBom)

# ---- Config ----------------------------------------------------------------

$reportPath = Join-Path $OutputDir 'probe-report.json'
$configPath = Join-Path $OutputDir 'testharness-config.json'

$config = [ordered]@{
    Scenario                           = 'MassBattleCapacityProbe'
    Headless                           = $true
    MassBattleCapacityProbeFrameBudget = $FrameBudget
    MassBattleCapacityProbeReportPath  = $reportPath
    MassBattleCapacityProbeProfilePath = $profilePath
}

$screenshotFull = $null
if (-not [string]::IsNullOrWhiteSpace($ScreenshotPath)) {
    $screenshotFull = [System.IO.Path]::GetFullPath([System.IO.Path]::Combine((Get-Location).Path, $ScreenshotPath))
    $shotDir = Split-Path -Parent $screenshotFull
    New-Item -ItemType Directory -Force -Path $shotDir | Out-Null
    $config['MassBattleCapacityProbeScreenshotPath'] = $screenshotFull
}

[System.IO.File]::WriteAllText($configPath, ($config | ConvertTo-Json -Depth 8), $utf8NoBom)

# ---- Launch ----------------------------------------------------------------

$env:CNC_GENERALS_PATH = $GeneratorsPath

$harnessArgs = @('--headless', '--built-in-scenario', 'MassBattleCapacityProbe', '--config', $configPath)
$stdoutPath = Join-Path $OutputDir 'probe-stdout.log'
$stderrPath = Join-Path $OutputDir 'probe-stderr.log'
$allocPath = Join-Path $OutputDir 'alloc.nettrace'

if ($SkipTrace) {
    $launchFile = $dotnetExe
    $launchArgs = @('exec', $dll) + $harnessArgs
} else {
    $launchFile = $traceTool
    $launchArgs = @(
        'collect',
        '--providers', 'Microsoft-Windows-DotNETRuntime:0x200001:5',
        '--output', $allocPath,
        '--',
        'dotnet', 'exec', $dll
    ) + $harnessArgs
}

$formattedArgs = @($launchArgs | ForEach-Object { Format-ProcessArgument $_ })
$launcher = Start-Process -FilePath $launchFile -ArgumentList $formattedArgs -PassThru -NoNewWindow `
    -RedirectStandardOutput $stdoutPath -RedirectStandardError $stderrPath

# Locate the TestHarness process. Without tracing it is the launcher itself. With
# tracing it is the "dotnet exec" child of dotnet-trace; skip dotnet-trace's own command line.
$targetPid = $null
if ($SkipTrace) {
    $targetPid = $launcher.Id
} else {
    while ((-not $targetPid) -and (-not $launcher.HasExited)) {
        Start-Sleep -Milliseconds 500
        $match = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue |
            Where-Object { $_.CommandLine -and ($_.CommandLine -like '*Panopticon.Tools.TestHarness.dll*') -and ($_.CommandLine -notlike '*dotnet-trace*') } |
            Select-Object -First 1
        if ($match) {
            $targetPid = [int]$match.ProcessId
        }
    }
}

# ---- Sampling (X2-01 native evidence) --------------------------------------
# No screenshots and no GPU-idling calls during sampling. Get-Counter reads counters only.

$csvPath = Join-Path $OutputDir 'memory-samples.csv'
'timestamp,elapsed_s,working_set_bytes,private_bytes,paged_bytes,gpu_dedicated_bytes,gpu_shared_bytes' |
    Set-Content -LiteralPath $csvPath -Encoding ASCII

$sampleCount = 0
$peakWorkingSet = [long]0
$peakPrivate = [long]0
$finalWorkingSet = $null
$finalPrivate = $null
$sampler = [System.Diagnostics.Stopwatch]::StartNew()

if ($targetPid) {
    while ($true) {
        $proc = $null
        try {
            $proc = Get-Process -Id $targetPid -ErrorAction Stop
        } catch {
            $proc = $null
        }
        if ($null -eq $proc) {
            break
        }

        $ws = [long]$proc.WorkingSet64
        $priv = [long]$proc.PrivateMemorySize64
        $paged = [long]$proc.PagedMemorySize64

        $gpuDed = ''
        $gpuShr = ''
        try {
            $counterPaths = @(
                "\GPU Process Memory(pid_$targetPid*)\Dedicated Usage",
                "\GPU Process Memory(pid_$targetPid*)\Shared Usage"
            )
            $gpu = Get-Counter -Counter $counterPaths -ErrorAction Stop
            $dedTotal = 0.0
            $shrTotal = 0.0
            $dedFound = $false
            $shrFound = $false
            foreach ($sample in $gpu.CounterSamples) {
                if ($sample.Path -like '*dedicated usage') {
                    $dedTotal += [double]$sample.CookedValue
                    $dedFound = $true
                } elseif ($sample.Path -like '*shared usage') {
                    $shrTotal += [double]$sample.CookedValue
                    $shrFound = $true
                }
            }
            if ($dedFound) { $gpuDed = [string][long]$dedTotal }
            if ($shrFound) { $gpuShr = [string][long]$shrTotal }
        } catch {
            $gpuDed = ''
            $gpuShr = ''
        }

        $elapsed = $sampler.Elapsed.TotalSeconds.ToString('F2', $invariant)
        $row = '{0},{1},{2},{3},{4},{5},{6}' -f (Get-Date).ToString('o'), $elapsed, $ws, $priv, $paged, $gpuDed, $gpuShr
        Add-Content -LiteralPath $csvPath -Value $row -Encoding ASCII

        $sampleCount++
        if ($ws -gt $peakWorkingSet) { $peakWorkingSet = $ws }
        if ($priv -gt $peakPrivate) { $peakPrivate = $priv }
        $finalWorkingSet = $ws
        $finalPrivate = $priv

        Start-Sleep -Seconds $SampleIntervalSeconds
    }
} else {
    Write-Warning 'TestHarness process was not found before the launcher exited; no memory samples were taken.'
}

# ---- Wait for the probe and record its exit code ----------------------------

$launcher.WaitForExit()
$exitCode = [int]$launcher.ExitCode

if ($exitCode -eq 5) {
    Write-Host 'Probe exited with code 5 (pre-existing sortie check; environmental on Linux). Recorded, not treated as a script failure.'
}

# ---- Summary ---------------------------------------------------------------

$gitRev = 'unknown'
try {
    $gitRev = (& git -C $repoRoot rev-parse HEAD 2>$null | Select-Object -Last 1).Trim()
} catch {
    $gitRev = 'unknown'
}

$dotnetVersion = 'unknown'
try {
    $dotnetVersion = (& $dotnetExe --version | Select-Object -Last 1).Trim()
} catch {
    $dotnetVersion = 'unknown'
}

$osDescription = [System.Environment]::OSVersion.VersionString
try {
    $osDescription = (Get-CimInstance Win32_OperatingSystem).Caption
} catch {
    $osDescription = [System.Environment]::OSVersion.VersionString
}

$reportExists = Test-Path -LiteralPath $reportPath -PathType Leaf
$artifacts = @(Get-ChildItem -LiteralPath $OutputDir -File | Sort-Object Name | ForEach-Object { $_.Name })

$summaryLines = @(
    'X2-02 Windows probe summary',
    "generated: $((Get-Date).ToString('o'))",
    "exit_code: $exitCode",
    ('peak_working_set_mb: {0}' -f ([math]::Round($peakWorkingSet / 1MB, 1)).ToString($invariant)),
    ('final_working_set_mb: {0}' -f $(if ($null -ne $finalWorkingSet) { ([math]::Round($finalWorkingSet / 1MB, 1)).ToString($invariant) } else { 'n/a' })),
    ('peak_private_bytes_mb: {0}' -f ([math]::Round($peakPrivate / 1MB, 1)).ToString($invariant)),
    ('final_private_bytes_mb: {0}' -f $(if ($null -ne $finalPrivate) { ([math]::Round($finalPrivate / 1MB, 1)).ToString($invariant) } else { 'n/a' })),
    "sample_count: $sampleCount",
    "sample_interval_seconds: $SampleIntervalSeconds",
    "git_rev: $gitRev",
    "dotnet_version: $dotnetVersion",
    "os: $osDescription",
    "configuration: $Configuration",
    "frame_budget: $FrameBudget",
    "profile_scale: $ProfileScale",
    "trace: $(if ($SkipTrace) { 'skipped' } else { 'alloc.nettrace' })",
    "probe_report: $reportPath (present: $reportExists)",
    'artifacts:'
)
$summaryLines += @($artifacts | ForEach-Object { "  - $_" })
if ($screenshotFull) {
    $summaryLines += "screenshot_requested: $screenshotFull (captured after the measured interval)"
}

[System.IO.File]::WriteAllLines((Join-Path $OutputDir 'summary.txt'), [string[]]$summaryLines, $utf8NoBom)
$summaryLines | ForEach-Object { Write-Host $_ }

exit $exitCode
