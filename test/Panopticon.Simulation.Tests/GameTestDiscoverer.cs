using System.Collections.Generic;
using System.Linq;
using Panopticon.Data;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace Panopticon.Tests;

public sealed class GameTestDiscoverer : IXunitTestCaseDiscoverer
{
    private readonly IMessageSink _diagnosticMessageSink;

    public GameTestDiscoverer(IMessageSink diagnosticMessageSink)
    {
        _diagnosticMessageSink = diagnosticMessageSink;
    }

    // GameFact methods always yield the test case: a missing install or an explicit Skip is carried on the attribute
    // and reported by xunit as one skipped case. Other attributes routed through this discoverer (GeoImport fact
    // flavors) yield a SkippedTestCase with the missing-install reason when no requested game is installed.
    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute)
    {
        var arguments = factAttribute.GetConstructorArguments().ToList();
        var game = (SageGame)arguments[0];
        var otherGames = (SageGame[])arguments[1];
        var games = new[] { game }.Union(otherGames).ToArray();

        if (!IsGameFactMethod(testMethod) && GameInstallProbe.GetSkipReason(games) != null)
        {
            var gameNames = string.Join(", ", games.Select(GameInstallProbe.DescribeGame));

            yield return new SkippedTestCase(
                _diagnosticMessageSink,
                discoveryOptions.MethodDisplayOrDefault(),
                TestMethodDisplayOptions.All,
                testMethod,
                $"Requires one or more of the following games to be installed: {gameNames}.");
            yield break;
        }

        // Other attributes share this discoverer without the property, and GetNamedArgument
        // throws for them, so read it from the attribute instance. A set Skip (explicit or a missing
        // install) takes precedence, so the graphics reason applies only to a test that would otherwise run.
        if (factAttribute is IReflectionAttributeInfo { Attribute: GameFactAttribute { Skip: null, RequiresGraphicsDevice: true } }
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

    private static bool IsGameFactMethod(ITestMethod testMethod)
    {
        return testMethod.Method.GetCustomAttributes(typeof(GameFactAttribute).AssemblyQualifiedName!).Any();
    }
}
