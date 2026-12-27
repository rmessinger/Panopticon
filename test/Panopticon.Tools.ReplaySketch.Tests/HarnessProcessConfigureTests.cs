using System.Diagnostics;
using Panopticon.Tools.ReplaySketch.Services;

namespace Panopticon.Tests.Tools.ReplaySketch;

public class HarnessProcessConfigureTests
{
    // Builds the start info without starting a process, so the configure callback is checked headlessly.
    [Fact]
    public void SystemHarnessProcessFactory_AppliesConfigureToStartInfo()
    {
        var factory = new SystemHarnessProcessFactory(startInfo => startInfo.Environment["REPLAYSKETCH_PROBE"] = "configured");

        var startInfo = factory.CreateStartInfo("harness", "--config run.json");

        Assert.Equal("harness", startInfo.FileName);
        Assert.Equal("--config run.json", startInfo.Arguments);
        Assert.Equal("configured", startInfo.Environment["REPLAYSKETCH_PROBE"]);
    }

    [Fact]
    public void SystemHarnessProcessFactory_WithoutConfigure_DoesNotAddProbeVariable()
    {
        var startInfo = new SystemHarnessProcessFactory().CreateStartInfo("harness", "--config run.json");

        Assert.False(startInfo.Environment.ContainsKey("REPLAYSKETCH_PROBE"));
    }
}
