using System;
using System.IO;
using System.Linq;
using System.Numerics;
using Panopticon.Content.Importing;
using Panopticon.Content.Loaders;
using Panopticon.Graphics;

namespace Panopticon.Tools.TestHarness;

/// <summary>One LOD bound to one clip, with the posed world of every clip frame. Each view opens its own scene in its own session.</summary>
internal sealed class ElephantScene
{
    private Model? _skinned;

    private ElephantScene(ElephantMesh mesh, WarscapeAnimatedProof.Clip clip, Matrix4x4[][] worlds)
    {
        Mesh = mesh;
        Clip = clip;
        Worlds = worlds;
    }

    public ElephantMesh Mesh { get; }

    public WarscapeAnimatedProof.Clip Clip { get; }

    public Matrix4x4[][] Worlds { get; }

    public int FrameCount => Worlds.Length;

    public static ElephantScene Open(WarscapeAnimatedProof.Session session, string lodPath, string clipPath, ITestHarnessReporter reporter)
    {
        ElephantMesh mesh = ElephantMesh.Load(session, lodPath);
        var failures = 0;
        WarscapeAnimatedProof.Clip? clip = WarscapeAnimatedProof.LoadClip(session, mesh.Imported.Skeleton, clipPath, reporter, ref failures);
        if (clip is null || failures > 0)
        {
            throw new InvalidDataException($"clip '{clipPath}' did not bind to the elephant skeleton.");
        }

        Matrix4x4[][] worlds = WarscapeSkinningComparison.World(clip.Imported, mesh.Bones);
        reporter.Info($"scene '{clipPath}': {worlds.Length} keyframe frame(s), LOD '{mesh.Path}', {mesh.Parts.Sum(part => part.Vertices.Count)} vertices in {mesh.Parts.Count} part(s).");
        return new ElephantScene(mesh, clip, worlds);
    }

    public ElephantFrame Frame(int index)
    {
        if (index < 0 || index >= Worlds.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index), $"frame {index} is outside the clip's {Worlds.Length} frame(s).");
        }

        Matrix4x4[] world = Worlds[index];
        return new ElephantFrame(index, Mesh.Posed(ElephantVersion.Current, world), Mesh.Posed(ElephantVersion.Full, world));
    }

    /// <summary>Largest distance in millimetres between the importer's posed vertices and the engine's skinned instance at one frame.</summary>
    public double EngineDifferenceMm(WarscapeAnimatedProof.Session session, ElephantFrame frame)
    {
        _skinned ??= ImportedModelMaterializer.MaterializeModel(Mesh.Imported, session.Context);
        var subject = new WarscapeAnimatedProof.Subject("elephant engine", _skinned, Mesh.Imported, Clip.Runtime, Matrix4x4.Identity);
        Vector3[][] engine = WarscapeAnimatedProof.SubObjectPoints(session, subject, frame.Index * WarscapeAnimatedProof.FrameStepSeconds);
        double max = 0.0;
        for (int k = 0; k < frame.Current.Length; k++)
        {
            if (engine[k].Length != frame.Current[k].Length)
            {
                throw new InvalidDataException($"part {k}: the engine has {engine[k].Length} vertices, the importer {frame.Current[k].Length}.");
            }

            for (int i = 0; i < engine[k].Length; i++)
            {
                max = Math.Max(max, Vector3.Distance(engine[k][i], frame.Current[k][i]) * 1000.0);
            }
        }

        return max;
    }

    /// <summary>One version of one frame, baked and materialized as an unanimated subject at the proof's world scale.</summary>
    public WarscapeAnimatedProof.Subject Subject(WarscapeAnimatedProof.Session session, ElephantFrame frame, ElephantVersion version)
    {
        ImportedModel baked = Mesh.Bake(
            session.ImportContext.EnabledFeatureGates.ToArray(),
            $"{Mesh.Path}#{frame.Index:0000}-{version}",
            frame.Of(version));
        Model runtime = ImportedModelMaterializer.MaterializeModel(baked, session.Context);
        return new WarscapeAnimatedProof.Subject(
            $"elephant {version}",
            runtime,
            baked,
            null,
            Matrix4x4.CreateScale(WarscapeElephantProof.WorldScale));
    }
}
