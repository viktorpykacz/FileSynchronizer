using System.IO;
using FileSynchronizer.Core.Devices;
using FileSynchronizer.Core.Models;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class UsbPathConversionTests
{
    private static readonly DriveDeviceInfo PendriveE = new()
    {
        RootPath = @"E:\",
        VolumeName = "KINGSTON",
        VolumeSerialNumber = "1234ABCD",
        DriveType = DriveType.Removable,
        DriveFormat = "FAT32",
        TotalSize = 32_000_000_000,
        AvailableFreeSpace = 16_000_000_000,
        IsReady = true
    };

    private static readonly DriveDeviceInfo FixedDriveC = new()
    {
        RootPath = @"C:\",
        VolumeName = "System",
        VolumeSerialNumber = "99887766",
        DriveType = DriveType.Fixed,
        DriveFormat = "NTFS",
        TotalSize = 500_000_000_000,
        AvailableFreeSpace = 200_000_000_000,
        IsReady = true
    };

    private readonly IReadOnlyList<DriveDeviceInfo> _drives = new[] { PendriveE, FixedDriveC };

    [Fact]
    public void TryConvertPathToUsbUri_RemovableSubfolder_ReturnsSerialUriAndMatchedDrive()
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(@"E:\Backup\Docs", _drives);

        Assert.True(isUsb);
        Assert.Equal("usb://SERIAL:1234ABCD/Backup/Docs", usbUri);
        Assert.Equal(PendriveE, matchedDrive);
    }

    [Fact]
    public void TryConvertPathToUsbUri_RemovableRoot_ReturnsUriWithoutTrailingSlash()
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(@"E:\", _drives);

        Assert.True(isUsb);
        Assert.Equal("usb://SERIAL:1234ABCD", usbUri);
        Assert.Equal(PendriveE, matchedDrive);
    }

    [Fact]
    public void TryConvertPathToUsbUri_RemovableWithoutSerial_UsesLabelIdentifier()
    {
        var driveWithoutSerial = PendriveE with { VolumeSerialNumber = string.Empty };
        var drives = new[] { driveWithoutSerial, FixedDriveC };

        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(@"E:\Backup", drives);

        Assert.True(isUsb);
        Assert.Equal("usb://LABEL:KINGSTON/Backup", usbUri);
        Assert.Equal(driveWithoutSerial, matchedDrive);
    }

    [Fact]
    public void TryConvertPathToUsbUri_FixedDrive_ReturnsFalseAndOriginalPath()
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(@"C:\Dane", _drives);

        Assert.False(isUsb);
        Assert.Equal(@"C:\Dane", usbUri);
        Assert.Null(matchedDrive);
    }

    [Fact]
    public void TryConvertPathToUsbUri_AlreadyUsbUri_ReturnsTrueSamePathAndNullDrive()
    {
        const string existingUri = "usb://SERIAL:1234ABCD/X";

        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(existingUri, _drives);

        Assert.True(isUsb);
        Assert.Equal(existingUri, usbUri);
        Assert.Null(matchedDrive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void TryConvertPathToUsbUri_EmptyOrWhitespace_ReturnsFalse(string input)
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(input, _drives);

        Assert.False(isUsb);
        Assert.Equal(input, usbUri);
        Assert.Null(matchedDrive);
    }

    [Fact]
    public void TryConvertPathToUsbUri_UnknownDriveLetter_ReturnsFalse()
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(@"F:\X", _drives);

        Assert.False(isUsb);
        Assert.Equal(@"F:\X", usbUri);
        Assert.Null(matchedDrive);
    }

    [Theory]
    [InlineData(@"e:\Backup", "usb://SERIAL:1234ABCD/Backup")]
    [InlineData(@"e:\Backup\Docs", "usb://SERIAL:1234ABCD/Backup/Docs")]
    public void TryConvertPathToUsbUri_LowercaseDriveLetter_IsCaseInsensitive(string localPath, string expectedUri)
    {
        var (isUsb, usbUri, matchedDrive) = UsbPathResolver.TryConvertPathToUsbUri(localPath, _drives);

        Assert.True(isUsb);
        Assert.Equal(expectedUri, usbUri);
        Assert.Equal(PendriveE, matchedDrive);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GetFriendlyDisplayPath_EmptyOrWhitespace_ReturnsPlaceholder(string path)
    {
        var display = UsbPathResolver.GetFriendlyDisplayPath(path, _drives);

        Assert.Equal("Nie wybrano folderu", display);
    }

    [Fact]
    public void GetFriendlyDisplayPath_StandardPath_ReturnsUnchanged()
    {
        var display = UsbPathResolver.GetFriendlyDisplayPath(@"C:\Dane", _drives);

        Assert.Equal(@"C:\Dane", display);
    }

    [Fact]
    public void GetFriendlyDisplayPath_ConnectedUsbWithSubfolder_ContainsLabelDriveAndSubpath()
    {
        var display = UsbPathResolver.GetFriendlyDisplayPath("usb://SERIAL:1234ABCD/Backup", _drives);

        Assert.Contains("KINGSTON", display);
        Assert.Contains(@"E:\", display);
        Assert.Contains("/Backup", display);
    }

    [Fact]
    public void GetFriendlyDisplayPath_ConnectedUsbRoot_ContainsRootLabel()
    {
        var display = UsbPathResolver.GetFriendlyDisplayPath("usb://SERIAL:1234ABCD", _drives);

        Assert.Contains("/ (katalog główny)", display);
    }

    [Fact]
    public void GetFriendlyDisplayPath_DisconnectedUsb_EndsWithDisconnectedAndContainsIdentifier()
    {
        var display = UsbPathResolver.GetFriendlyDisplayPath("usb://SERIAL:1234ABCD/Backup", Array.Empty<DriveDeviceInfo>());

        Assert.Contains("SERIAL:1234ABCD", display);
        Assert.EndsWith("(odłączony)", display);
    }

    [Fact]
    public void GetFriendlyDisplayPath_ConnectedUsbWithEmptyLabel_ContainsDefaultDriveName()
    {
        var unnamedDrive = PendriveE with { VolumeName = string.Empty };

        var display = UsbPathResolver.GetFriendlyDisplayPath("usb://SERIAL:1234ABCD/Backup", new[] { unnamedDrive });

        Assert.Contains("Pendrive USB", display);
    }

    [Fact]
    public void ResolvePath_SerialWithDashOnOneSide_ResolvesSuccessfully()
    {
        var (success, resolved, error) = UsbPathResolver.ResolvePath("usb://SERIAL:1234-ABCD/X", _drives);

        Assert.True(success);
        Assert.Equal(@"E:\X", resolved);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("usb://KINGSTON/X", @"E:\X")]
    [InlineData("usb://1234ABCD/X", @"E:\X")]
    public void ResolvePath_IdentifierWithoutPrefix_MatchesLabelOrSerial(string uri, string expectedPath)
    {
        var (success, resolved, error) = UsbPathResolver.ResolvePath(uri, _drives);

        Assert.True(success);
        Assert.Equal(expectedPath, resolved);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolvePath_EmptyOrWhitespacePath_ReturnsFailureWithNonEmptyMessage(string path)
    {
        var (success, _, error) = UsbPathResolver.ResolvePath(path, _drives);

        Assert.False(success);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
