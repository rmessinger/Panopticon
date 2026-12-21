using System;
using System.IO;
using System.Runtime.CompilerServices;
using Panopticon.FileFormats;
using Xunit;

namespace Panopticon.Tests.Network;

public class BinaryWriterEnumTests
{
    private enum ByteEnum : byte
    {
        Low = 1,
        High = 0xFE,
    }

    private enum SByteEnum : sbyte
    {
        Negative = -2,
        Positive = 5,
    }

    private enum ShortEnum : short
    {
        Negative = -300,
    }

    private enum UShortEnum : ushort
    {
        High = 0xFFF0,
    }

    private enum IntEnum : int
    {
        Negative = -2,
        Ordinary = 0x01020304,
    }

    private enum UIntEnum : uint
    {
        High = 0x80000001,
    }

    private enum LongEnum : long
    {
        Negative = -2,
    }

    private enum ULongEnum : ulong
    {
        High = 0xFEDCBA9876543210,
    }

    [Fact]
    public void WriteEnumAsUInt32_ByteBacked_ZeroExtends()
    {
        Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x00 }, Capture(w => w.WriteEnumAsUInt32(ByteEnum.Low)));
        Assert.Equal(new byte[] { 0xFE, 0x00, 0x00, 0x00 }, Capture(w => w.WriteEnumAsUInt32(ByteEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt32_SByteBacked_SignExtends()
    {
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }, Capture(w => w.WriteEnumAsUInt32(SByteEnum.Negative)));
        Assert.Equal(new byte[] { 0x05, 0x00, 0x00, 0x00 }, Capture(w => w.WriteEnumAsUInt32(SByteEnum.Positive)));
    }

    [Fact]
    public void WriteEnumAsUInt32_ShortBacked_SignExtends()
    {
        Assert.Equal(new byte[] { 0xD4, 0xFE, 0xFF, 0xFF }, Capture(w => w.WriteEnumAsUInt32(ShortEnum.Negative)));
    }

    [Fact]
    public void WriteEnumAsUInt32_UShortBacked_ZeroExtends()
    {
        Assert.Equal(new byte[] { 0xF0, 0xFF, 0x00, 0x00 }, Capture(w => w.WriteEnumAsUInt32(UShortEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt32_IntBacked_WritesUnchanged()
    {
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }, Capture(w => w.WriteEnumAsUInt32(IntEnum.Negative)));
        Assert.Equal(new byte[] { 0x04, 0x03, 0x02, 0x01 }, Capture(w => w.WriteEnumAsUInt32(IntEnum.Ordinary)));
    }

    [Fact]
    public void WriteEnumAsUInt32_UIntBacked_WritesHighValueUnchanged()
    {
        Assert.Equal(new byte[] { 0x01, 0x00, 0x00, 0x80 }, Capture(w => w.WriteEnumAsUInt32(UIntEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt32_LongBacked_SignExtendsThenTruncates()
    {
        Assert.Equal(new byte[] { 0xFE, 0xFF, 0xFF, 0xFF }, Capture(w => w.WriteEnumAsUInt32(LongEnum.Negative)));
    }

    [Fact]
    public void WriteEnumAsUInt32_ULongBacked_TruncatesToLowWord()
    {
        Assert.Equal(new byte[] { 0x10, 0x32, 0x54, 0x76 }, Capture(w => w.WriteEnumAsUInt32(ULongEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt16_ByteBacked_ZeroExtends()
    {
        Assert.Equal(new byte[] { 0xFE, 0x00 }, Capture(w => w.WriteEnumAsUInt16(ByteEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt16_SByteBacked_SignExtends()
    {
        Assert.Equal(new byte[] { 0xFE, 0xFF }, Capture(w => w.WriteEnumAsUInt16(SByteEnum.Negative)));
    }

    [Fact]
    public void WriteEnumAsUInt16_ShortBacked_SignExtends()
    {
        Assert.Equal(new byte[] { 0xD4, 0xFE }, Capture(w => w.WriteEnumAsUInt16(ShortEnum.Negative)));
    }

    [Fact]
    public void WriteEnumAsUInt16_UShortBacked_ZeroExtends()
    {
        Assert.Equal(new byte[] { 0xF0, 0xFF }, Capture(w => w.WriteEnumAsUInt16(UShortEnum.High)));
    }

    [Fact]
    public void WriteEnumAsUInt16_IntBacked_TruncatesToLowWord()
    {
        Assert.Equal(new byte[] { 0x04, 0x03 }, Capture(w => w.WriteEnumAsUInt16(IntEnum.Ordinary)));
    }

    [Fact]
    public void WriteEnumAsUInt16_LongBacked_SignExtendsThenTruncates()
    {
        Assert.Equal(new byte[] { 0xFE, 0xFF }, Capture(w => w.WriteEnumAsUInt16(LongEnum.Negative)));
    }

    [Fact]
    public void WriteEnumAsUInt16_ULongBacked_TruncatesToLowWord()
    {
        Assert.Equal(new byte[] { 0x10, 0x32 }, Capture(w => w.WriteEnumAsUInt16(ULongEnum.High)));
    }

    [Fact]
    public void WriteEnum_DoesNotMutateSourceValue()
    {
        var value = SByteEnum.Negative;

        _ = Capture(w => w.WriteEnumAsUInt32(value));
        _ = Capture(w => w.WriteEnumAsUInt16(value));

        Assert.Equal(SByteEnum.Negative, value);
    }

    private static byte[] Capture(Action<BinaryWriter> write)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            StackResidue.Fill();
            write(writer);
        }

        return stream.ToArray();
    }
}

/// <summary>
/// Leaves non-zero bytes in the stack region that the next writer call uses, so an
/// enum read wider than its storage observes residue instead of zeros.
/// </summary>
internal static class StackResidue
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Fill()
    {
        Span<byte> residue = stackalloc byte[1024];
        residue.Fill(0xA5);
    }
}
