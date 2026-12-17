using System.Globalization;

namespace FileSynchronizer.Core.Models;

public static class ByteFormatter
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static string Format(long bytes, IFormatProvider? provider = null)
    {
        if (bytes <= 0)
        {
            return "0 B";
        }

        var formatProvider = provider ?? CultureInfo.CurrentCulture;

        if (bytes < 1024)
        {
            return $"{bytes.ToString(formatProvider)} B";
        }

        decimal value = bytes;
        int unitIndex = 0;

        while (value >= 1024 && unitIndex < Units.Length - 1)
        {
            value /= 1024;
            unitIndex++;
        }

        return $"{value.ToString("N1", formatProvider)} {Units[unitIndex]}";
    }
}
