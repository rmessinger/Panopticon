namespace Panopticon.Tools.ReplaySketch.Model.Capture;

/// <summary>A crater stamp applied through <c>TerrainLogic.ApplyDeformation</c> before the given capture frame.</summary>
public sealed class CaptureTerrainCrater
{
    public int Frame { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Radius { get; set; } = 10f;
    public float Depth { get; set; } = 2.5f;
}
