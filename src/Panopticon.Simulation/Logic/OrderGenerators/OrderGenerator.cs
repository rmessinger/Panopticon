#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Panopticon.Graphics;
using Panopticon.Graphics.Cameras;
using Panopticon.Graphics.Rendering;
using Panopticon.Input;
using Panopticon.Logic.Object;

namespace Panopticon.Logic.OrderGenerators;

public abstract class OrderGenerator(IGame game) : IOrderGenerator
{
    public abstract bool CanDrag { get; }

    protected Vector3 WorldPosition { get; private set; }
    protected GameObject? WorldObject { get; private set; }
    protected IGame Game => game;
    protected Player? LocalPlayer => game.Scene3D.LocalPlayer;
    protected IReadOnlyCollection<GameObject>? SelectedUnits => LocalPlayer?.SelectedUnits;

    protected CursorMappingPolicy CursorPolicy => Game.GraphicsSettings?.CursorPolicy ?? CursorMappingPolicy.Legacy;

    /// <summary>Test seam that replaces the terrain passability query. Null uses the live terrain.</summary>
    internal Func<Vector3, bool>? ImpassableAtOverride { get; set; }

    public abstract OrderGeneratorResult TryActivate(IScene3D scene, KeyModifiers keyModifiers);
    public abstract string? GetCursor(KeyModifiers keyModifiers);

    public virtual void BuildRenderList(RenderList renderList, Camera camera, in TimeInterval gameTime) { }
    public virtual void UpdateDrag(Vector3 position) { }

    public virtual void UpdatePosition(Vector2 mousePosition, Vector3 worldPosition)
    {
        WorldPosition = worldPosition;
        WorldObject = game.Selection.FindClosestObject(mousePosition);
    }

    /// <summary>Sets the hover context that <see cref="UpdatePosition"/> would otherwise derive from the mouse.</summary>
    internal void SetHoverTargetForTest(Vector3 worldPosition, GameObject? worldObject)
    {
        WorldPosition = worldPosition;
        WorldObject = worldObject;
    }

    protected bool IsTerrainImpassable(Vector3 position)
    {
        if (ImpassableAtOverride != null)
        {
            return ImpassableAtOverride(position);
        }

        return Game.Scene3D?.Terrain?.ImpassableAt(position) == true;
    }

    protected bool AnySelectedUnitCanTraverseCliffs()
    {
        return SelectedUnits?.Any(u =>
            u.Definition.LocomotorSets.Values
                .SelectMany(t => t.Locomotors)
                .Select(l => l.Value)
                .Any(l => l.Surfaces.HasFlag(Surfaces.Cliff))) == true;
    }
}
