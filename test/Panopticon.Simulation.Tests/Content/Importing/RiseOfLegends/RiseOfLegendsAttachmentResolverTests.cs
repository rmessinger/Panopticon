#nullable enable

using System;
using System.Xml.Linq;
using Panopticon.Content.Importing;
using Panopticon.Content.Importing.RiseOfLegends;
using Xunit;

namespace Panopticon.Tests.Content.Importing.RiseOfLegends;

/// <summary>
/// Install-free attachment resolver tests over synthetic catalog documents.
/// Coverage: the full resolution chain (Exist event ref to the Ammo EXISTREF
/// entry to the AMMO row) into the resolved record; exactly one classified
/// diagnostic per failure with no substitute resource for a missing
/// existref, a missing ammo row, and an unresolved window; and the
/// millisecond window classification pinning full-clip coverage as start 0
/// with an end at or past the clip duration.
/// </summary>
public sealed class RiseOfLegendsAttachmentResolverTests
{
    private const string ClipPath = "art/units/synth/Imp_Musk_idle_1.bha";
    private const string UnitKey = "SYNTH";

    private static readonly RiseOfLegendsExistRef[] ExistRefs =
    {
        new("Ammo", "musket", "Imp_Musk_Musket_LOD_0"),
        new("EyeCandy", "sparkle", "absent_candy"),
    };

    [Fact]
    public void Attachment_ResolvesThroughExistRefAndAmmoRow()
    {
        var binding = Binding();
        var attachment = new RiseOfLegendsExistAttachment("grip0 $$$", "musket", 0, 5000);
        var diagnostics = new ExternalImportDiagnostics();

        var resolved = RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding, attachment, AmmoCatalog(), clipDurationSeconds: 4.366663932800293, diagnostics, ClipPath, UnitKey);

        Assert.NotNull(resolved);
        Assert.Empty(diagnostics.Entries);
        Assert.Equal("grip0 $$$", resolved!.Node);
        Assert.Equal("musket", resolved.Ref);
        Assert.Equal("Imp_Musk_Musket_LOD_0", resolved.Ammo.Name);
        Assert.Equal("art/units/Vinci/Imp_Musk_musket_LOD_0.BH3", resolved.Ammo.ModelPath);
        Assert.Equal(0, resolved.StartMilliseconds);
        Assert.Equal(5000, resolved.EndMilliseconds);
    }

    [Fact]
    public void RefWithoutAmmoExistRefEntry_DiagnosesExistrefMissing_AndReturnsNoSubstitute()
    {
        var binding = Binding();
        var attachment = new RiseOfLegendsExistAttachment("grip0 $$$", "sword", 0, 5000);
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding, attachment, AmmoCatalog(), 4.366663932800293, diagnostics, ClipPath, UnitKey));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAttachmentResolver.ExistRefMissingReason, entry.Reason);
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("sword", entry.Slot);
    }

    [Fact]
    public void NonAmmoExistRefType_DiagnosesExistrefMissing()
    {
        var binding = Binding();
        var attachment = new RiseOfLegendsExistAttachment("Bip01", "sparkle", 0, 5000);
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding, attachment, AmmoCatalog(), 4.366663932800293, diagnostics, ClipPath, UnitKey));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(RiseOfLegendsAttachmentResolver.ExistRefMissingReason, entry.Reason);
        Assert.Equal("sparkle", entry.Slot);
    }

    [Fact]
    public void MissingAmmoRow_DiagnosesAmmoRowMissing_AndReturnsNoSubstitute()
    {
        var binding = Binding();
        var attachment = new RiseOfLegendsExistAttachment("grip0 $$$", "musket", 0, 5000);
        var diagnostics = new ExternalImportDiagnostics();
        var emptyCatalog = new RiseOfLegendsAmmoCatalog(AmmoXml(
            """
            <AMMO name="other_row" static_mesh="1">
              <MODEL file=".\\art\\units\\synth\\Other.BH3" />
            </AMMO>
            """));

        Assert.Null(RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding, attachment, emptyCatalog, 4.366663932800293, diagnostics, ClipPath, UnitKey));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.Equal(ExternalImportStatus.ImportedWithDiagnostics, entry.Status);
        Assert.Equal(RiseOfLegendsAmmoCatalog.AmmoRowMissingReason, entry.Reason);
        Assert.Equal(RiseOfLegendsAmmoCatalog.AmmoPath, entry.Path);
        Assert.Equal(UnitKey, entry.UnitKey);
        Assert.Equal("Imp_Musk_Musket_LOD_0", entry.Slot);
    }

    [Theory]
    [InlineData(2643, 5000, 2.643, "a start inside the clip")]
    [InlineData(0, 2642, 2.643, "an end inside the clip")]
    public void PartialWindow_DiagnosesWindowUnresolved_AndReturnsNoSubstitute(int start, int end, double duration, string label)
    {
        var binding = Binding();
        var attachment = new RiseOfLegendsExistAttachment("grip0 $$$", "musket", start, end);
        var diagnostics = new ExternalImportDiagnostics();

        Assert.Null(RiseOfLegendsAttachmentResolver.ResolveAttachment(
            binding, attachment, AmmoCatalog(), duration, diagnostics, ClipPath, UnitKey));

        var entry = Assert.Single(diagnostics.Entries);
        Assert.True(
            string.Equals(entry.Reason, RiseOfLegendsAttachmentResolver.WindowUnresolvedReason, StringComparison.Ordinal),
            $"{label}: expected {RiseOfLegendsAttachmentResolver.WindowUnresolvedReason}, was {entry.Reason}.");
        Assert.Equal(ClipPath, entry.Path);
        Assert.Equal("grip0 $$$", entry.Slot);
    }

    [Theory]
    [InlineData(0, 5000, 4.366663932800293, true)]
    [InlineData(0, 5000, 0.7000001668930054, true)]
    [InlineData(0, 7000, 5.0, true)]
    [InlineData(0, 5000, 5.0, true)]
    [InlineData(1, 5000, 5.0, false)]
    [InlineData(0, 4999, 5.0, false)]
    [InlineData(0, 0, 0.001, false)]
    public void WindowClassification_RequiresStartZeroAndEndAtOrPastTheDuration(int start, int end, double duration, bool expected)
    {
        Assert.Equal(expected, RiseOfLegendsAttachmentResolver.IsFullClipWindow(start, end, duration));
    }

    private static RiseOfLegendsUnitBinding Binding()
    {
        return new RiseOfLegendsUnitBinding(
            UnitKey,
            "art/units/synth/synth_lod_0.BH3",
            null,
            1.8f,
            [])
        {
            ExistRefs = ExistRefs,
        };
    }

    private static RiseOfLegendsAmmoCatalog AmmoCatalog()
    {
        return new RiseOfLegendsAmmoCatalog(AmmoXml(
            """
            <AMMO name="Imp_Musk_Musket_LOD_0" static_mesh="1">
              <MODEL file=".\\art\\units\\Vinci\\Imp_Musk_musket_LOD_0.BH3" />
              <TEXTURE file=".\\art\\units\\Vinci\\Imp_Musk_musket_diffuse_128.tga" role="Simple0" />
            </AMMO>
            """));
    }

    private static XDocument AmmoXml(string row) => XDocument.Parse($"<ROOT>{row}</ROOT>");
}
