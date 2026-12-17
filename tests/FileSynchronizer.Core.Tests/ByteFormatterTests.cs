using System.Globalization;
using System.IO;
using FileSynchronizer.Core.Models;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class ByteFormatterTests
{
    [Theory]
    [InlineData(long.MinValue, "0 B")]
    [InlineData(-1L, "0 B")]
    [InlineData(0L, "0 B")]
    [InlineData(1L, "1 B")]
    [InlineData(512L, "512 B")]
    [InlineData(600L, "600 B")]
    [InlineData(1023L, "1023 B")]
    [InlineData(1024L, "1.0 KB")]
    [InlineData(1536L, "1.5 KB")]
    [InlineData(1048576L, "1.0 MB")]
    [InlineData(1073741824L, "1.0 GB")]
    [InlineData(5L * 1024 * 1024 * 1024 * 1024, "5.0 TB")]
    [InlineData(1L * 1024 * 1024 * 1024 * 1024 * 1024, "1.0 PB")]
    [InlineData(long.MaxValue, "8.0 EB")]
    public void Format_InvariantCulture_FormatsExpectedUnits(long bytes, string expected)
    {
        var result = ByteFormatter.Format(bytes, CultureInfo.InvariantCulture);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(1536L, "1,5 KB")]
    [InlineData(1234567890L, "1,1 GB")]
    public void Format_PolishCulture_UsesCommaDecimalSeparator(long bytes, string expected)
    {
        var polishCulture = CultureInfo.GetCultureInfo("pl-PL");

        var result = ByteFormatter.Format(bytes, polishCulture);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void Format_JustBelowOneMegabyte_StaysInKilobytesWithRoundingAndGrouping()
    {
        var result = ByteFormatter.Format(1024L * 1024 - 1, CultureInfo.InvariantCulture);

        Assert.Equal("1,024.0 KB", result);
    }

    [Fact]
    public void Format_NullProvider_UsesCurrentCulture()
    {
        var expected = ByteFormatter.Format(1536L, CultureInfo.CurrentCulture);

        var result = ByteFormatter.Format(1536L);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void DriveDeviceInfo_DisplayName_WithLabel_ContainsFormattedFreeSpace()
    {
        var drive = new DriveDeviceInfo
        {
            RootPath = @"E:\",
            VolumeName = "KINGSTON",
            VolumeSerialNumber = "A1B2-C3D4",
            DriveType = DriveType.Removable,
            DriveFormat = "exFAT",
            TotalSize = 32L * 1024 * 1024 * 1024,
            AvailableFreeSpace = 1536L,
            IsReady = true
        };

        var expectedFree = ByteFormatter.Format(drive.AvailableFreeSpace);

        Assert.Contains(expectedFree, drive.DisplayName);
        Assert.Equal($"KINGSTON (E:\\) [{expectedFree} wolne]", drive.DisplayName);
    }
}
