using System;
using System.Collections.Generic;
using System.Diagnostics;
using Panopticon.Logic.Object;

namespace Panopticon.Benchmarks.Simulation;

/// <summary>
/// `w3a.soldier-cost`: the #883 stationary-soldier layout on the 10k scale-anchor map, with
/// the spawn stage timed and exposed for the soldier-cost probe. The probe receives stage
/// callbacks ("boot", "spawn") so it can take its GC and heap snapshots at the same points.
/// </summary>
public sealed class SoldierCostProbeScenario : SimulationBenchmarkScenario
{
    public const string ScenarioId = "w3a.soldier-cost";

    private const string FirstUnitDefinition = "AmericaInfantryRanger";

    private const string SecondUnitDefinition = "ChinaInfantryRedguard";

    private readonly SoldierCostProbeOptions _options;
    private readonly Action<string> _onStage;

    public SoldierCostProbeScenario(SoldierCostProbeOptions options, Action<string> onStage)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(onStage);

        _options = options;
        _onStage = onStage;
    }

    public override string Id => ScenarioId;

    public List<GameObject> Units { get; } = [];

    public double BootMs { get; private set; }

    public long BootPeakBytes { get; private set; }

    public double SpawnMs { get; private set; }

    public long SpawnPeakBytes { get; private set; }

    public int DistinctTemplates { get; private set; }

    public Game? BootedGame { get; private set; }

    public override SimulationBenchmarkRun CreateRun(SimulationBenchmarkPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        var bootStart = Stopwatch.GetTimestamp();
        var run = BootSkirmish(plan, TenThousandScaleAnchorBenchmarkScenario.DefaultMapPath, 0, 1);
        BootMs = Stopwatch.GetElapsedTime(bootStart).TotalMilliseconds;
        BootedGame = run.Game;
        try
        {
            BootPeakBytes = PeakWorkingSetBytes();
            _onStage("boot");

            Spawn(run.Game);
            SpawnPeakBytes = PeakWorkingSetBytes();
            _onStage("spawn");
            return run;
        }
        catch
        {
            run.Dispose();
            throw;
        }
    }

    private void Spawn(Game game)
    {
        var names = new[] { FirstUnitDefinition, SecondUnitDefinition };
        foreach (var name in names)
        {
            var definition = game.AssetStore.ObjectDefinitions.GetByName(name)
                ?? throw new InvalidOperationException($"Definition '{name}' not found in the asset store.");
            definition.VisionRange = _options.Range;
        }

        var spawnStart = Stopwatch.GetTimestamp();
        Units.Clear();
        if (_options.Count > 0)
        {
            SpawnLayout(game, names);
        }

        var templates = new HashSet<WeaponTemplate>();
        foreach (var unit in Units)
        {
            foreach (var weapon in unit.ActiveWeaponSet.Weapons)
            {
                if (weapon != null)
                {
                    templates.Add(weapon.Template);
                }
            }
        }

        foreach (var template in templates)
        {
            template.AttackRange = _options.Range;
        }

        DistinctTemplates = templates.Count;
        ValidateRanges(game, names);
        SpawnMs = Stopwatch.GetElapsedTime(spawnStart).TotalMilliseconds;
    }

    private void SpawnLayout(Game game, string[] names)
    {
        var count = _options.Count;
        var (w, h) = BenchmarkUnitSpawner.OriginInUsableArea(game, 1, 1);
        var players = game.Scene3D.Players;
        var cols = (int)Math.Ceiling(Math.Sqrt(count * w / h) / 2) * 2;
        var rows = (count + cols - 1) / cols;
        var centerX = w / 2f;
        var centerY = h / 2f;

        for (var i = 0; i < count; i++)
        {
            var side = i % 2;
            var owner = players[2 + side];
            var xFrac = (i % cols / 2 + 0.5f) / cols + side * 0.5f;
            var yFrac = (i / cols + 0.5f) / rows;
            var x = w * (0.02f + 0.96f * xFrac);
            var y = h * (0.02f + 0.96f * yFrac);
            if (_options.Extent != 1f)
            {
                x = centerX + (x - centerX) * _options.Extent;
                y = centerY + (y - centerY) * _options.Extent;
            }

            var unit = BenchmarkUnitSpawner.SpawnAt(game, names[side], owner, x, y)
                ?? throw new InvalidOperationException($"Definition '{names[side]}' not found in the asset store.");
            Units.Add(unit);
        }

        if (_options.AttackMove)
        {
            game.GameLogic.AttackMoveSquadRegistry.ConfigureAttackMoveSquads(Units, game.GameLogic.CurrentFrame.Value);
        }
    }

    private void ValidateRanges(Game game, string[] names)
    {
        foreach (var name in names)
        {
            var definition = game.AssetStore.ObjectDefinitions.GetByName(name);
            if (definition.VisionRange != _options.Range)
            {
                throw new InvalidOperationException($"Definition '{name}' VisionRange does not match --range {_options.Range}.");
            }
        }

        foreach (var unit in Units)
        {
            if (unit.AIUpdate is null)
            {
                throw new InvalidOperationException($"Spawned unit {unit.Id} has no AI update.");
            }

            foreach (var weapon in unit.ActiveWeaponSet.Weapons)
            {
                if (weapon != null && weapon.Template.AttackRange != _options.Range)
                {
                    throw new InvalidOperationException($"Weapon AttackRange does not match --range {_options.Range}.");
                }
            }
        }
    }

    private static long PeakWorkingSetBytes()
    {
        using var process = Process.GetCurrentProcess();
        return process.PeakWorkingSet64;
    }
}
