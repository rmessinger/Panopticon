using System;
using System.Collections.Generic;
using System.Linq;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Xunit;

namespace Panopticon.Tests.Logic.Object.Weapon;

[Collection("SerialGameTests")]
public sealed class WeaponStateMachineLoggingTests
{
    private const string TemplateName = "WP1241LogProbe";
    private const string TransitionText = "transitioning to state";

    [Fact]
    public void TransitionProducesNoEventWhenMinLevelIsInfo()
    {
        using var capture = new NLogCapture(NLog.LogLevel.Info);
        var machine = NewMachine();
        capture.Clear();

        machine.TransitionToState(WeaponState.Inactive);

        Assert.Empty(capture.EventsContaining(TransitionText));
    }

    [Fact]
    public void TransitionLogsOneDebugEventWhenMinLevelIsDebug()
    {
        using var capture = new NLogCapture(NLog.LogLevel.Debug);
        var machine = NewMachine();
        capture.Clear();

        machine.TransitionToState(WeaponState.Inactive);

        var events = capture.EventsContaining(TransitionText).ToArray();
        var single = Assert.Single(events);
        Assert.Contains(TemplateName, single);
        Assert.Contains(TransitionText, single);
    }

    private WeaponStateMachine NewMachine()
    {
        var game = new MockedGameTest.TestGame(SageGame.CncGenerals);
        var owner = game.GameLogic.CreateObject(new ObjectDefinition("Shooter"), null!);
        var template = new WeaponTemplate { Name = TemplateName };
        var weapon = new Panopticon.Logic.Object.Weapon(owner, template, WeaponSlot.Primary, game.GameEngine);
        return new WeaponStateMachine(new WeaponStateContext(owner, weapon, game.GameEngine));
    }

    private sealed class NLogCapture : IDisposable
    {
        private readonly NLog.Config.LoggingConfiguration? _previousConfiguration;
        private readonly NLog.Targets.MemoryTarget _memoryTarget = new("WeaponStateMachineLoggingTests");

        public NLogCapture(NLog.LogLevel minLevel)
        {
            _previousConfiguration = NLog.LogManager.Configuration;
            var configuration = new NLog.Config.LoggingConfiguration();
            _memoryTarget.Layout = "${message}";
            configuration.AddRule(minLevel, NLog.LogLevel.Fatal, _memoryTarget);
            NLog.LogManager.Configuration = configuration;
        }

        public void Clear()
        {
            _memoryTarget.Logs.Clear();
        }

        public IEnumerable<string> EventsContaining(string substring)
        {
            return _memoryTarget.Logs.Where(l => l.Contains(substring) && l.Contains(TemplateName));
        }

        public void Dispose()
        {
            NLog.LogManager.Configuration = _previousConfiguration;
        }
    }
}
