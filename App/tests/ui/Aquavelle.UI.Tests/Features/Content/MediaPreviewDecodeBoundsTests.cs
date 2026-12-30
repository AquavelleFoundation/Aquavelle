// SPDX-License-Identifier: MPL-2.0
using System.Buffers.Binary;
using System.Reflection;
using Aquavelle.UI.Features.Content;

namespace Aquavelle.UI.Tests.Features.Content;

/// <summary>Processed PNG header and allocation-plan cases; these do not invoke a native bitmap decoder.</summary>
public sealed class MediaPreviewDecodeBoundsTests
{
    [Theory]
    [InlineData(960, 1920, true, 512)]
    [InlineData(1920, 960, false, 512)]
    [InlineData(1, 2048, true, 1)]
    [InlineData(2048, 1, false, 1)]
    [InlineData(2, 2048, true, 1)]
    [InlineData(2048, 2, false, 1)]
    [InlineData(2048, 2048, true, 1024)]
    [InlineData(128, 64, false, 64)]
    [InlineData(64, 128, true, 64)]
    [InlineData(1, 1, true, 1)]
    public void PortraitLandscapeAndThinRenditionsKeepBothPlannedEdgesPositiveWithoutUpscaling(
        int width, int height, bool useWidth, int edge)
    {
        var header = PngHeader((uint)width, (uint)height);
        var original = header.ToArray();
        var plan = ReadPlan(header, header.Length);
        Assert.Equal((useWidth, edge), plan);
        var plannedWidth = plan.UseWidth ? plan.Edge : (long)width * plan.Edge / height;
        var plannedHeight = plan.UseWidth ? (long)height * plan.Edge / width : plan.Edge;
        Assert.InRange(plannedWidth, 1, width);
        Assert.InRange(plannedHeight, 1, height);
        Assert.True(plannedWidth <= 2048 && plannedHeight <= 2048);
        Assert.Equal(original, header);
    }

    [Theory]
    [InlineData(0u, 1u)]
    [InlineData(1u, 0u)]
    [InlineData(2049u, 1u)]
    [InlineData(1u, 2049u)]
    [InlineData(2049u, 2049u)]
    [InlineData(uint.MaxValue, 1u)]
    [InlineData(1u, uint.MaxValue)]
    [InlineData(uint.MaxValue, uint.MaxValue)]
    public void EmptyOversizedAndOverflowingDimensionsRefuseBeforeNativeDecode(uint width, uint height)
    {
        var header = PngHeader(width, height);
        AssertInvalid(header, header.Length);
    }

    [Theory]
    [InlineData("signature")]
    [InlineData("ihdr-size")]
    [InlineData("ihdr-first")]
    [InlineData("bit-depth")]
    [InlineData("colour-type")]
    [InlineData("palette-depth")]
    [InlineData("compression")]
    [InlineData("filter")]
    [InlineData("interlace")]
    [InlineData("crc")]
    [InlineData("unavailable-bytes")]
    public void MalformedProcessedHeadersRefuseBeforeNativeDecode(string fault)
    {
        var header = PngHeader(640, 480);
        switch (fault)
        {
            case "signature": header[0] = 0; break;
            case "ihdr-size": header[11] = 12; break;
            case "ihdr-first": header[12] = (byte)'t'; break;
            case "bit-depth": header[24] = 0; break;
            case "colour-type": header[25] = 1; break;
            case "palette-depth": header[24] = 16; header[25] = 3; break;
            case "compression": header[26] = 1; break;
            case "filter": header[27] = 1; break;
            case "interlace": header[28] = 2; break;
            case "crc": break;
            case "unavailable-bytes": break;
            default: throw new ArgumentOutOfRangeException(nameof(fault));
        }
        SetHeaderCrc(header);
        if (fault == "crc") header[32] ^= 1;
        AssertInvalid(header, fault == "unavailable-bytes" ? header.Length + 1 : header.Length);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(24)]
    [InlineData(32)]
    public void TruncatedHeaderRefusesBeforeDimensionOrCrcReads(int available)
    {
        var header = PngHeader(1, 2048)[..available];
        AssertInvalid(header, header.Length);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(0, 2)]
    [InlineData(0, 4)]
    [InlineData(0, 8)]
    [InlineData(0, 16)]
    [InlineData(2, 8)]
    [InlineData(2, 16)]
    [InlineData(3, 1)]
    [InlineData(3, 2)]
    [InlineData(3, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 8)]
    [InlineData(4, 16)]
    [InlineData(6, 8)]
    [InlineData(6, 16)]
    public void LegalProcessedPngColourDepthsKeepTheSameBoundedPlan(int colourType, int bitDepth)
    {
        var header = PngHeader(640, 480);
        header[24] = (byte)bitDepth; header[25] = (byte)colourType;
        SetHeaderCrc(header);
        Assert.Equal((false, 480), ReadPlan(header, header.Length));
    }

    [Fact]
    public void KnownOnePixelIhdrUsesItsOriginalPositiveEdge()
    {
        var header = Convert.FromHexString("89504E470D0A1A0A0000000D49484452000000010000000108060000001F15C489");
        Assert.Equal((true, 1), ReadPlan(header, header.Length));
    }

    private static (bool UseWidth, int Edge) ReadPlan(byte[] header, int length)
    {
        var method = typeof(MediaPreviewViewModel).GetMethod("ReadPreviewDecodePlan", BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return Assert.IsType<(bool UseWidth, int Edge)>(method.Invoke(null, [header, length]));
    }

    private static void AssertInvalid(byte[] header, int length)
    {
        var original = header.ToArray();
        var error = Assert.Throws<TargetInvocationException>(() => ReadPlan(header, length));
        Assert.IsType<InvalidDataException>(error.InnerException);
        Assert.Equal(original, header);
    }

    private static byte[] PngHeader(uint width, uint height)
    {
        byte[] header = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 0, 0, 0, 0, 0,
            8, 6, 0, 0, 0, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(16, 4), width);
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(20, 4), height);
        SetHeaderCrc(header);
        return header;
    }

    private static void SetHeaderCrc(byte[] header)
    {
        uint crc = uint.MaxValue;
        for (var index = 12; index < 29; index++)
        {
            crc ^= header[index];
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0xedb88320u);
        }
        BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(29, 4), ~crc);
    }
}
