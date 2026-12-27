using System.Linq;
using Xunit;

namespace Panopticon.Tests.Guards;

/// <summary>In-memory examples for each rule: a flagged form and an allowed form.</summary>
public sealed class GeneralsDependencyRuleTests
{
    private const string SampleFile = "src/Panopticon.Simulation/Sample.cs";

    public static TheoryData<GeneralsDependencyRule, string> FlaggedExamples()
    {
        return new TheoryData<GeneralsDependencyRule, string>
        {
            { GeneralsDependencyRule.FirstMatchDiscovery, "var first = GameInstallation.FindAll(games).FirstOrDefault();" },
            { GeneralsDependencyRule.FirstMatchDiscovery, "var found = FindAllInstallations(\n    game)\n    .First();" },
            { GeneralsDependencyRule.FirstMatchDiscovery, "var first = FindAllInstallations(game)[0];" },
            { GeneralsDependencyRule.FirstMatchDiscovery, "var first = FindInstallations(game).FirstOrDefault();" },
            { GeneralsDependencyRule.EnvironmentPathRead, "var path = Environment.GetEnvironmentVariable(\"CNC_GENERALS_PATH\");" },
            { GeneralsDependencyRule.EnvironmentPathRead, "var zh = Environment.GetEnvironmentVariable(\"CNC_GENERALS_ZH_PATH\") ?? \"\";" },
            { GeneralsDependencyRule.DefinitionInstanceDefault, "var definition = game ?? GeneralsDefinition.Instance;" },
            { GeneralsDependencyRule.DefinitionInstanceDefault, "public sealed class Host\n{\n    public IGameDefinition Definition { get; init; } = GeneralsDefinition.Instance;\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public sealed class Host\n{\n    public SageGame Game { get; init; } = SageGame.CncGenerals;\n}" },
            { GeneralsDependencyRule.SageGameDefault, "var game = configured ?? SageGame.CncGenerals;" },
            { GeneralsDependencyRule.SageGameDefault, "public Loader(SageGame game = SageGame.CncGenerals)\n{\n}" },
            { GeneralsDependencyRule.SageGameDefault, "var store = new AssetStore(\n    SageGame.CncGenerals,\n    fileSystem);" },
            { GeneralsDependencyRule.StockContentNameDefault, "public static class Sample\n{\n    private const string TexturesJson = \"\"\"{\"grass\":\"GrassType1\"}\"\"\";\n}" },
            { GeneralsDependencyRule.StockContentNameDefault, "public static class Sample\n{\n    private static readonly string[] Sides =\n    [\n        \"FactionAmerica\",\n        \"FactionGLA\",\n    ];\n}" },
            { GeneralsDependencyRule.StockContentNameDefault, "public static class Sample\n{\n    private static readonly Player[] Players =\n    [\n        new(1, \"FactionAmerica\", PlayerOwner.Player),\n    ];\n}" },
            { GeneralsDependencyRule.StockContentNameDefault, "public void Configure(string side = \"FactionAmerica\")\n{\n}" },
            { GeneralsDependencyRule.StockContentNameDefault, "var side = configured ?? \"FactionChina\";" },
            { GeneralsDependencyRule.StockContentNameDefault, "var side = found ? value : \"FactionGLA\";" },
        };
    }

    public static TheoryData<GeneralsDependencyRule, string> AllowedExamples()
    {
        return new TheoryData<GeneralsDependencyRule, string>
        {
            { GeneralsDependencyRule.FirstMatchDiscovery, "var all = FindAllInstallations(game).ToList();" },
            { GeneralsDependencyRule.FirstMatchDiscovery, "var all = FindInstallations(game).ToList();" },
            { GeneralsDependencyRule.FirstMatchDiscovery, "foreach (var installation in FindAllInstallations(game))\n{\n    Use(installation);\n}" },
            { GeneralsDependencyRule.EnvironmentPathRead, "environment.Env[\"CNC_GENERALS_PATH\"] = installPath;" },
            { GeneralsDependencyRule.EnvironmentPathRead, "Console.WriteLine(\"Set CNC_GENERALS_PATH, or save the path.\");" },
            { GeneralsDependencyRule.EnvironmentPathRead, "// Reads CNC_GENERALS_PATH through the shared resolver.\nvar unused = 1;" },
            { GeneralsDependencyRule.DefinitionInstanceDefault, "public void Run()\n{\n    var definition = GeneralsDefinition.Instance;\n}" },
            { GeneralsDependencyRule.DefinitionInstanceDefault, "public void Run()\n{\n    Register(GeneralsDefinition.Instance);\n}" },
            { GeneralsDependencyRule.DefinitionInstanceDefault, "public void Run(IGameDefinition? game)\n{\n    if (game == GeneralsDefinition.Instance)\n    {\n        Reset();\n    }\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public void Run(SageGame game)\n{\n    if (game == SageGame.CncGenerals)\n    {\n        return;\n    }\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public bool Newer(SageGame game)\n{\n    return game >= SageGame.CncGenerals && game != SageGame.CncGenerals;\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public bool IsGenerals(SageGame game)\n{\n    return game is SageGame.CncGenerals;\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public int Cost(SageGame game)\n{\n    return game switch\n    {\n        SageGame.CncGenerals => 30,\n        _ => 0,\n    };\n}" },
            { GeneralsDependencyRule.SageGameDefault, "public int Cost(SageGame game)\n{\n    switch (game)\n    {\n        case SageGame.CncGenerals:\n            return 1;\n    }\n\n    return 0;\n}" },
            { GeneralsDependencyRule.SageGameDefault, "[ScriptAction(ScriptActionType.MoveCameraTo, SageGame.CncGenerals, SageGame.CncGeneralsZeroHour)]\npublic static void Move()\n{\n}" },
            { GeneralsDependencyRule.SageGameDefault, "private const string Name = nameof(SageGame.CncGenerals);" },
            { GeneralsDependencyRule.StockContentNameDefault, "// FactionAmerica is the default in the legacy launcher.\nprivate const string Name = \"Sample\";" },
            { GeneralsDependencyRule.StockContentNameDefault, "public void Run()\n{\n    var players = new[] { \"FactionAmerica\", \"FactionGLA\" };\n}" },
            { GeneralsDependencyRule.StockContentNameDefault, "[Option('s', \"skirmish\", HelpText = \"Example: FactionAmerica:100,100\")]\npublic string Skirmish { get; set; } = \"\";" },
            { GeneralsDependencyRule.StockContentNameDefault, "private static readonly Unit Gla = new(UnitArchetype.Infantry, FactionGLA, \"GLAInfantryRebel\");" },
            { GeneralsDependencyRule.StockContentNameDefault, "public void Run(string side)\n{\n    var label = side ?? \"Unknown\";\n}" },
        };
    }

    [Theory]
    [MemberData(nameof(FlaggedExamples))]
    public void FlaggedExample_IsReported(GeneralsDependencyRule rule, string source)
    {
        var hits = GeneralsDependencyScanner.ScanSource(SampleFile, source);

        Assert.Contains(hits, hit => hit.Rule == rule);
    }

    [Theory]
    [MemberData(nameof(AllowedExamples))]
    public void AllowedExample_IsNotReported(GeneralsDependencyRule rule, string source)
    {
        var hits = GeneralsDependencyScanner.ScanSource(SampleFile, source);

        Assert.DoesNotContain(hits, hit => hit.Rule == rule);
    }

    [Fact]
    public void MultiLineNestedDefaultArray_ReportsTheLineOfEachStockName()
    {
        const string source = "public static class Sample\n{\n    private static readonly string[] Sides =\n    [\n        \"FactionAmerica\",\n        \"FactionGLA\",\n    ];\n}";

        var lines = GeneralsDependencyScanner.ScanSource(SampleFile, source)
            .Where(hit => hit.Rule == GeneralsDependencyRule.StockContentNameDefault)
            .Select(hit => hit.Line)
            .ToArray();

        Assert.Equal(new[] { 5, 6 }, lines);
    }

    [Fact]
    public void EnvironmentPathRead_InSharedDiscoveryFile_IsNotReported()
    {
        const string source = "var path = Environment.GetEnvironmentVariable(\"CNC_GENERALS_PATH\");";

        var hits = GeneralsDependencyScanner.ScanSource("src/Panopticon.Simulation/Data/InstallationLocator.cs", source);

        Assert.DoesNotContain(hits, hit => hit.Rule == GeneralsDependencyRule.EnvironmentPathRead);
    }

    [Fact]
    public void RuleCodes_RoundTripThroughTheAllowlistParser()
    {
        foreach (var rule in System.Enum.GetValues<GeneralsDependencyRule>())
        {
            Assert.True(GeneralsRuleCatalog.TryParse(GeneralsRuleCatalog.Code(rule), out var parsed));
            Assert.Equal(rule, parsed);
        }
    }
}
