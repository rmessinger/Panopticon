using System;
using Panopticon.Data.Dds;
using Panopticon.Utilities;
using Xunit;

namespace Panopticon.Tests.Data.Dds;

public class Bc7DecoderTests
{
    [Fact]
    public void OracleVectorsDecodeBitExactly()
    {
        AssertVector("0114532b6e3d279431495efa168339d8", "493d52ff312e3cff89c3b3ff8bcaaaffad7badff956c97ff89c3b3ff8dd2a0ff181f26ffad9c9cff8a7279ff92e08dffa18e90ffad9c9cff8a7279ff8a7279ff");
        AssertVector("01ffd26182a1929a2b591c5c62a1a6ef", "b82684ff843142ff865483ff817295ffa72a6effa72a6eff865483ff8b3873ff843142ffa867a4ff4787beff78aab6ff4787beff089cceff4787beff8971acff");
        AssertVector("02ebefda2d9f2c6ae888c5aa4aae72d7", "babfa6ffddda96ffd02a72ffc2264fffe9e291ffc6c8a1ffbe2543ffbe2543fffff387ffc6c8a1ffd02a72ffcc2967ffd1d09cfffff387ffc2264fffc7275aff");
        AssertVector("029ae47653588074c5b22da54b4fc0f5", "5d669eff615eb0ffa633b1ffaf23b1ff537779ff5d669effaf23b1ff8762b1ff4a8756ff586f8bffb914b1ffb914b1ff4f7f68ff537779ff7e72b1ff9c42b1ff");
        AssertVector("04c12eab03b537d83b32e276859b21d9", "00528cff00528cff95b070ffdede63ff95b070ff49807fff95b070ffa1deceff29de21ff29de21ffa1deceff4edebdff29de21ff00deadff4edebdffa1deceff");
        AssertVector("04cbfb8ecff7462724dfecff46e51b49", "297bceff297bceff447bc8ff447bc8ff447bc8ff607bc3ff7b7bbdff9c21deffff18ceff73eff7ffe721ffffb521e9ffff18ceffce21f4ffb521e9ffe721ffff");
        AssertVector("084b50000c771d5cacb38840faa806ea", "25b9d7ff311703ff50d6b2ff33c3cbff008210ff105f0cff105f0cff42ccbeff42ccbeff105f0cff25b9d7ff25b9d7ff42ccbeff42ccbeff42ccbeff50d6b2ff");
        AssertVector("088fe9bc547ac61a1b562190ba6f290d", "c6d20cff53c741ffd1af25ffe96757ff53c741ff6c7c42ff6c7c42ffd1af25ffd1af25ff5fa341ffde8a3effc6d20cffd1af25ffe96757ffc6d20cffc6d20cff");
        AssertVector("1089a07a24b64b7ecdaf3db1f1fec9cb", "4a4239893d6557ef2e8a76b34a42396121ad949d21ad949d21ad94b32e8a76ef2e8a76db3d6557ef2e8a76ef21ad94b321ad94b33d6557ef3d65578921ad94db");
        AssertVector("b03a293bfb15ef4a554c456d9a98aaea", "806eb3af80529cd6c799d87180a7e35e80a7e35e808bcc85a4a7e35ea48bcc85a4529cd6a47cbf9ba46eb3af5d99d871a46eb3af8099d871a46eb3afa4b5ef4a");
        AssertVector("2086523b3ac9ef7848adbcc9c23cefa6", "0cdb263120c9693b36b5b03b36b5b01e36b5b03b20c9691e20c9691e20c9693b36b5b01e4aa3f31e20c969284aa3f31e0cdb262820c9693136b5b02820c96928");
        AssertVector("60a7a26b136b2953c0494acb62b4db39", "8e5c624eca5c624e50425d778e365a8bca5c624e8e505f6214425d77505c624e14505f6250505f628e425d7714425d778e505f6250505f6214425d77ca505f62");
        AssertVector("40277683bd0e6a5d883397c9cb3e18ff", "a156817fa7775595a04f8c7aa04f8c7aa56f5f90a87e4a9aa87e4a9aac9728aaab9033a5ac9728aaafa811b5a04f8c7aa77755959d3ea46fb0b006bab0b006ba");
        AssertVector("40381fbc3b1db7a5fb2e82f3253a944f", "e9a96494f9778f4bf87c8b52e4b758a8e4b758a8ee9a717ee6b25ca1f9778f4be9a96494e4b758a8f18f7a6ee6b25ca1e7ad609aef957577f9778f4be7ad609a");
        AssertVector("80b3491acbb0a6f3a4b7af599564ae20", "3b679e9c4237cacc3496756d3b679e9c4237caccd75d24d74908f3fb3496756dd07165b0c39aeb61ca86aa884237cacc3496756dd75d24d74237cacc3496756d");
        AssertVector("8052603ce5602c0d4114978c730e1a80", "08cba228464b3d5c650c0c7508cba228650c0c75278c714108cba22808cba228b45f0f45464b3d5c278c714108cba228e7340c4de7340c4de7340c4d464b3d5c");
        AssertBlock(new byte[16], new byte[64]);
    }

    [Fact]
    public void PartialBc7BlocksClipAtImageEdges()
    {
        var mip = new TextureMipMapData(new byte[64], 32, 64, 5, 5);
        using var image = DdsBlockDecoder.DecodeBaseMip(mip, DdsImageFormat.Bc7);
        Assert.Equal(5, image.Width);
        Assert.Equal(5, image.Height);
    }

    private static void AssertVector(string block, string expected)
    {
        AssertBlock(Convert.FromHexString(block), Convert.FromHexString(expected));
    }

    private static void AssertBlock(byte[] block, byte[] expected)
    {
        var actual = new byte[64];
        Bc7Decoder.DecodeBlock(block, actual);
        Assert.Equal(expected, actual);
    }
}
