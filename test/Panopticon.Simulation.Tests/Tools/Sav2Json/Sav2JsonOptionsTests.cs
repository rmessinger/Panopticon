using CommandLine;
using Panopticon.Data;
using Panopticon.Tools.Sav2Json;
using Xunit;

namespace Panopticon.Tests.Tools.Sav2Json;

public sealed class Sav2JsonOptionsTests
{
    [Fact]
    public void Parse_PositionalOnly_LeavesGamePathUnset()
    {
        var parsed = Parser.Default.ParseArguments<Program.Options>(["CncGenerals", "x.sav"]);

        var options = Assert.IsType<Parsed<Program.Options>>(parsed).Value;
        Assert.Equal(SageGame.CncGenerals, options.SageGame);
        Assert.Equal("x.sav", options.SaveFilePath);
        Assert.Null(options.GamePath);
    }

    [Fact]
    public void Parse_GamePathOption_SetsGamePathAndKeepsPositionals()
    {
        var parsed = Parser.Default.ParseArguments<Program.Options>(["CncGenerals", "x.sav", "--game-path", "/games/generals"]);

        var options = Assert.IsType<Parsed<Program.Options>>(parsed).Value;
        Assert.Equal(SageGame.CncGenerals, options.SageGame);
        Assert.Equal("x.sav", options.SaveFilePath);
        Assert.Equal("/games/generals", options.GamePath);
    }
}
