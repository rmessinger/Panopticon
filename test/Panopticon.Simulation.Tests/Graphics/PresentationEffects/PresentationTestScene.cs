using System;
using System.Collections.Generic;
using System.Numerics;
using Panopticon.Audio;
using Panopticon.Content.Loaders;
using Panopticon.Data.Map;
using Panopticon.DataStructures;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.ParticleSystems;
using Panopticon.Graphics.ProjectileStreams;
using Panopticon.Graphics.Rendering;
using Panopticon.Graphics.Rendering.Shadows;
using Panopticon.Graphics.Rendering.Water;
using Panopticon.Graphics.Tracers;
using Panopticon.Gui;
using Panopticon.Gui.DebugUI;
using Panopticon.Logic;
using Panopticon.Logic.Object;
using Panopticon.Mathematics;
using Panopticon.Rendering;
using Panopticon.Scripting;
using Panopticon.Settings;
using Panopticon.Terrain;
using Panopticon.Terrain.Roads;
using Player = Panopticon.Logic.Player;
namespace Panopticon.Tests.Graphics.PresentationEffects;

/// <summary>
/// Minimal <see cref="IScene3D"/> for the effect managers: they read only <see cref="Game"/>
/// and <see cref="RenderScene"/>. Every other member fails loudly if touched.
/// </summary>
internal sealed class PresentationTestScene : IScene3D
{
    public PresentationTestScene(IGame game)
    {
        Game = game;
    }

    public IGame Game { get; }
    public RenderScene RenderScene { get; } = new RenderScene();

    public IEditorCameraController EditorCameraController => throw new NotSupportedException();
    public IGameEngine GameEngine => throw new NotSupportedException();
    public SelectionGui SelectionGui => throw new NotSupportedException();
    public DebugOverlay DebugOverlay => throw new NotSupportedException();
    public ParticleSystemManager ParticleSystemManager => throw new NotSupportedException();
    public TracerManager TracerManager => throw new NotSupportedException();
    public ProjectileStreamManager ProjectileStreamManager => throw new NotSupportedException();
    public Camera Camera => throw new NotSupportedException();
    public TacticalView TacticalView => throw new NotSupportedException();
    public MapFile MapFile => throw new NotSupportedException();
    public Panopticon.Terrain.Terrain Terrain => throw new NotSupportedException();
    public IQuadtree<GameObject> Quadtree => throw new NotSupportedException();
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
    public Player LocalPlayer => throw new NotSupportedException();
    public Panopticon.Navigation.Navigation Navigation => throw new NotSupportedException();
    public AudioSystem Audio => throw new NotSupportedException();
    public AssetLoadContext AssetLoadContext => throw new NotSupportedException();
    public Radar Radar => throw new NotSupportedException();
    public GameObject BuildPreviewObject { get; set; }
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
