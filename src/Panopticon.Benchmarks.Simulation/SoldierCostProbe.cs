using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Panopticon.Data.Sav;
using Panopticon.DataStructures;
using Panopticon.Logic.Object;
using Panopticon.Recording;

namespace Panopticon.Benchmarks.Simulation;

using AttackMoveAccessors = (
    Action<AIUpdate, Weapon, float> SearchAttackMoveTarget,
    Func<AIUpdate, GameObject, bool> IsAttackMoveCandidate);

using ProbeCounters = (long AllocatedBytes, int Gen0, int Gen1, int Gen2, double PauseMs);

using QuadtreeCounts = (int Entries, int Distinct, int Objects);

/// <summary>
/// `--soldier-cost` probe: reproduces the #883 stationary-soldier scale layout and records
/// per-frame timing, GC and allocation counters, retained memory, and target-acquisition cost.
/// Exit codes: 0 ok, 1 run failure, 2 usage or guardrail refusal.
/// </summary>
public static class SoldierCostProbe
{
    public const string Usage = """
        Usage: Panopticon.Benchmarks.Simulation --soldier-cost [options]
        Requires an installed Generals title.

        Options:
          --count <n>             Soldier count, 0 allowed; above 160000 needs operator approval (default 10000)
          --range <f>             VisionRange and AttackRange in world units (default 1200)
          --extent <f>            Density: remap each axis about the map centre by this factor (default 1.0)
          --seed <n>              Seed forwarded to the game start (default 1)
          --warmup-frames <n>     Frames stepped before measurement (default 5)
          --measured-frames <n>   Frames stepped under the recorder, at least 1 (default 30)
          --scan-samples <n>      Forced target-acquisition scans after measurement (default 64)
          --attack-move           Enable attack-move on every unit so measured frames include searches
          --hold-seconds <f>      Sleep after warm-up before measured frames, printing the process id (default 0)
          --attack-move-at <n>    Enable attack-move on every unit before measured frame n (0-based); -1 never (default -1)
          --state-hash <path>     Append one line per measured frame: first 16 hex chars of SHA-256 per logic chunk,
                                  then random and host sections. The skirmish settings tail of the game-state map chunk
                                  is digested separately as skirmishSettings because lobby code rewrites it at runtime.
                                  Adds per-frame serialization cost: frame timings in this run are not valid for performance.
          --state-dump <dir>      Write raw bytes of every chunk, random and host section per frame in --dump-frames
                                  as frame-<n>-<name>.bin. Implies the per-frame hashing path.
          --dump-frames <a>-<b>   Inclusive host frame range for --state-dump (default: every measured frame)
          --move-probe            After all timing, move every unit by (+3, +3, 0) and print quadtree stage=moved
          --outcomes              After measured frames and before forced scans, record survival and raw weapon targets
          --awareness-cell <f>    AttackAwarenessGrid cell size in world units, set before the game is created (default 128)
          --awareness-timing      Time attack-grid searches and maintenance over the measured frames (default off)
          --save <path>           Write one full save after the measured frames and report its size and write time (default off)
          --json <path>           JSON report destination
          --help                  Print this usage
        """;

    private const int MaxApprovedCount = 160000;

    private const int MinScanCount = 64;

    private const long GiB = 1024L * 1024 * 1024;

    private const long MiB = 1024L * 1024;

    private const long RequiredBaseBytes = 17 * GiB;

    private const long RequiredBytesPerSoldier = MiB / 4;

    private const string GameStateMapChunk = "CHUNK_GameStateMap";

    private const string SkirmishSettingsName = "skirmishSettings";

    private const string FirstUnitDefinition = "AmericaInfantryRanger";

    private const string SecondUnitDefinition = "ChinaInfantryRedguard";

    private static readonly string[] ValueOptions =
    [
        "--count", "--range", "--extent", "--seed", "--warmup-frames", "--measured-frames",
        "--scan-samples", "--hold-seconds", "--json", "--attack-move-at", "--state-hash", "--state-dump", "--dump-frames",
        "--awareness-cell", "--save",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static readonly Dictionary<Type, AttackMoveAccessors> AccessorCache = [];

    private static readonly PropertyInfo WeaponCurrentTargetProperty = typeof(Weapon).GetProperty(
        "CurrentTarget",
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    private static readonly FieldInfo WeaponTargetTypeField = WeaponCurrentTargetProperty.PropertyType.GetField(
        "TargetType",
        BindingFlags.Instance | BindingFlags.Public)!;

    private static readonly FieldInfo WeaponTargetObjectIdField = WeaponCurrentTargetProperty.PropertyType.GetField(
        "TargetObjectId",
        BindingFlags.Instance | BindingFlags.Public)!;

    public static int Run(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

        SoldierCostProbeOptions? options;
        try
        {
            options = ParseOptions(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }

        if (options is null)
        {
            Console.Out.WriteLine(Usage);
            return 0;
        }

        if (options.Count > MaxApprovedCount)
        {
            Console.Error.WriteLine(
                $"Count {options.Count} is above {MaxApprovedCount}; operator approval is required before running it. Nothing was spawned.");
            return 2;
        }

        if (!TryCheckMemory(options.Count, out var memoryError))
        {
            Console.Error.WriteLine(memoryError);
            return 2;
        }

        try
        {
            Execute(options);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"soldier-cost failed: {ex.GetType().Name}: {ex.Message}");
            return 1;
        }
    }

    internal static SoldierCostProbeOptions? ParseOptions(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new SoldierCostProbeOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var option = args[i];
            if (option == "--help")
            {
                return null;
            }

            if (option == "--attack-move")
            {
                options = options with { AttackMove = true };
                continue;
            }

            if (option == "--move-probe")
            {
                options = options with { MoveProbe = true };
                continue;
            }

            if (option == "--outcomes")
            {
                options = options with { Outcomes = true };
                continue;
            }

            if (option == "--awareness-timing")
            {
                options = options with { AwarenessTiming = true };
                continue;
            }

            if (!ValueOptions.Contains(option))
            {
                throw new ArgumentException($"Unknown option '{option}'.");
            }

            if (i + 1 >= args.Count || args[i + 1].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"Option '{option}' requires a value.");
            }

            var value = args[++i];
            options = option switch
            {
                "--count" => options with { Count = ParseInt(option, value) },
                "--range" => options with { Range = ParseFloat(option, value) },
                "--extent" => options with { Extent = ParseFloat(option, value) },
                "--seed" => options with { Seed = ParseUInt(option, value) },
                "--warmup-frames" => options with { WarmupFrames = ParseInt(option, value) },
                "--measured-frames" => options with { MeasuredFrames = ParseInt(option, value) },
                "--scan-samples" => options with { ScanSamples = ParseInt(option, value) },
                "--hold-seconds" => options with { HoldSeconds = ParseDouble(option, value) },
                "--json" => options with { JsonPath = value },
                "--attack-move-at" => options with { AttackMoveAt = ParseNonNegativeInt(option, value) },
                "--state-hash" => options with { StateHashPath = value },
                "--state-dump" => options with { StateDumpPath = value },
                "--dump-frames" => options with { DumpFrames = ParseFrameRange(option, value) },
                "--awareness-cell" => options with { AwarenessCellSize = ParseFloat(option, value) },
                "--save" => options with { SavePath = value },
                _ => throw new ArgumentException($"Unknown option '{option}'."),
            };
        }

        if (options.DumpFrames is not null && options.StateDumpPath is null)
        {
            throw new ArgumentException("Option '--dump-frames' requires --state-dump.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(options.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(options.WarmupFrames);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MeasuredFrames, 1);
        if (options.AttackMoveAt >= options.MeasuredFrames)
        {
            throw new ArgumentException($"Option '--attack-move-at' must be below --measured-frames {options.MeasuredFrames}.");
        }

        if (!float.IsFinite(options.Range) || options.Range <= 0f)
        {
            throw new ArgumentException("Option '--range' must be a positive finite number.");
        }

        if (!float.IsFinite(options.Extent) || options.Extent <= 0f)
        {
            throw new ArgumentException("Option '--extent' must be a positive finite number.");
        }

        if (!double.IsFinite(options.HoldSeconds) || options.HoldSeconds < 0d)
        {
            throw new ArgumentException("Option '--hold-seconds' must be a non-negative finite number.");
        }

        if (options.AwarenessCellSize is { } cellSize && (!float.IsFinite(cellSize) || cellSize <= 0f))
        {
            throw new ArgumentException("Option '--awareness-cell' must be a positive finite number.");
        }

        return options;
    }

    private static bool TryCheckMemory(int count, out string? error)
    {
        error = null;
        if (count == 0 || !OperatingSystem.IsLinux())
        {
            return true;
        }

        var availableBytes = ReadMemAvailableBytes();
        if (availableBytes is null)
        {
            Console.Error.WriteLine("warning: MemAvailable is not readable from /proc/meminfo; memory guard skipped.");
            return true;
        }

        var requiredBytes = RequiredBaseBytes + RequiredBytesPerSoldier * count;
        if (availableBytes.Value >= requiredBytes)
        {
            return true;
        }

        error = $"Insufficient MemAvailable: {availableBytes.Value} bytes available, {requiredBytes} bytes required for count {count} "
            + "(15 GiB + 2 GiB + 0.25 MiB per soldier). Nothing was spawned.";
        return false;
    }

    private static long? ReadMemAvailableBytes()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/meminfo"))
            {
                if (!line.StartsWith("MemAvailable:", StringComparison.Ordinal))
                {
                    continue;
                }

                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kibibytes))
                {
                    return kibibytes * 1024L;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return null;
    }

    private static void Execute(SoldierCostProbeOptions options)
    {
        if (options.AwarenessCellSize is { } awarenessCellSize)
        {
            AttackAwarenessGrid.DefaultCellSize = awarenessCellSize;
        }

        var plan = new SimulationBenchmarkPlan(
            SoldierCostProbeScenario.ScenarioId,
            options.Seed,
            options.WarmupFrames,
            options.MeasuredFrames);
        var report = new SoldierCostProbeReport
        {
            StartedAt = DateTimeOffset.Now,
            ProcessId = Environment.ProcessId,
            Count = options.Count,
            Range = options.Range,
            Extent = options.Extent,
            Seed = options.Seed,
            WarmupFrames = options.WarmupFrames,
            MeasuredFrames = options.MeasuredFrames,
            ScanSamples = options.ScanSamples,
            AttackMove = options.AttackMove,
            HoldSeconds = options.HoldSeconds,
            AwarenessCellSize = AttackAwarenessGrid.DefaultCellSize,
            AwarenessTiming = options.AwarenessTiming,
        };

        Line($"soldier-cost count={options.Count} range={options.Range} extent={options.Extent} seed={options.Seed} "
            + $"warmup={options.WarmupFrames} measured={options.MeasuredFrames} scanSamples={options.ScanSamples} "
            + $"attackMove={Flag(options.AttackMove)} holdSeconds={options.HoldSeconds}");
        if (options.StateHashPath is not null || options.StateDumpPath is not null)
        {
            Line("state-hash mode: frame timings in this run are not valid for performance");
        }

        Dictionary<string, long> bootHeap = [];
        Dictionary<string, long> spawnHeap = [];
        ProbeCounters bootCounters = default;
        ProbeCounters spawnCounters = default;
        QuadtreeCounts? spawnQuadtree = null;
        var forcedGcCount = 0;
        SoldierCostProbeScenario? scenario = null;

        // The spawn-stage quadtree query runs before the spawn counters are captured, so its
        // allocations stay out of the warm-up window.
        void OnStage(string stage)
        {
            if (stage == "boot")
            {
                bootHeap = CaptureHeap();
                forcedGcCount++;
                bootCounters = Capture();
                return;
            }

            spawnHeap = CaptureHeap();
            forcedGcCount++;
            spawnQuadtree = scenario!.Units.Count == 0
                ? null
                : CountQuadtree(scenario.BootedGame!, scenario.Units[0]);
            spawnCounters = Capture();
        }

        var startupCounters = Capture();
        scenario = new SoldierCostProbeScenario(options, OnStage);
        using var run = scenario.CreateRun(plan);
        var host = run.Host;
        var game = run.Game;
        var units = scenario.Units;
        var attackGrid = (game.GameEngine.Quadtree as HordeNeighbourQuadtree)?.AttackGrid;
        var sleepyModules = ReadSleepyModuleCount(game);
        report.SleepyModuleCount = sleepyModules;

        Line($"boot ms={scenario.BootMs:F3} peakBytes={scenario.BootPeakBytes}");
        PrintHeap("boot", bootHeap);
        Line($"spawn count={units.Count} ms={scenario.SpawnMs:F3} peakBytes={scenario.SpawnPeakBytes} "
            + $"templates={scenario.DistinctTemplates} sleepyModules={sleepyModules}");
        PrintHeap("spawn", spawnHeap);
        if (spawnQuadtree is { } spawnCounts)
        {
            ReportQuadtree(report, "spawn", spawnCounts);
        }

        report.BootMs = scenario.BootMs;
        report.BootPeakBytes = scenario.BootPeakBytes;
        report.SpawnMs = scenario.SpawnMs;
        report.SpawnPeakBytes = scenario.SpawnPeakBytes;
        report.DistinctTemplates = scenario.DistinctTemplates;
        report.BootHeap = bootHeap;
        report.SpawnHeap = spawnHeap;

        host.Run(options.WarmupFrames);
        var afterWarmup = Capture();

        if (options.HoldSeconds > 0d)
        {
            Line($"hold pid={Environment.ProcessId} seconds={options.HoldSeconds}");
            Thread.Sleep(TimeSpan.FromSeconds(options.HoldSeconds));
        }

        var frameMs = new List<double>(options.MeasuredFrames);
        var systemTotalsMs = new Dictionary<string, double>();
        var previousTimestamp = 0L;
        var measuredBase = host.Frame;
        uint? attackMoveFrame = options.AttackMoveAt >= 0
            ? measuredBase + (uint)options.AttackMoveAt + 1u
            : null;
        uint? attackMoveFired = null;
        using var stateHashWriter = OpenStateHash(options.StateHashPath);
        var dumpDirectory = OpenStateDumpDirectory(options.StateDumpPath);
        var (dumpFirst, dumpLast) = options.DumpFrames ?? (0u, uint.MaxValue);

        void OnTickStarting(object? sender, SimulationHostTickEventArgs e)
        {
            if (attackMoveFrame is null || attackMoveFired is not null || e.Frame != attackMoveFrame.Value)
            {
                return;
            }

            var enabled = game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(units, game.GameLogic.CurrentFrame.Value);

            attackMoveFired = e.Frame;
            Line($"attack-move frame={e.Frame} units={enabled}");
        }

        void OnTickComplete(object? sender, SimulationHostTickEventArgs e)
        {
            var now = Stopwatch.GetTimestamp();
            frameMs.Add(Stopwatch.GetElapsedTime(previousTimestamp, now).TotalMilliseconds);
            var dumpThisFrame = dumpDirectory is not null && host.Frame >= dumpFirst && host.Frame <= dumpLast;
            if (stateHashWriter is null && !dumpThisFrame)
            {
                previousTimestamp = now;
                return;
            }

            var sections = CaptureFrameSections(game, host);
            stateHashWriter?.WriteLine(HashLine(host.Frame, sections));
            if (dumpThisFrame)
            {
                WriteDump(dumpDirectory!, host.Frame, sections);
            }

            previousTimestamp = Stopwatch.GetTimestamp();
        }

        void OnLogicSystemSpan(string name, TimeSpan span)
        {
            systemTotalsMs[name] = systemTotalsMs.GetValueOrDefault(name) + span.TotalMilliseconds;
        }

        host.TickStarting += OnTickStarting;
        host.TickComplete += OnTickComplete;
        host.LogicSystemSpan += OnLogicSystemSpan;
        previousTimestamp = Stopwatch.GetTimestamp();
        var gridBefore = attackGrid is null ? default : CaptureAttackGrid(attackGrid);
        try
        {
            AttackAwarenessGrid.TimingEnabled = options.AwarenessTiming;
            host.Run(options.MeasuredFrames);
        }
        finally
        {
            AttackAwarenessGrid.TimingEnabled = false;
        }

        var afterMeasured = Capture();
        var gridAfter = attackGrid is null ? default : CaptureAttackGrid(attackGrid);
        // Captured before MeasureAcquisition, whose forced scans change weapon targets.
        if (options.Outcomes)
        {
            CaptureOutcome(report, game, host.Frame, options.MeasuredFrames, units);
        }

        host.TickStarting -= OnTickStarting;
        host.TickComplete -= OnTickComplete;
        host.LogicSystemSpan -= OnLogicSystemSpan;
        report.AttackMoveAtFrame = attackMoveFired;

        var frames = frameMs.ToArray();
        report.FrameCount = frames.Length;
        report.FrameMs = frames;
        var sorted = frames.OrderBy(v => v).ToArray();
        report.FrameMeanMs = Mean(frames);
        report.FrameSdMs = SampleStdDev(frames);
        report.FrameMinMs = sorted[0];
        report.FrameMaxMs = sorted[^1];
        report.FrameMedianMs = Median(sorted);
        report.FrameP95Ms = NearestRank(sorted, 0.95d);
        report.SystemMeanMs = systemTotalsMs.ToDictionary(kv => kv.Key, kv => kv.Value / frames.Length);

        PrintFrames(report, systemTotalsMs);
        if (attackGrid is not null)
        {
            ReportAttackGrid(report, gridBefore, gridAfter, options.MeasuredFrames, options.AwarenessTiming);
        }

        report.BootAllocBytes = bootCounters.AllocatedBytes - startupCounters.AllocatedBytes;
        report.SpawnAllocBytes = spawnCounters.AllocatedBytes - bootCounters.AllocatedBytes;
        report.WarmupAllocBytes = afterWarmup.AllocatedBytes - spawnCounters.AllocatedBytes;
        report.FrameAllocBytes = afterMeasured.AllocatedBytes - afterWarmup.AllocatedBytes;
        report.FrameAllocBytesPerFrame = (double)report.FrameAllocBytes / options.MeasuredFrames;
        report.FrameGen0 = afterMeasured.Gen0 - afterWarmup.Gen0;
        report.FrameGen1 = afterMeasured.Gen1 - afterWarmup.Gen1;
        report.FrameGen2 = afterMeasured.Gen2 - afterWarmup.Gen2;
        report.FramePauseMs = afterMeasured.PauseMs - afterWarmup.PauseMs;
        report.StartupPauseMs = afterWarmup.PauseMs - startupCounters.PauseMs;
        report.StartupGen0 = afterWarmup.Gen0 - startupCounters.Gen0;
        report.StartupGen1 = afterWarmup.Gen1 - startupCounters.Gen1;
        report.StartupGen2 = afterWarmup.Gen2 - startupCounters.Gen2;
        report.ForcedGc = forcedGcCount;
        Line($"gc bootAllocBytes={report.BootAllocBytes} spawnAllocBytes={report.SpawnAllocBytes} "
            + $"warmupAllocBytes={report.WarmupAllocBytes} frameAllocBytes={report.FrameAllocBytes} "
            + $"frameAllocBytesPerFrame={report.FrameAllocBytesPerFrame:F1} frameGen0={report.FrameGen0} "
            + $"frameGen1={report.FrameGen1} frameGen2={report.FrameGen2} framePauseMs={report.FramePauseMs:F3} "
            + $"startupPauseMs={report.StartupPauseMs:F3} startupGen0={report.StartupGen0} "
            + $"startupGen1={report.StartupGen1} startupGen2={report.StartupGen2} forcedGc={forcedGcCount}");

        var (peakBytes, workingSetBytes) = ProcessMemory();
        var retainedPerSoldier = options.Count == 0
            ? 0d
            : (double)(spawnHeap["managedBytes"] - bootHeap["managedBytes"]) / options.Count;
        report.PeakBytes = peakBytes;
        report.WorkingSetBytes = workingSetBytes;
        report.RetainedPerSoldierBytes = retainedPerSoldier;
        Line($"memory peakBytes={peakBytes} workingSetBytes={workingSetBytes} retainedPerSoldierBytes={retainedPerSoldier:F1}");

        if (units.Count > 0)
        {
            ReportQuadtree(report, "frames", CountQuadtree(game, units[0]));
        }

        // After the peak sample above, and before MeasureAcquisition, whose forced scans change weapon targets.
        if (options.SavePath is not null)
        {
            RunSave(report, game, units, options.SavePath);
        }

        MeasureAcquisition(game, units, options.ScanSamples, report);
        PrintScan(report);

        if (options.MoveProbe && units.Count > 0)
        {
            foreach (var unit in units)
            {
                unit.UpdateTransform(unit.Transform.Translation + new Vector3(3f, 3f, 0f), unit.Transform.Rotation);
                unit.UpdateColliders();
            }

            ReportQuadtree(report, "moved", CountQuadtree(game, units[0]));
        }

        if (options.JsonPath is not null)
        {
            var fullPath = Path.GetFullPath(options.JsonPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(fullPath, JsonSerializer.Serialize(report, JsonOptions));
            Line($"json path={fullPath}");
        }
    }

    private static QuadtreeCounts CountQuadtree(Game game, GameObject unit)
    {
        var (mapWidth, mapHeight) = BenchmarkUnitSpawner.OriginInUsableArea(game, 1, 1);
        var radius = 2f * MathF.Max(mapWidth, mapHeight) + 1f;
        var entries = 0;
        var distinct = new HashSet<GameObject>();
        Predicate<GameObject> filter = candidate =>
        {
            entries++;
            distinct.Add(candidate);
            return false;
        };

        _ = game.GameEngine.Quadtree.FindNearby(unit, unit.Transform, radius, filter).Count();
        var objects = game.Scene3D.GameObjects.Objects.Count();
        return (entries, distinct.Count, objects);
    }

    private static void ReportQuadtree(SoldierCostProbeReport report, string stage, QuadtreeCounts counts)
    {
        switch (stage)
        {
            case "spawn":
                report.QuadtreeSpawnEntries = counts.Entries;
                report.QuadtreeSpawnDistinct = counts.Distinct;
                report.QuadtreeSpawnObjects = counts.Objects;
                break;
            case "frames":
                report.QuadtreeFramesEntries = counts.Entries;
                report.QuadtreeFramesDistinct = counts.Distinct;
                report.QuadtreeFramesObjects = counts.Objects;
                break;
            case "moved":
                report.QuadtreeMovedEntries = counts.Entries;
                report.QuadtreeMovedDistinct = counts.Distinct;
                report.QuadtreeMovedObjects = counts.Objects;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown quadtree stage.");
        }

        Line($"quadtree stage={stage} entries={counts.Entries} distinct={counts.Distinct} objects={counts.Objects}");
    }

    private static int ReadSleepyModuleCount(Game game)
    {
        var logic = game.GameLogic;
        var field = logic.GetType().GetField("_sleepyUpdates", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("GameLogic has no '_sleepyUpdates' field.");
        var list = field.GetValue(logic)
            ?? throw new InvalidOperationException("GameLogic '_sleepyUpdates' is null.");
        var count = list.GetType().GetProperty("Count", BindingFlags.Public | BindingFlags.Instance)?.GetValue(list)
            ?? throw new InvalidOperationException("Sleepy update list has no public Count property.");
        return (int)count;
    }

    private static StreamWriter? OpenStateHash(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        return new StreamWriter(fullPath, append: true) { AutoFlush = true };
    }

    /// <summary>
    /// One raw byte section per logic chunk (in <see cref="SaveFile.LogicChunkNames"/> order), then
    /// the random and host sections. Each chunk is persisted alone so its digest localizes a divergence.
    /// </summary>
    private static List<KeyValuePair<string, byte[]>> CaptureFrameSections(Game game, SimulationHost host)
    {
        var sections = new List<KeyValuePair<string, byte[]>>();
        foreach (var chunkName in SaveFile.LogicChunkNames)
        {
            var stream = new MemoryStream();
            using (var writer = new StateWriter(stream, game))
            {
                SaveFile.Persist(writer, name => name == chunkName);
            }

            sections.Add(new(chunkName, stream.ToArray()));
        }

        sections.Add(new("random", EngineCheckpoint.CaptureRandomSection(host)));
        sections.Add(new("host", EngineCheckpoint.CaptureHostSection(host)));
        return sections;
    }

    private static string HashLine(uint frame, IReadOnlyList<KeyValuePair<string, byte[]>> sections)
    {
        var builder = new StringBuilder();
        builder.Append("frame=").Append(frame);
        foreach (var section in sections)
        {
            if (section.Key == GameStateMapChunk)
            {
                var settingsStart = LocateSkirmishSettings(section.Value);
                AppendDigest(builder, section.Key, section.Value.AsSpan(0, settingsStart));
                AppendDigest(builder, SkirmishSettingsName, section.Value.AsSpan(settingsStart));
                continue;
            }

            AppendDigest(builder, section.Key, section.Value);
        }

        return builder.ToString();
    }

    private static void AppendDigest(StringBuilder builder, string name, ReadOnlySpan<byte> bytes)
    {
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        builder.Append(' ').Append(name).Append('=').Append(hash, 0, 16);
    }

    /// <summary>
    /// Offset of the skirmish settings record inside a persisted GameStateMap chunk. Layout: chunk
    /// header (byte-prefixed name, uint32 chunk size), version byte, two byte-prefixed ASCII map paths,
    /// uint32 game type, uint32 map length L, L map bytes, uint32 NextObjectId, uint32 NextDrawableId,
    /// then the settings record (first byte: version 4).
    /// </summary>
    private static int LocateSkirmishSettings(byte[] bytes)
    {
        var length = bytes.Length;
        if (length < 1)
        {
            throw new InvalidOperationException("GameStateMap chunk is empty; cannot locate skirmish settings.");
        }

        var nameLength = bytes[0];
        if (1 + nameLength + 4 >= length)
        {
            throw new InvalidOperationException($"GameStateMap chunk header name length {nameLength} overruns chunk length {length}.");
        }

        var name = Encoding.ASCII.GetString(bytes, 1, nameLength);
        if (name != GameStateMapChunk)
        {
            throw new InvalidOperationException($"Chunk header name '{name}' is not {GameStateMapChunk}.");
        }

        var position = 1 + nameLength + 4;
        var version = bytes[position];
        if (version > 3)
        {
            throw new InvalidOperationException($"GameStateMap version byte {version} is above 3; layout assumption violated.");
        }

        position++;
        for (var path = 1; path <= 2; path++)
        {
            if (position >= length)
            {
                throw new InvalidOperationException($"GameStateMap map path {path} length byte is outside the chunk (length {length}).");
            }

            var pathLength = bytes[position];
            if (position + 1 + pathLength > length)
            {
                throw new InvalidOperationException(
                    $"GameStateMap map path {path} length {pathLength} at offset {position} overruns the chunk (length {length}).");
            }

            position += 1 + pathLength;
        }

        if (position + 4 + 4 > length)
        {
            throw new InvalidOperationException($"GameStateMap header ends at offset {position}, beyond chunk length {length}.");
        }

        position += 4;
        var mapLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(position, 4));
        position += 4;
        if (mapLength == 0)
        {
            throw new InvalidOperationException($"GameStateMap map length is 0 at offset {position - 4}; layout assumption violated.");
        }

        var settingsStart = (long)position + mapLength + 8;
        if (settingsStart <= 0 || settingsStart >= length)
        {
            throw new InvalidOperationException(
                $"GameStateMap settingsStart {settingsStart} (map offset {position}, L {mapLength}) is outside chunk length {length}.");
        }

        if (bytes[settingsStart] != 4)
        {
            throw new InvalidOperationException(
                $"GameStateMap byte at settingsStart {settingsStart} is {bytes[settingsStart]}, expected settings version 4 (map length {mapLength}, chunk length {length}).");
        }

        return (int)settingsStart;
    }

    private static string? OpenStateDumpDirectory(string? path)
    {
        if (path is null)
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    private static void WriteDump(string directory, uint frame, IReadOnlyList<KeyValuePair<string, byte[]>> sections)
    {
        foreach (var section in sections)
        {
            File.WriteAllBytes(Path.Combine(directory, $"frame-{frame}-{section.Key}.bin"), section.Value);
            if (section.Key == GameStateMapChunk)
            {
                var settingsStart = LocateSkirmishSettings(section.Value);
                File.WriteAllBytes(
                    Path.Combine(directory, $"frame-{frame}-{SkirmishSettingsName}.bin"),
                    section.Value.AsSpan(settingsStart).ToArray());
            }
        }
    }

    private static void PrintHeap(string stage, IReadOnlyDictionary<string, long> heap)
    {
        Line(
            $"heap stage={stage} managedBytes={heap["managedBytes"]} heapSizeBytes={heap["heapSizeBytes"]} "
            + $"gen0Bytes={heap["gen0Bytes"]} gen1Bytes={heap["gen1Bytes"]} gen2Bytes={heap["gen2Bytes"]} "
            + $"lohBytes={heap["lohBytes"]} pohBytes={heap["pohBytes"]}");
    }

    private static void PrintFrames(SoldierCostProbeReport report, IReadOnlyDictionary<string, double> systemTotalsMs)
    {
        var systemTokens = new StringBuilder();
        foreach (var (name, total) in systemTotalsMs)
        {
            var perFrame = total / report.FrameCount;
            systemTokens.Append(FormattableString.Invariant($" {name}Ms={perFrame:F3}"));
        }

        var frameLine =
            $"frames n={report.FrameCount} meanMs={report.FrameMeanMs:F3} sdMs={report.FrameSdMs:F3} "
            + $"minMs={report.FrameMinMs:F3} maxMs={report.FrameMaxMs:F3} medianMs={report.FrameMedianMs:F3} "
            + $"p95Ms={report.FrameP95Ms:F3}";
        Line(frameLine + systemTokens.ToString());
        Line("frameMs " + string.Join(",", report.FrameMs.Select(v => v.ToString("F3", CultureInfo.InvariantCulture))));
    }

    private readonly record struct AttackGridCounters(
        long Spotter,
        long Solo,
        long Member,
        long Contact,
        long Fallbacks,
        long SearchTicks,
        long MaintenanceTicks,
        long MaintenanceCount,
        long EntriesRead,
        long UnboundedEntriesRead,
        long CellsVisited);

    private static AttackGridCounters CaptureAttackGrid(AttackAwarenessGrid grid)
    {
        return new AttackGridCounters(
            grid.SearchCounts[(int)AttackSearchSource.Spotter],
            grid.SearchCounts[(int)AttackSearchSource.Solo],
            grid.SearchCounts[(int)AttackSearchSource.Member],
            grid.SearchCounts[(int)AttackSearchSource.Contact],
            grid.QuadtreeFallbacks,
            grid.SearchTicks,
            grid.MaintenanceTicks,
            grid.MaintenanceCount,
            grid.EntriesRead,
            grid.UnboundedEntriesRead,
            grid.CellsVisited);
    }

    private static void ReportAttackGrid(
        SoldierCostProbeReport report,
        AttackGridCounters before,
        AttackGridCounters after,
        int measuredFrames,
        bool timing)
    {
        var frames = (double)measuredFrames;
        report.AttackGridSpotterPerFrame = (after.Spotter - before.Spotter) / frames;
        report.AttackGridSoloPerFrame = (after.Solo - before.Solo) / frames;
        report.AttackGridMemberPerFrame = (after.Member - before.Member) / frames;
        report.AttackGridContactPerFrame = (after.Contact - before.Contact) / frames;
        report.AttackGridQuadtreeFallbacksPerFrame = (after.Fallbacks - before.Fallbacks) / frames;
        var searches = (after.Spotter - before.Spotter) + (after.Solo - before.Solo)
            + (after.Member - before.Member) + (after.Contact - before.Contact);
        var perSearch = searches == 0 ? (double?)null : (double)searches;
        report.AttackGridEntriesReadPerSearch = perSearch is null ? null : (after.EntriesRead - before.EntriesRead) / perSearch;
        report.AttackGridUnboundedReadsPerSearch = perSearch is null ? null : (after.UnboundedEntriesRead - before.UnboundedEntriesRead) / perSearch;
        report.AttackGridCellsVisitedPerSearch = perSearch is null ? null : (after.CellsVisited - before.CellsVisited) / perSearch;
        Line(
            $"attack-grid perSearch searches={searches} entriesRead={report.AttackGridEntriesReadPerSearch:F2} "
            + $"unboundedReads={report.AttackGridUnboundedReadsPerSearch:F2} cellsVisited={report.AttackGridCellsVisitedPerSearch:F2}");
        Line(
            $"attack-grid counts cell={report.AwarenessCellSize:F1} spotterPerFrame={report.AttackGridSpotterPerFrame:F3} "
            + $"soloPerFrame={report.AttackGridSoloPerFrame:F3} memberPerFrame={report.AttackGridMemberPerFrame:F3} "
            + $"contactPerFrame={report.AttackGridContactPerFrame:F3} quadtreeFallbacksPerFrame={report.AttackGridQuadtreeFallbacksPerFrame:F3}");

        if (!timing)
        {
            return;
        }

        report.AttackGridSearchMsPerFrame = TicksToMilliseconds(after.SearchTicks - before.SearchTicks) / frames;
        report.AttackGridMaintenanceCallsPerFrame = (after.MaintenanceCount - before.MaintenanceCount) / frames;
        report.AttackGridMaintenanceMsPerFrame = TicksToMilliseconds(after.MaintenanceTicks - before.MaintenanceTicks) / frames;
        Line(
            $"attack-grid timing searchMsPerFrame={report.AttackGridSearchMsPerFrame:F4} "
            + $"maintenanceCallsPerFrame={report.AttackGridMaintenanceCallsPerFrame:F3} "
            + $"maintenanceMsPerFrame={report.AttackGridMaintenanceMsPerFrame:F4}");
    }

    private static double TicksToMilliseconds(long ticks) => ticks * 1000d / Stopwatch.Frequency;

    private static void PrintScan(SoldierCostProbeReport report)
    {
        if (report.ScanN == 0)
        {
            Line("scan n=0 meanMs=NA medianMs=NA maxMs=NA hits=0 visitedMean=NA passedMean=NA returnedMean=NA");
            return;
        }

        Line(
            $"scan n={report.ScanN} meanMs={report.ScanMeanMs:F3} medianMs={report.ScanMedianMs:F3} "
            + $"maxMs={report.ScanMaxMs:F3} hits={report.ScanHits} visitedMean={report.VisitedMean:F2} "
            + $"passedMean={report.PassedMean:F2} returnedMean={report.ReturnedMean:F2}");
    }

    /// <summary>
    /// Records initial soldiers at the end of the measured frames: survival, living units with a valid
    /// target in range, and the raw current weapon target ObjectId (0 for none or a non-object target).
    /// Arrays are sorted by ObjectId so two reports align unit-by-unit.
    /// </summary>
    private static void CaptureOutcome(
        SoldierCostProbeReport report,
        Game game,
        uint hostFrame,
        int measuredFrames,
        IReadOnlyList<GameObject> units)
    {
        var ordered = units.OrderBy(unit => unit.Id.Index).ToArray();
        var unitIds = new uint[ordered.Length];
        var targetIds = new uint[ordered.Length];
        var casualties = 0;
        var engagedSurvivors = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            var unit = ordered[i];
            unitIds[i] = unit.Id.Index;
            targetIds[i] = CurrentTargetObjectId(unit);
            if (!IsAlive(unit))
            {
                casualties++;
            }
            else if (unit.CurrentWeapon?.HasValidTarget == true)
            {
                engagedSurvivors++;
            }
        }

        var logicFrame = game.GameEngine.GameLogic.CurrentFrame.Value;
        report.OutcomeMeasuredFrames = measuredFrames;
        report.OutcomeHostFrame = hostFrame;
        report.OutcomeLogicFrame = logicFrame;
        report.OutcomeSurvivors = ordered.Length - casualties;
        report.OutcomeCasualties = casualties;
        report.OutcomeEngagedSurvivors = engagedSurvivors;
        report.OutcomeUnitIds = unitIds;
        report.OutcomeTargetIds = targetIds;
        Line($"outcome measuredFrames={measuredFrames} hostFrame={hostFrame} logicFrame={logicFrame} "
            + $"survivors={report.OutcomeSurvivors} casualties={casualties} engagedSurvivors={engagedSurvivors}");
    }

    private static bool IsAlive(GameObject unit) => !(unit.IsEffectivelyDead || unit.IsDestroyed);

    /// <summary>
    /// Writes one full save through <see cref="StateWriter"/> to <paramref name="path"/> and records its size, write time,
    /// bytes per live soldier and process peak. Failures are recorded in <see cref="SoldierCostProbeReport.SaveError"/>.
    /// </summary>
    private static void RunSave(SoldierCostProbeReport report, Game game, IReadOnlyList<GameObject> units, string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var start = Stopwatch.GetTimestamp();
            long bytes;
            using (var stream = new FileStream(fullPath, FileMode.Create, FileAccess.Write))
            {
                using (var writer = new StateWriter(stream, game))
                {
                    SaveFile.Persist(writer);
                }

                stream.Flush();
                bytes = stream.Length;
            }

            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var liveSoldiers = units.Count(IsAlive);
            var (peakBytes, _) = ProcessMemory();
            report.SaveBytes = bytes;
            report.SaveMs = ms;
            report.SaveBytesPerSoldier = liveSoldiers == 0 ? null : (double)bytes / liveSoldiers;
            report.SavePeakBytes = peakBytes;
            var perSoldier = report.SaveBytesPerSoldier is { } value
                ? value.ToString("F1", CultureInfo.InvariantCulture)
                : "NA";
            Line($"save bytes={bytes} ms={ms:F3} bytesPerLiveSoldier={perSoldier} peakBytes={peakBytes}");
        }
        catch (Exception ex)
        {
            report.SaveError = $"{ex.GetType().Name}: {ex.Message}";
            Line($"save error={report.SaveError}");
        }
    }

    /// <summary>
    /// Returns the raw ObjectId of the unit's current weapon target, or 0 when there is none or the target is not an object.
    /// </summary>
    private static uint CurrentTargetObjectId(GameObject unit)
    {
        var weapon = unit.CurrentWeapon;
        if (weapon is null)
        {
            return 0;
        }

        // WeaponTarget and WeaponTargetType are internal to Panopticon.Simulation, so they are read by name.
        var target = WeaponCurrentTargetProperty.GetValue(weapon);
        if (target is null || WeaponTargetTypeField.GetValue(target)?.ToString() != "Object")
        {
            return 0;
        }

        return ((ObjectId)WeaponTargetObjectIdField.GetValue(target)!).Index;
    }

    private static void MeasureAcquisition(Game game, IReadOnlyList<GameObject> units, int samples, SoldierCostProbeReport report)
    {
        var count = units.Count;
        if (count < MinScanCount || samples <= 0)
        {
            return;
        }

        // Two unrecorded scans warm the reflection path and the quadtree before sampling.
        TimedForcedScan(units[0]);
        TimedForcedScan(units[1]);

        var indices = new int[samples];
        var scanMs = new double[samples];
        var hits = new bool[samples];
        for (var i = 0; i < samples; i++)
        {
            indices[i] = 2 * (int)((i + 0.5) * ((count / 2) - 2) / samples) + 2 + i % 2;
            (scanMs[i], hits[i]) = TimedForcedScan(units[indices[i]]);
        }

        var visited = new int[samples];
        var passed = new int[samples];
        var returned = new int[samples];
        for (var i = 0; i < samples; i++)
        {
            (visited[i], passed[i], returned[i]) = CountCandidates(game, units[indices[i]]);
        }

        var sorted = scanMs.OrderBy(v => v).ToArray();
        report.ScanN = samples;
        report.ScanUnitIndex = indices;
        report.ScanMs = scanMs;
        report.ScanHit = hits;
        report.ScanVisited = visited;
        report.ScanPassed = passed;
        report.ScanReturned = returned;
        report.ScanMeanMs = Mean(scanMs);
        report.ScanMedianMs = Median(sorted);
        report.ScanMaxMs = sorted[^1];
        report.ScanHits = hits.Count(h => h);
        report.VisitedMean = visited.Average();
        report.PassedMean = passed.Average();
        report.ReturnedMean = returned.Average();
    }

    /// <summary>
    /// Forces the acquisition search of <see cref="AIUpdate"/> regardless of the attack-move flag
    /// or the search cadence, then times that one call.
    /// </summary>
    private static (double Ms, bool Hit) TimedForcedScan(GameObject unit)
    {
        var ai = unit.AIUpdate;
        var accessors = GetAccessors(ai.GetType());
        foreach (var weapon in unit.ActiveWeaponSet.Weapons)
        {
            weapon?.SetTarget(null);
        }

        // Always the full weapon range, matching CountCandidates; the natural near/full mixture
        // is exercised by measured frames, not by this seam.
        var current = unit.CurrentWeapon!;
        var start = Stopwatch.GetTimestamp();
        accessors.SearchAttackMoveTarget(ai, current, current.Template.AttackRange);
        var elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;

        var hit = unit.ActiveWeaponSet.Weapons.Any(w => w is not null && w.HasValidTarget);
        return (elapsedMs, hit);
    }

    private static (int Visited, int Passed, int Returned) CountCandidates(Game game, GameObject unit)
    {
        var ai = unit.AIUpdate;
        var accessors = GetAccessors(ai.GetType());
        var radius = unit.CurrentWeapon?.Template.AttackRange ?? 0f;
        var visited = 0;
        var passed = 0;
        Predicate<GameObject> filter = candidate =>
        {
            visited++;
            var accepted = accessors.IsAttackMoveCandidate(ai, candidate);
            if (accepted)
            {
                passed++;
            }

            return accepted;
        };

        var returned = game.GameEngine.Quadtree.FindNearby(unit, unit.Transform, radius, filter).Count();
        return (visited, passed, returned);
    }

    private static AttackMoveAccessors GetAccessors(Type aiType)
    {
        if (AccessorCache.TryGetValue(aiType, out var cached))
        {
            return cached;
        }

        var accessors = (
            (Action<AIUpdate, Weapon, float>)FindMethod(aiType, "SearchAttackMoveTarget")
                .CreateDelegate(typeof(Action<AIUpdate, Weapon, float>)),
            (Func<AIUpdate, GameObject, bool>)FindMethod(aiType, "IsAttackMoveCandidate")
                .CreateDelegate(typeof(Func<AIUpdate, GameObject, bool>)));
        AccessorCache[aiType] = accessors;
        return accessors;
    }

    private static MethodInfo FindMethod(Type type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            var method = current.GetMethod(
                name,
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (method is not null)
            {
                return method;
            }
        }

        throw new InvalidOperationException($"AI update type {type.FullName} has no method '{name}'.");
    }

    private static ProbeCounters Capture()
    {
        return (
            GC.GetTotalAllocatedBytes(precise: true),
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2),
            GC.GetTotalPauseDuration().TotalMilliseconds);
    }

    private static Dictionary<string, long> CaptureHeap()
    {
        GC.Collect();
        var info = GC.GetGCMemoryInfo();
        var generations = info.GenerationInfo;
        return new Dictionary<string, long>
        {
            ["managedBytes"] = GC.GetTotalMemory(forceFullCollection: false),
            ["heapSizeBytes"] = info.HeapSizeBytes,
            ["gen0Bytes"] = generations[0].SizeAfterBytes,
            ["gen1Bytes"] = generations[1].SizeAfterBytes,
            ["gen2Bytes"] = generations[2].SizeAfterBytes,
            ["lohBytes"] = generations[3].SizeAfterBytes,
            ["pohBytes"] = generations[4].SizeAfterBytes,
        };
    }

    private static (long PeakBytes, long WorkingSetBytes) ProcessMemory()
    {
        using var process = Process.GetCurrentProcess();
        return (process.PeakWorkingSet64, process.WorkingSet64);
    }

    private static double Mean(IReadOnlyCollection<double> values)
    {
        return values.Count == 0 ? 0d : values.Sum() / values.Count;
    }

    private static double SampleStdDev(IReadOnlyCollection<double> values)
    {
        if (values.Count < 2)
        {
            return 0d;
        }

        var mean = Mean(values);
        var sumSquares = values.Sum(v => (v - mean) * (v - mean));
        return Math.Sqrt(sumSquares / (values.Count - 1));
    }

    private static double Median(double[] sorted)
    {
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + sorted[middle]) / 2d;
    }

    private static double NearestRank(double[] sorted, double fraction)
    {
        var rank = (int)Math.Ceiling(fraction * sorted.Length);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Length - 1)];
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static void Line(string text)
    {
        Console.WriteLine(DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) + " " + text);
    }

    private static (uint First, uint Last) ParseFrameRange(string option, string value)
    {
        var parts = value.Split('-');
        if (parts.Length != 2
            || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var first)
            || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var last)
            || first > last)
        {
            throw new ArgumentException($"Option '{option}' expects an inclusive range a-b with a <= b, got '{value}'.");
        }

        return (first, last);
    }

    private static int ParseNonNegativeInt(string option, string value)
    {
        var parsed = ParseInt(option, value);
        if (parsed < 0)
        {
            throw new ArgumentException($"Option '{option}' must be at least 0, got '{value}'.");
        }

        return parsed;
    }

    private static int ParseInt(string option, string value)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"Option '{option}' expects an integer, got '{value}'.");
    }

    private static uint ParseUInt(string option, string value)
    {
        return uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"Option '{option}' expects an unsigned integer, got '{value}'.");
    }

    private static float ParseFloat(string option, string value)
    {
        return float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"Option '{option}' expects a number, got '{value}'.");
    }

    private static double ParseDouble(string option, string value)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new ArgumentException($"Option '{option}' expects a number, got '{value}'.");
    }
}
