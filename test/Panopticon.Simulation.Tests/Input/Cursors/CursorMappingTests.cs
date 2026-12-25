using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Reflection;
using System.Text;
using Panopticon.Audio;
using Panopticon.Content;
using Panopticon.Content.Loaders;
using Panopticon.Data.Ini;
using Panopticon.Data.Map;
using Panopticon.DataStructures;
using Panopticon.DataStructures;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Graphics.ProjectileStreams;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Rendering.Shadows;
using Panopticon.Graphics.Rendering.Water;
using Panopticon.Graphics.Tracers;
using Panopticon.Gui;
using Panopticon.Gui.ControlBar;
using Panopticon.Gui.DebugUI;
using Panopticon.Gui.Wnd;
using Panopticon.Gui.Wnd.Controls;
using Panopticon.Input;
using Panopticon.Input.Cursors;
using Panopticon.IO;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Logic.OrderGenerators;
using Panopticon.Logic.Orders;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Scripting;
using Panopticon.Settings;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Panopticon.Tests.Content;
using Xunit;
using Player = Panopticon.Logic.Player;

namespace Panopticon.Tests.CursorSeam;

/// <summary>
/// X3-5 hover-context cursor mapping. Covers the 21 convention rows under both presets through
/// the policy helpers in <see cref="Cursors"/>, real order generators driven headlessly, the
/// canonical <c>Enhanced</c> resolution through <see cref="CursorManager"/>, and the gap-closure
/// and guardrail cases from the X3 audit.
/// </summary>
public class CursorMappingTests : MockedGameTest
{
    private const string MouseIniPath = @"Data\INI\Mouse.ini";

    private static readonly string[] CanonicalEnhancedNames =
    {
        "pointer", "select", "move", "no-action", "attack", "attack-move", "force-attack", "guard",
        "enter", "repair", "capture", "gather", "sell", "rally", "waypoint", "place-valid",
        "place-invalid", "ability-valid", "ability-invalid", "minimap",
        "scroll0", "scroll1", "scroll2", "scroll3", "scroll4", "scroll5", "scroll6", "scroll7",
    };

    public static TheoryData<OrderType?, string> EnhancedOrderCursors => new()
    {
        { OrderType.Zero, "pointer" },
        { OrderType.SetSelection, "select" },
        { OrderType.MoveTo, "move" },
        { OrderType.AttackObject, "attack" },
        { OrderType.AttackMove, "attack-move" },
        { OrderType.ForceAttackObject, "force-attack" },
        { OrderType.ForceAttackGround, "force-attack" },
        { OrderType.Enter, "enter" },
        { OrderType.RepairVehicle, "repair" },
        { OrderType.RepairStructure, "repair" },
        { OrderType.ResumeBuild, "repair" },
        { OrderType.GatherDumpSupplies, "gather" },
        { OrderType.SetRallyPoint, "rally" },
        { OrderType.AddWaypoint, "waypoint" },
        { OrderType.DirectParticleCannon, "ability-valid" },
        { null, "no-action" },
    };

    public static TheoryData<OrderType?, string> LegacyOrderCursors => new()
    {
        { OrderType.Zero, "Arrow" },
        { OrderType.SetSelection, "Arrow" },
        { OrderType.MoveTo, "Move" },
        { OrderType.AttackObject, "AttackObj" },
        { OrderType.AttackMove, "AttackMove" },
        { OrderType.ForceAttackObject, "ForceAttackObj" },
        { OrderType.ForceAttackGround, "ForceAttackGround" },
        { OrderType.Enter, "EnterFriendly" },
        { OrderType.RepairVehicle, "GetRepaired" },
        { OrderType.RepairStructure, "DoRepair" },
        { OrderType.ResumeBuild, "ResumeConstruction" },
        { OrderType.GatherDumpSupplies, "EnterFriendly" },
        { OrderType.SetRallyPoint, "SetRallyPoint" },
        { OrderType.AddWaypoint, "Waypoint" },
        { OrderType.DirectParticleCannon, "ParticleUplinkCannon" },
        { null, "GenericInvalid" },
    };

    public static TheoryData<string> CanonicalNames() => new(CanonicalEnhancedNames);

    public static TheoryData<string, bool, string> EnhancedSpecialPowerCursors => new()
    {
        { "CaptureBuilding", true, "capture" },
        { "CaptureBuilding", false, "no-action" },
        { "EnterFriendly", true, "enter" },
        { "EnterAggressive", true, "enter" },
        { "Move", true, "move" },
        { "Guard", true, "guard" },
        { "Hack", true, "ability-valid" },
        { "SnipeVehicle", true, "ability-valid" },
        { "LaserGuidedMissiles", true, "ability-valid" },
        { "Defector", true, "ability-valid" },
        { "", true, "ability-valid" },
        { "Hack", false, "ability-invalid" },
        { "", false, "ability-invalid" },
    };

    [Theory]
    [MemberData(nameof(EnhancedOrderCursors))]
    public void EnhancedOrderMappingCoversEveryConventionRow(OrderType? orderType, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForOrder(orderType, CursorMappingPolicy.Enhanced));
    }

    [Theory]
    [MemberData(nameof(LegacyOrderCursors))]
    public void LegacyOrderMappingIsUnchanged(OrderType? orderType, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForOrder(orderType, CursorMappingPolicy.Legacy));
    }

    [Fact]
    public void CtrlForceFireSelectsForceAttackOnlyUnderEnhanced()
    {
        Assert.Equal("force-attack", Cursors.CursorForOrder(OrderType.AttackObject, CursorMappingPolicy.Enhanced, forceFire: true));
        Assert.Equal("AttackObj", Cursors.CursorForOrder(OrderType.AttackObject, CursorMappingPolicy.Legacy, forceFire: true));
    }

    [Theory]
    [InlineData(true, "guard")]
    [InlineData(false, "no-action")]
    public void GuardCommandMapsToGuardCursorWhenValid(bool isValid, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForCommand(CommandType.Guard, CursorMappingPolicy.Enhanced, isValid));
        Assert.Equal(expected, Cursors.CursorForCommand(CommandType.GuardWithoutPursuit, CursorMappingPolicy.Enhanced, isValid));
        Assert.Equal(expected, Cursors.CursorForCommand(CommandType.GuardFlyingUnitsOnly, CursorMappingPolicy.Enhanced, isValid));
    }

    [Theory]
    [InlineData(true, "sell")]
    [InlineData(false, "no-action")]
    public void SellCommandMapsToSellCursorWhenValid(bool isValid, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForCommand(CommandType.Sell, CursorMappingPolicy.Enhanced, isValid));
    }

    [Fact]
    public void CommandHookReturnsNullForUnhandledCommandsAndUnderLegacy()
    {
        Assert.Null(Cursors.CursorForCommand(CommandType.None, CursorMappingPolicy.Enhanced));
        Assert.Null(Cursors.CursorForCommand(CommandType.Guard, CursorMappingPolicy.Legacy));
        Assert.Null(Cursors.CursorForCommand(CommandType.Sell, CursorMappingPolicy.Legacy));
    }

    [Theory]
    [InlineData(true, "place-valid")]
    [InlineData(false, "place-invalid")]
    public void PlacementRowsUseValidAndInvalidCursors(bool isValid, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForPlacement(isValid, CursorMappingPolicy.Enhanced));
        Assert.Null(Cursors.CursorForPlacement(isValid, CursorMappingPolicy.Legacy));
    }

    [Theory]
    [MemberData(nameof(EnhancedSpecialPowerCursors))]
    public void EnhancedSpecialPowerMappingCoversCaptureAbilityAndFallback(string cursorName, bool isValid, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForSpecialPower(cursorName, "InvalidName", isValid, CursorMappingPolicy.Enhanced));
    }

    [Theory]
    [InlineData("CaptureBuilding", "SCCInvalid", true)]
    [InlineData("Hack", "", false)]
    [InlineData("", "", true)]
    public void LegacySpecialPowerReturnsRawCursorNamesVerbatim(string cursorName, string invalidCursorName, bool isValid)
    {
        var expected = isValid ? cursorName : invalidCursorName;

        Assert.Equal(expected, Cursors.CursorForSpecialPower(cursorName, invalidCursorName, isValid, CursorMappingPolicy.Legacy));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "pointer")]
    [InlineData(CursorMappingPolicy.Legacy, "Arrow")]
    public void PointerNameFollowsPolicy(CursorMappingPolicy policy, string expected)
    {
        Assert.Equal(expected, Cursors.PointerForPolicy(policy));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "scroll")]
    [InlineData(CursorMappingPolicy.Legacy, "Scroll")]
    public void ScrollNameFollowsPolicy(CursorMappingPolicy policy, string expected)
    {
        Assert.Equal(expected, Cursors.ScrollForPolicy(policy));
    }

    [Theory]
    [InlineData(false, "minimap")]
    [InlineData(true, "move")]
    public void EnhancedMinimapCursorReflectsSelection(bool hasSelectedUnits, string expected)
    {
        Assert.Equal(expected, Cursors.CursorForMinimap(hasSelectedUnits, CursorMappingPolicy.Enhanced));
        Assert.Equal("Arrow", Cursors.CursorForMinimap(hasSelectedUnits, CursorMappingPolicy.Legacy));
    }

    [Theory]
    [MemberData(nameof(CanonicalNames))]
    public void EveryEnhancedCursorNameResolvesToEmbeddedArt(string cursorName)
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        var entry = manager.ResolveCursorEntry(cursorName);

        Assert.NotNull(entry);
        Assert.Same(EnhancedCursorFileSystem.Instance, entry!.FileSystem);
        Assert.Equal(cursorName + ".ani", Path.GetFileName(entry.FilePath));
    }

    [Fact]
    public void EnhancedScrollRowResolvesEightDirectionsThroughCursorManager()
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        for (var direction = 0; direction < 8; direction++)
        {
            var entry = manager.ResolveCursorEntry(Cursors.ScrollForPolicy(CursorMappingPolicy.Enhanced), direction);

            Assert.NotNull(entry);
            Assert.Same(EnhancedCursorFileSystem.Instance, entry!.FileSystem);
            Assert.Equal($"scroll{direction}.ani", Path.GetFileName(entry.FilePath));
        }
    }

    [Fact]
    public void LegacyScrollRowKeepsOriginalMouseCursorFiles()
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        for (var direction = 0; direction < 8; direction++)
        {
            var entry = manager.ResolveCursorEntry(Cursors.ScrollForPolicy(CursorMappingPolicy.Legacy), direction);

            Assert.NotNull(entry);
            Assert.Same(files, entry!.FileSystem);
            Assert.Equal($"SCCScroll{direction}.ani", Path.GetFileName(entry.FilePath));
        }
    }

    [Fact]
    public void EnhancedArrowNameNoLongerAliasesBuiltInPointer()
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        // The removed LegacyImageAliases bridge used to map SCCPointer to pointer.ani here.
        var arrow = manager.ResolveCursorEntry("Arrow");

        Assert.NotNull(arrow);
        Assert.Same(files, arrow!.FileSystem);
        Assert.Same(EnhancedCursorFileSystem.Instance, manager.ResolveCursorEntry("pointer")!.FileSystem);
    }

    [Fact]
    public void LegacyResolutionIgnoresCanonicalNames()
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Legacy());

        Assert.Null(manager.ResolveCursorEntry("pointer"));
        Assert.Null(manager.ResolveCursorEntry("select"));
    }

    [Fact]
    public void CanonicalScrollDirectionOutOfRangeThrows()
    {
        var files = CreateLegacyFiles();
        using var manager = CreateManager(files, GraphicsSettings.Enhanced());

        Assert.Throws<ArgumentOutOfRangeException>(() => manager.ResolveCursorEntry("scroll", 8));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "pointer")]
    [InlineData(CursorMappingPolicy.Legacy, "Arrow")]
    public void Row1NoSelectionOverGroundShowsPointer(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "select")]
    [InlineData(CursorMappingPolicy.Legacy, "Arrow")]
    public void Row2HoverOwnSelectableUnitWithoutSelectionShowsSelect(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var unit = NewUnit(h.Local);
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, unit);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "move")]
    [InlineData(CursorMappingPolicy.Legacy, "Move")]
    public void Row3SelectedUnitOverPassableGroundShowsMove(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "no-action")]
    [InlineData(CursorMappingPolicy.Legacy, "GenericInvalid")]
    public void Row4SelectedUnitOverImpassableGroundShowsNoAction(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new UnitOrderGenerator(Generals) { ImpassableAtOverride = _ => true };
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "waypoint", KeyModifiers.Alt)]
    [InlineData(CursorMappingPolicy.Enhanced, "waypoint", KeyModifiers.Shift)]
    [InlineData(CursorMappingPolicy.Legacy, "Waypoint", KeyModifiers.Alt)]
    [InlineData(CursorMappingPolicy.Legacy, "Move", KeyModifiers.Shift)]
    public void Row15ModifierTrackingSelectsWaypointCursor(CursorMappingPolicy policy, string expected, KeyModifiers modifier)
    {
        var h = Harness(policy);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(modifier));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "attack-move")]
    [InlineData(CursorMappingPolicy.Legacy, "AttackMove")]
    public void Row6AttackMoveOverPassableGroundShowsAttackMove(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new AttackMoveOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "no-action")]
    [InlineData(CursorMappingPolicy.Legacy, "AttackMove")]
    public void Gap11AttackMoveOverImpassableTerrainIsPolicyAware(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new AttackMoveOrderGenerator(Generals) { ImpassableAtOverride = _ => true };
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "capture", true)]
    [InlineData(CursorMappingPolicy.Enhanced, "no-action", false)]
    [InlineData(CursorMappingPolicy.Legacy, "CaptureBuilding", true)]
    [InlineData(CursorMappingPolicy.Legacy, "", false)]
    public void Row11CaptureBuildingSpecialPowerCursor(CursorMappingPolicy policy, string expected, bool allowed)
    {
        var h = Harness(policy);
        var generator = NewSpecialPowerGenerator(h, "CaptureBuilding", invalidCursorName: string.Empty, allowedLocation: allowed);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "ability-valid", true)]
    [InlineData(CursorMappingPolicy.Enhanced, "ability-invalid", false)]
    [InlineData(CursorMappingPolicy.Legacy, "Hack", true)]
    [InlineData(CursorMappingPolicy.Legacy, "", false)]
    public void Row18And19AbilityCursorsUseValidAndInvalidStates(CursorMappingPolicy policy, string expected, bool allowed)
    {
        var h = Harness(policy);
        var generator = NewSpecialPowerGenerator(h, "Hack", invalidCursorName: string.Empty, allowedLocation: allowed);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "ability-valid")]
    [InlineData(CursorMappingPolicy.Legacy, "")]
    public void Gap4AreaPowerWithEmptyCursorNameUsesAbilityFallback(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var generator = NewSpecialPowerGenerator(h, string.Empty, invalidCursorName: string.Empty, allowedLocation: true);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "minimap")]
    [InlineData(CursorMappingPolicy.Legacy, "Arrow")]
    public void Row21MinimapOverNothingSelectedShowsMinimapOrArrow(CursorMappingPolicy policy, string expected)
    {
        Harness(policy);

        Assert.Equal(expected, Cursors.CursorForMinimap(false, policy));
    }

    [Fact]
    public void Row21MinimapFollowsActiveGeneratorUnderEnhanced()
    {
        var h = Harness(CursorMappingPolicy.Enhanced);
        var attackMove = new AttackMoveOrderGenerator(Generals);
        var specialPower = NewSpecialPowerGenerator(h, "Hack", string.Empty, allowedLocation: true);

        Assert.Equal("attack-move", Cursors.CursorForMinimap(true, CursorMappingPolicy.Enhanced, attackMove));
        Assert.Equal("ability-valid", Cursors.CursorForMinimap(false, CursorMappingPolicy.Enhanced, specialPower));
    }

    [Fact]
    public void Gap5ShiftAndAltAreTrackedAsSeparateModifiers()
    {
        var handler = new OrderGeneratorInputHandler(null!);

        var shiftDown = handler.HandleMessage(InputMessage.CreateKeyDown(Veldrid.Key.ShiftLeft, default), default);
        Assert.Equal(InputMessageResult.NotHandled, shiftDown);
        Assert.True(handler.KeyModifiers.HasFlag(KeyModifiers.Shift));

        var altDown = handler.HandleMessage(InputMessage.CreateKeyDown(Veldrid.Key.AltRight, default), default);
        Assert.Equal(InputMessageResult.NotHandled, altDown);
        Assert.True(handler.KeyModifiers.HasFlag(KeyModifiers.Alt));

        var ctrlDown = handler.HandleMessage(InputMessage.CreateKeyDown(Veldrid.Key.ControlLeft, default), default);
        Assert.Equal(InputMessageResult.Handled, ctrlDown);
        Assert.True(handler.KeyModifiers.HasFlag(KeyModifiers.Ctrl));

        handler.HandleMessage(InputMessage.CreateKeyUp(Veldrid.Key.ShiftLeft, default), default);
        handler.HandleMessage(InputMessage.CreateKeyUp(Veldrid.Key.AltRight, default), default);
        Assert.False(handler.KeyModifiers.HasFlag(KeyModifiers.Shift));
        Assert.False(handler.KeyModifiers.HasFlag(KeyModifiers.Alt));
    }

    [Fact]
    public void AltAddWaypointExecutionStillThrowsNotImplemented()
    {
        var h = Harness(CursorMappingPolicy.Enhanced);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal("waypoint", generator.GetCursor(KeyModifiers.Alt));
        Assert.Throws<NotImplementedException>(() => generator.TryActivate(h.Scene, KeyModifiers.Alt));
    }

    [Fact]
    public void EnhancedShiftShowsWaypointCursorAndIssuesUnderlyingOrderWithoutThrowing()
    {
        var h = Harness(CursorMappingPolicy.Enhanced);
        h.Local.SelectUnits(new List<GameObject> { NewUnit(h.Local) });
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal("waypoint", generator.GetCursor(KeyModifiers.Shift));
        Assert.NotNull(generator.TryActivate(h.Scene, KeyModifiers.Shift));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "repair")]
    [InlineData(CursorMappingPolicy.Legacy, "GetRepaired")]
    public void Gap9DamagedVehicleOverFriendlyRepairDockShowsRepairCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var ally = new Player(3, null, default, Generals);
        h.Local.Allies.Add(ally);
        var vehicle = NewObject(h.Local, "CM_Vehicle", new[] { ObjectKinds.Vehicle }, 150, 200);
        h.Local.SelectUnits(new List<GameObject> { vehicle });
        var dock = NewObject(ally, "CM_RepairDock", new[] { ObjectKinds.Structure }, 200, 200,
            ("ModuleTag_DockUpdate", new RepairDockUpdateModuleData()));
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, dock);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "select")]
    [InlineData(CursorMappingPolicy.Legacy, "Arrow")]
    public void Gap9HealthyVehicleOverFriendlyRepairDockDoesNotShowRepairCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var ally = new Player(3, null, default, Generals);
        h.Local.Allies.Add(ally);
        var vehicle = NewObject(h.Local, "CM_Vehicle", new[] { ObjectKinds.Vehicle }, 200, 200);
        h.Local.SelectUnits(new List<GameObject> { vehicle });
        var dock = NewObject(ally, "CM_RepairDock", new[] { ObjectKinds.Structure }, 200, 200,
            ("ModuleTag_DockUpdate", new RepairDockUpdateModuleData()));
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, dock);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "gather")]
    [InlineData(CursorMappingPolicy.Legacy, "EnterFriendly")]
    public void Gap8HarvesterOverSuppliedWarehouseShowsGatherCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var harvester = NewObject(h.Local, "CM_Harvester", new[] { ObjectKinds.Harvester }, 100, 100);
        h.Local.SelectUnits(new List<GameObject> { harvester });

        var warehouseData = new SupplyWarehouseDockUpdateModuleData();
        typeof(SupplyWarehouseDockUpdateModuleData)
            .GetProperty(nameof(SupplyWarehouseDockUpdateModuleData.StartingBoxes))!
            .SetValue(warehouseData, 3);
        var warehouse = NewObject(h.Local, "CM_Warehouse", new[] { ObjectKinds.Structure }, 100, 100,
            ("ModuleTag_DockUpdate", warehouseData));
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, warehouse);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "repair")]
    [InlineData(CursorMappingPolicy.Legacy, "DoRepair")]
    public void Row10DozerOverDamagedFriendlyStructureShowsRepairCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var dozer = NewObject(h.Local, "CM_Dozer", new[] { ObjectKinds.Dozer }, 100, 100);
        h.Local.SelectUnits(new List<GameObject> { dozer });
        var structure = NewObject(h.Local, "CM_Structure", new[] { ObjectKinds.Structure }, 150, 200);
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, structure);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "enter")]
    [InlineData(CursorMappingPolicy.Legacy, "EnterFriendly")]
    public void Row9InfantryOverEnterableContainerShowsEnterCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var infantry = NewObject(h.Local, "CM_Infantry", new[] { ObjectKinds.Infantry }, 100, 100);
        h.Local.SelectUnits(new List<GameObject> { infantry });

        var garrisonData = new GarrisonContainModuleData();
        typeof(OpenContainModuleData)
            .GetProperty(nameof(OpenContainModuleData.ContainMax))!
            .SetValue(garrisonData, 2);
        garrisonData.AllowInsideKindOf.Set(ObjectKinds.Infantry, true);
        var container = NewObject(h.Local, "CM_Garrison", new[] { ObjectKinds.Vehicle }, 100, 100,
            ("ModuleTag_Contain", garrisonData));
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, container);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, "rally")]
    [InlineData(CursorMappingPolicy.Legacy, "SetRallyPoint")]
    public void Row14SelectedRallyStructureOverGroundShowsRallyCursor(CursorMappingPolicy policy, string expected)
    {
        var h = Harness(policy);
        var barracks = NewObject(h.Local, "CM_Barracks", new[] { ObjectKinds.Structure, ObjectKinds.AutoRallyPoint }, 100, 100);
        h.Local.SelectUnits(new List<GameObject> { barracks });
        var generator = new UnitOrderGenerator(Generals);
        generator.SetHoverTargetForTest(Vector3.Zero, null);

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Theory]
    [InlineData(CursorMappingPolicy.Enhanced, true, "place-invalid")]
    [InlineData(CursorMappingPolicy.Enhanced, false, "place-valid")]
    [InlineData(CursorMappingPolicy.Legacy, true, null)]
    [InlineData(CursorMappingPolicy.Legacy, false, null)]
    public void Gap3ConstructBuildingCursorFollowsPlacementValidity(CursorMappingPolicy policy, bool placementInvalid, string? expected)
    {
        var h = Harness(policy);
        ProvideHeadlessEngineServices();
        var generator = new ConstructBuildingOrderGenerator(
            new ObjectDefinition("CM_Building"),
            0,
            null!,
            h.Local,
            Generals.GameEngine,
            h.Scene);
        generator.IsPlacementInvalidForTest = placementInvalid;

        Assert.Equal(expected, generator.GetCursor(default));
    }

    [Fact]
    public void Gap6MinimapHoverSetsCursorWhileDispatchIsUnlockedThenRelocks()
    {
        Harness(CursorMappingPolicy.Enhanced);
        ProvideHeadlessEngineServices();

        // An empty cursor source keeps SetCursor from creating SDL cursors while the lock state is checked.
        var cursors = new CursorManager(
            Generals.AssetStore,
            new MemoryFileSystem(),
            null,
            GraphicsSettings.Enhanced(),
            packFileSystemFactory: null,
            enhancedDefaultFileSystem: new MemoryFileSystem());
        typeof(MockedGameTest.TestGame)
            .GetField("<Cursors>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Generals, cursors);

        bool? lockedDuringMinimapMove = null;
        var minimap = new Control { Bounds = new Rectangle(100, 100, 50, 50) };
        minimap.InputCallback = (control, message, context) =>
        {
            if (message.MessageType != WndWindowMessageType.MouseMove)
            {
                return;
            }

            lockedDuringMinimapMove = Generals.Cursors.IsCursorLocked;
            Generals.Cursors.SetCursor(Cursors.EnhancedMinimap, default);
        };

        var root = new Control { Bounds = new Rectangle(0, 0, 800, 600) };
        root.Controls.Add(minimap);
        var windowManager = new WndWindowManager(Generals);
        // PushWindow sizes against the game panel, which the headless host does not have, so the
        // window is stacked directly. Hit testing starts at the window control, so it needs bounds.
        var window = new Window(new Size(800, 600), root, Generals) { Bounds = new Rectangle(0, 0, 800, 600) };
        windowManager.WindowStack.Push(window);

        var handler = new WndInputMessageHandler(windowManager, Generals);
        var result = handler.HandleMessage(InputMessage.CreateMouseMove(new Point2D(120, 120)), default);

        Assert.Equal(InputMessageResult.Handled, result);
        Assert.False(lockedDuringMinimapMove);
        Assert.True(Generals.Cursors.IsCursorLocked);
    }

    [Fact]
    public void GuardCommandStillThrowsNotImplementedInCommandButtonCallback()
    {
        Harness(CursorMappingPolicy.Enhanced);

        Assert.Throws<NotImplementedException>(() =>
            CommandButtonCallback.HandleCommand(
                Generals,
                new CommandButton(CommandType.Guard, new LazyAssetReference<ObjectDefinition>(new ObjectDefinition("CM_Guard"))),
                null!));
    }

    /// <summary>
    /// Supplies the quadtree and input buffer that <see cref="MockedGameTest.TestGame"/> leaves unset.
    /// Both are constructor-only, so they are assigned through their compiler-generated backing fields.
    /// </summary>
    private void ProvideHeadlessEngineServices()
    {
        typeof(GameEngine)
            .GetField("<Quadtree>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Generals.GameEngine, new Quadtree<GameObject>(new RectangleF(-5000, -5000, 10000, 10000)));
        typeof(MockedGameTest.TestGame)
            .GetField("<InputMessageBuffer>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(Generals, new InputMessageBuffer());
    }

    private GameObject NewObject(
        Player owner,
        string name,
        ObjectKinds[] kinds,
        float health,
        float maxHealth,
        params (string Tag, ModuleData Data)[] modules)
    {
        var definition = new ObjectDefinition(name);
        foreach (var kind in kinds)
        {
            definition.KindOf.Set(kind, true);
        }

        definition.Behaviors.Add("ModuleTag_Body",
            new ModuleDataContainer("ModuleTag_Body",
                new ActiveBodyModuleData { MaxHealth = maxHealth, InitialHealth = health },
                ModuleInheritanceMode.Default, inherited: false));

        foreach (var (tag, data) in modules)
        {
            definition.Behaviors.Add(tag, new ModuleDataContainer(tag, data, ModuleInheritanceMode.Default, inherited: false));
        }

        var gameObject = new GameObject(definition, Generals.GameEngine, owner);
        gameObject.UpdateTransform(Vector3.Zero);
        return gameObject;
    }

    private sealed record HarnessState(HeadlessScene Scene, Player Local, Player Enemy);

    private HarnessState Harness(CursorMappingPolicy policy)
    {
        Generals.GraphicsSettings = policy == CursorMappingPolicy.Enhanced
            ? GraphicsSettings.Enhanced()
            : GraphicsSettings.Legacy();

        var local = new Player(1, null, default, Generals);
        var enemy = new Player(2, null, default, Generals);
        local.Enemies.Add(enemy);
        enemy.Enemies.Add(local);

        var scene = new HeadlessScene(Generals) { LocalPlayer = local };
        Generals.Scene3D = scene;
        return new HarnessState(scene, local, enemy);
    }

    private SpecialPowerOrderGenerator NewSpecialPowerGenerator(HarnessState h, string cursorName, string invalidCursorName, bool allowedLocation)
    {
        var allowed = new BitArray<SpecialPowerTarget>();
        allowed.Set(SpecialPowerTarget.Location, allowedLocation);

        var info = new SpecialPowerCursorInformation(
            new SpecialPower(),
            default,
            allowed,
            cursorName,
            invalidCursorName);

        return new SpecialPowerOrderGenerator(
            info,
            null!,
            h.Local,
            Generals.GameEngine,
            SpecialPowerTargetType.Location,
            h.Scene,
            default);
    }

    private GameObject NewUnit(Player owner)
    {
        var definition = new ObjectDefinition("CursorMapping_Vehicle");
        definition.KindOf.Set(ObjectKinds.Vehicle, true);
        definition.Behaviors.Add(
            "ModuleTag_Body",
            new ModuleDataContainer(
                "ModuleTag_Body",
                new ActiveBodyModuleData { MaxHealth = 100, InitialHealth = 100 },
                ModuleInheritanceMode.Default,
                inherited: false));
        definition.Behaviors.Add(
            "ModuleTag_AI",
            new ModuleDataContainer(
                "ModuleTag_AI",
                new AIUpdateModuleData(),
                ModuleInheritanceMode.Default,
                inherited: false));

        var gameObject = new GameObject(definition, Generals.GameEngine, owner);
        gameObject.UpdateTransform(Vector3.Zero);
        return gameObject;
    }

    private static CursorManager CreateManager(MemoryFileSystem files, GraphicsSettings settings)
    {
        return new CursorManager(
            CreateAssetStore(files),
            files,
            null,
            settings,
            packFileSystemFactory: null,
            enhancedDefaultFileSystem: EnhancedCursorFileSystem.Instance);
    }

    private static AssetStore CreateAssetStore(MemoryFileSystem files)
    {
        var assetStore = new AssetStore(
            SageGame.CncGenerals,
            files,
            language: null,
            graphicsDevice: null,
            standardGraphicsResources: null,
            shaderResources: null,
            shaderSetStore: null,
            OnDemandAssetLoadStrategy.None);
        assetStore.PushScope();

        var parser = new IniParser(
            files.GetFile(MouseIniPath)!,
            assetStore,
            SageGame.CncGenerals,
            new IniDataContext(),
            Encoding.UTF8);
        parser.ParseFile();

        return assetStore;
    }

    private static MemoryFileSystem CreateLegacyFiles()
    {
        var files = new MemoryFileSystem();
        files.AddFile(
            MouseIniPath,
            "MouseCursor Scroll\n  Image = SCCScroll\n  Directions = 8\nEnd\n\n"
            + "MouseCursor Arrow\n  Image = SCCPointer\nEnd\n\n");

        for (var direction = 0; direction < 8; direction++)
        {
            files.AddFile(Path.Combine("Data", "Cursors", "SCCScroll" + direction + ".ani"), Array.Empty<byte>());
        }

        files.AddFile(Path.Combine("Data", "Cursors", "SCCPointer.ani"), Array.Empty<byte>());
        return files;
    }

    /// <summary>
    /// Headless <see cref="IScene3D"/>. Only the local player, the owning game, and a null terrain are
    /// reachable from the order generators under test; every other member fails loudly if touched.
    /// </summary>
    internal sealed class HeadlessScene : IScene3D
    {
        public HeadlessScene(IGame game)
        {
            Game = game;
        }

        public Player LocalPlayer { get; set; } = null!;
        public IGame Game { get; set; }
        public Panopticon.Terrain.Terrain Terrain => null!;
        public IGameEngine GameEngine => null!;
        public IEditorCameraController EditorCameraController => throw new NotSupportedException();
        public SelectionGui SelectionGui => throw new NotSupportedException();
        public DebugOverlay DebugOverlay => throw new NotSupportedException();
        public ParticleSystemManager ParticleSystemManager => throw new NotSupportedException();
        public TracerManager TracerManager => throw new NotSupportedException();
        public ProjectileStreamManager ProjectileStreamManager => throw new NotSupportedException();
        public Camera Camera => throw new NotSupportedException();
        public TacticalView TacticalView => throw new NotSupportedException();
        public MapFile MapFile => throw new NotSupportedException();
        public IQuadtree<GameObject> Quadtree => Game.GameEngine.Quadtree;
        public bool ShowTerrain { get; set; }
        public WaterAreaCollection WaterAreas => throw new NotSupportedException();
        public bool ShowWater { get; set; }
        public RoadCollection Roads => throw new NotSupportedException();
        public bool ShowRoads { get; set; }
        public Bridge[] Bridges => throw new NotSupportedException();
        public bool ShowBridges { get; set; }
        public bool FrustumCulling { get; set; }
        public PlayerScriptsList PlayerScripts => throw new NotSupportedException();
        public IGameObjectCollection GameObjects => throw new NotSupportedException();
        public bool ShowObjects { get; set; }
        public bool ShowCashText { get; set; }
        public CameraCollection Cameras => throw new NotSupportedException();
        public WaypointCollection Waypoints => throw new NotSupportedException();
        public WorldLighting Lighting => throw new NotSupportedException();
        public ShadowSettings Shadows => throw new NotSupportedException();
        public WaterSettings Waters => throw new NotSupportedException();
        public IReadOnlyList<Player> Players => throw new NotSupportedException();
        public Panopticon.Navigation.Navigation Navigation => throw new NotSupportedException();
        public AudioSystem Audio => throw new NotSupportedException();
        public AssetLoadContext AssetLoadContext => throw new NotSupportedException();
        public Radar Radar => throw new NotSupportedException();
        public GameObject BuildPreviewObject { get; set; } = null!;
        public RenderScene RenderScene => throw new NotSupportedException();
        public RadarDrawUtil RadarDrawUtil => throw new NotSupportedException();

        public int GetPlayerIndex(Player player) => 0;

        public void LogicTick(in TimeInterval time) => throw new NotSupportedException();

        public void LocalLogicTick(in TimeInterval gameTime, float tickT, in TimeInterval? cameraTime = null) => throw new NotSupportedException();

        public void BuildRenderList(RenderList renderList, Camera camera, in TimeInterval gameTime) => throw new NotSupportedException();

        public void Render(DrawingContext2D drawingContext) => throw new NotSupportedException();

        public GameObject CreateSkirmishPlayerStartingBuilding(in PlayerSetting playerSetting, Player player) => throw new NotSupportedException();

        public void Dispose()
        {
        }
    }
}
