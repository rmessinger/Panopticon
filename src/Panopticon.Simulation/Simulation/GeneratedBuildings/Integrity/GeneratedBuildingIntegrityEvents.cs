#nullable enable

using System;
using Panopticon.Logic;
using Panopticon.Logic.Object;

namespace Panopticon.Simulation.GeneratedBuildings.Integrity;

/// <summary>Raised when a section of a generated building collapses. Frame is the logic frame that evaluated the collapse.</summary>
public sealed class GeneratedBuildingSectionCollapsedEventArgs(GameObject building, string sourceId, int sectionIndex, string sectionId, LogicFrame frame) : EventArgs
{
    public GameObject Building { get; } = building;

    public string SourceId { get; } = sourceId;

    public int SectionIndex { get; } = sectionIndex;

    public string SectionId { get; } = sectionId;

    public LogicFrame Frame { get; } = frame;
}

/// <summary>Raised once per building, after its last section collapses and before the object is removed.</summary>
public sealed class GeneratedBuildingDestroyedEventArgs(GameObject building, string sourceId, LogicFrame frame) : EventArgs
{
    public GameObject Building { get; } = building;

    public string SourceId { get; } = sourceId;

    public LogicFrame Frame { get; } = frame;
}
