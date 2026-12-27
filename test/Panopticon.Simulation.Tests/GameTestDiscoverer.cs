using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;
using Panopticon.Mods.BuiltIn;
using Panopticon.Utilities.Extensions;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Panopticon.Tests;

public sealed class GameTestDiscoverer : IXunitTestCaseDiscoverer
{
    private readonly IMessageSink _diagnosticMessageSink;

    private static readonly ISet<IGameDefinition> InstalledGames;

    public GameTestDiscoverer(IMessageSink diagnosticMessageSink)
    {
        _diagnosticMessageSink = diagnosticMessageSink;
    }

    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute)
    {
        var arguments = factAttribute.GetConstructorArguments().ToList();
        var game = (SageGame)arguments[0];
        var otherGames = (SageGame[])arguments[1];

        var games = new[] { game }.Union(otherGames).Select(GameDefinition.FromGame).ToArray();

        if (!InstalledGames.Any(x => games.Contains(x)))
        {
            var gameNames = string.Join(", ", games.Select(definition => definition.DisplayName));

            yield return new SkippedTestCase(
                _diagnosticMessageSink,
                discoveryOptions.MethodDisplayOrDefault(),
                TestMethodDisplayOptions.All,
                testMethod,
                $"Requires one or more of the following games to be installed: {gameNames}.");
            yield break;
        }

        // Other attributes share this discoverer without the property, and GetNamedArgument
        // throws for them, so read it from the attribute instance.
        if (factAttribute is IReflectionAttributeInfo { Attribute: GameFactAttribute { RequiresGraphicsDevice: true } }
            && !GraphicsFactDiscoverer.HeadlessDeviceSupported)
        {
            yield return new SkippedTestCase(
                _diagnosticMessageSink,
                discoveryOptions.MethodDisplayOrDefault(),
                TestMethodDisplayOptions.All,
                testMethod,
                GraphicsFactDiscoverer.GraphicsUnavailableReason);
            yield break;
        }

        yield return new XunitTestCase(
            _diagnosticMessageSink,
            discoveryOptions.MethodDisplayOrDefault(),
            TestMethodDisplayOptions.All,
            testMethod);
    }

    static GameTestDiscoverer()
    {
        InstalledGames = GameDefinition.All.Where(game => InstallationLocators.FindAllInstallations(game).Any()).ToSet();
    }
}
