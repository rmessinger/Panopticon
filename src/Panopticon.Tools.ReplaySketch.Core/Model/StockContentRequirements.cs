namespace Panopticon.Tools.ReplaySketch.Model;

/// <summary>
/// Game content that the stock ReplaySketch scenarios need. The stock validation-ground, capture,
/// regression (RegressionScenarioFactory) and neural-evolution (NeuralEvolutionConfig) scenarios name
/// Generals units and maps, so they need a Generals installation. Features that need one are disabled
/// when no installation resolves.
/// </summary>
public static class StockContentRequirements
{
    /// <summary>The SAGE title whose installation the stock scenarios require.</summary>
    public const SageGame Game = SageGame.CncGenerals;

    /// <summary>The serialized form of <see cref="Game"/>, as stored in scenario files.</summary>
    public const string GameName = nameof(SageGame.CncGenerals);
}
