#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Panopticon.Content;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.W3d;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;
using Panopticon.Mathematics;

namespace Panopticon.Client;

/// <summary>
/// The tyre meshes of one model, CPU-imported once and shared by every drawable of that model.
/// Each tyre carries a bounding sphere in its vertex space that encloses every imported vertex.
/// A failed import is permanent for the model and logged once.
/// </summary>
internal sealed class WheelTyreModel
{
    /// <summary>Added to every tyre sphere radius so the vertex check tolerates float rounding.</summary>
    private const float BoundSlack = 1e-3f;

    private static readonly ConditionalWeakTable<Model, WheelTyreModel> Entries = new();

    private static readonly NLog.Logger Logger = NLog.LogManager.GetCurrentClassLogger();

    internal WheelTyreModel(IReadOnlyList<TyreMesh> tyres)
    {
        Tyres = tyres;
    }

    /// <summary>Selected tyres in sub-object order; empty when the import failed.</summary>
    public IReadOnlyList<TyreMesh> Tyres { get; }

    /// <summary>The cached entry for the model, or null when the model has not been imported yet.</summary>
    public static WheelTyreModel? TryGetCached(Model model)
    {
        return Entries.TryGetValue(model, out var entry) ? entry : null;
    }

    /// <summary>The cached entry for the model, importing it on first use.</summary>
    public static WheelTyreModel GetOrImport(Model model, AssetLoadContext loadContext)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(loadContext);

        return Entries.GetValue(model, key => Import(key, loadContext));
    }

    /// <summary>
    /// The authored sphere when it verifiably encloses every vertex, otherwise a sphere fitted to the
    /// vertices. The returned radius always encloses the vertices (BoundSlack included), so
    /// the footprint proof in Drawable can rely on the enclosure. Empty vertices give a non-finite
    /// radius, which callers treat as no usable bound.
    /// </summary>
    internal static TyreBound BoundVertices(Vector3[] vertices, BoundingSphere authored)
    {
        if (vertices.Length == 0)
        {
            return new TyreBound(Vector3.Zero, float.NaN);
        }

        var authoredRadius = authored.Radius + BoundSlack;

        if (float.IsFinite(authoredRadius) && vertices.All(vertex => Vector3.Distance(vertex, authored.Center) <= authoredRadius))
        {
            return new TyreBound(authored.Center, authoredRadius);
        }

        var mean = Vector3.Zero;

        foreach (var vertex in vertices)
        {
            mean += vertex;
        }

        mean /= (float)vertices.Length;

        var radius = 0f;

        foreach (var vertex in vertices)
        {
            radius = MathF.Max(radius, Vector3.Distance(vertex, mean));
        }

        return new TyreBound(mean, radius + BoundSlack);
    }

    private static WheelTyreModel Import(Model model, AssetLoadContext loadContext)
    {
        ImportedModel? imported;

        try
        {
            var importer = new W3dModelImporter(PathResolvers.W3d);
            imported = importer.ImportModel(model.Name, new AssetImportContext(loadContext.FileSystem, loadContext.Language));
        }
        catch (Exception exception)
        {
            Logger.Warn(exception, $"Wheel contacts: CPU import failed for '{model.Name}'; this model keeps its pose.");
            return new WheelTyreModel([]);
        }

        if (imported == null)
        {
            return new WheelTyreModel([]);
        }

        return new WheelTyreModel(SelectTyres(model, imported));
    }

    private static List<TyreMesh> SelectTyres(Model model, ImportedModel imported)
    {
        var tyres = new List<TyreMesh>();

        for (var index = 0; index < model.SubObjects.Length; index++)
        {
            var subObject = model.SubObjects[index];

            if (subObject.RenderObject is not ModelMesh mesh || mesh.Skinned || mesh.Hidden)
            {
                continue;
            }

            if (!subObject.FullName.Contains("TIRE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Imported sub-objects align with Model.SubObjects by index (see Bridge.cs).
            if (index >= imported.SubObjects.Count || imported.SubObjects[index].RenderObject is not ImportedMesh importedMesh)
            {
                continue;
            }

            var positions = new Vector3[importedMesh.Vertices.Count];

            for (var vertex = 0; vertex < positions.Length; vertex++)
            {
                positions[vertex] = importedMesh.Vertices[vertex].Position;
            }

            tyres.Add(new TyreMesh(subObject.Bone?.Index ?? 0, positions, BoundVertices(positions, importedMesh.BoundingSphere)));
        }

        return tyres;
    }

    /// <summary>A sphere in a tyre's vertex space that encloses all of its vertices.</summary>
    internal readonly record struct TyreBound(Vector3 Centre, float Radius);

    /// <summary>One tyre: its bone index, its vertex positions in vertex space, and its verified bound.</summary>
    internal sealed record TyreMesh(int BoneIndex, Vector3[] Vertices, TyreBound Bound);
}
