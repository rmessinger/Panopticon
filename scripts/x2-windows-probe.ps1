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

    The probe runs with a 9000-frame budget by default. The probe uses the default
    capacity-probe profile embedded beside the TestHarness DLL. The probe report is written
    to probe-report.json in the output directory.

.PARAMETER GamePath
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

.INPUTS
    None.

.OUTPUTS
    None. The script exits with the probe's exit code (see Exit codes).

.NOTES
    Prerequisites:
      - .NET SDK on PATH (dotnet).
      - dotnet-trace on PATH unless -SkipTrace:
            dotnet tool install --global dotnet-trace
      - dotnet-gcdump is optional and not used.
      - Windows with a D3D11 GPU. PowerShell 7 or Windows PowerShell 5.1.
      - Generals install with CNC_GENERALS_PATH or -GamePath.

    Outputs (in OutputDir):
      - testharness-config.json      config passed to the probe via --config
      - probe-report.json            probe report (MassBattleCapacityProbeReportPath)
      - alloc.nettrace               allocation trace (omitted with -SkipTrace)
      - memory-samples.csv           X2-01 native memory samples
      - probe-stdout.log / probe-stderr.log
      - summary.txt                  exit code and its source, peak and final memory, git rev,
                                     environment
      - screenshot (only with -ScreenshotPath)

    Exit codes: the probe's exit code. Exit 5 comes from the pre-existing "no aircraft
    completed a second sortie" check. It is expected on Linux and is treated as a
    recorded result, not a script failure.

    Exit code source:
      - Without tracing: the launcher's exit code, which is the TestHarness process itself
        (summary.txt: exit_code_source: launcher).
      - With tracing: the exit code of the TestHarness child started by dotnet-trace. The
        script holds the child's Process object while sampling, so ExitCode stays readable
        after exit. dotnet-trace's own exit code is not used (summary.txt:
        exit_code_source: harness-process).
      - If the child's exit code cannot be read, summary.txt records exit_code: unknown and
        the script exits 1 (summary.txt: exit_code_source: unknown).
      The launcher's exit code is always recorded as launcher_exit_code in summary.txt.

    Screenshot note: -ScreenshotPath is captured after the measured interval ends.
    Capture calls WaitForIdle and can mask the defect, so it is never taken during sampling.

    The GC heap column is omitted: it is not cheaply reachable from this script.

    Windows handoff:
      1. Install the prerequisites above and set CNC_GENERALS_PATH, or pass -GamePath.
      2. Run from the repository root:
             pwsh -File scripts\x2-windows-probe.ps1 -GamePath '<install dir>'
      3. Copy the entire output directory (default ./x2-02-windows-<yyyyMMdd-HHmmss>) to the
         results share:
             \\duchessa\share\Network Storage\Transfer\panopticon\x2-windows-probe\<yyyyMMdd-HHmmss>-<shortsha>\
         <shortsha> is the short git SHA from git_rev in summary.txt. Copy all files, including
         alloc.nettrace, memory-samples.csv, probe-report.json, summary.txt, and the logs.
         On Linux the same folder is /mnt/pit2/Network Storage/Transfer/panopticon/x2-windows-probe/<yyyyMMdd-HHmmss>-<shortsha>/.

.EXAMPLE
    pwsh -File scripts\x2-windows-probe.ps1 -GamePath 'C:\Games\Command and Conquer Generals Zero Hour'

.EXAMPLE
    pwsh -File scripts\x2-windows-probe.ps1 -GamePath $env:CNC_GENERALS_PATH -SkipTrace -ScreenshotPath .\probe.png
#>
[CmdletBinding()]
param(
    [string]$GamePath = $env:CNC_GENERALS_PATH,
    [string]$OutputDir,
    [int]$FrameBudget = 9000,
    [int]$SampleIntervalSeconds = 5,
    [string]$Configuration = 'Release',
    [switch]$SkipBuild,
    [switch]$SkipTrace,
    [string]$ScreenshotPath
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

if ([string]::IsNullOrWhiteSpace($GamePath)) {
    throw 'GamePath is required. Pass -GamePath or set CNC_GENERALS_PATH.'
}
if (-not (Test-Path -LiteralPath $GamePath -PathType Container)) {
    throw "GamePath does not exist or is not a directory: $GamePath"
}
$GamePath = (Resolve-Path -LiteralPath $GamePath).Path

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

# ---- Config ----------------------------------------------------------------

$reportPath = Join-Path $OutputDir 'probe-report.json'
$configPath = Join-Path $OutputDir 'testharness-config.json'

$config = [ordered]@{
    Scenario                           = 'MassBattleCapacityProbe'
    Headless                           = $true
    MassBattleCapacityProbeFrameBudget = $FrameBudget
    MassBattleCapacityProbeReportPath  = $reportPath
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

$env:CNC_GENERALS_PATH = $GamePath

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
$harnessProcess = $null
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

        # Reading Handle opens the process handle now, so ExitCode is still readable after the
        # process exits. Keep the last Process object that succeeded for the exit code.
        try {
            $null = $proc.Handle
            $harnessProcess = $proc
        } catch {
            # Process exited between Get-Process and Handle; the previous object is kept.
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
$launcherExitCode = [int]$launcher.ExitCode

$exitCode = $null
$exitCodeSource = 'unknown'
if ($SkipTrace) {
    $exitCode = $launcherExitCode
    $exitCodeSource = 'launcher'
} elseif ($harnessProcess) {
    # dotnet-trace's exit code is not the probe's, so the TestHarness child's code is used.
    try {
        $harnessProcess.WaitForExit()
        $exitCode = [int]$harnessProcess.ExitCode
        $exitCodeSource = 'harness-process'
    } catch {
        $exitCode = $null
        $exitCodeSource = 'unknown'
    }
}

if ($null -eq $exitCode) {
    Write-Warning 'The probe exit code could not be read. summary.txt records exit_code: unknown; the script exits 1.'
} elseif ($exitCode -eq 5) {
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

$exitCodeText = if ($null -ne $exitCode) { [string]$exitCode } else { 'unknown' }
$reportExists = Test-Path -LiteralPath $reportPath -PathType Leaf
$artifacts = @(Get-ChildItem -LiteralPath $OutputDir -File | Sort-Object Name | ForEach-Object { $_.Name })

$summaryLines = @(
    'X2-02 Windows probe summary',
    "generated: $((Get-Date).ToString('o'))",
    "exit_code: $exitCodeText",
    "exit_code_source: $exitCodeSource",
    "launcher_exit_code: $launcherExitCode",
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

if ($null -eq $exitCode) {
    exit 1
}
exit $exitCode
