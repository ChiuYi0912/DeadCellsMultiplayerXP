namespace DeadCellsMultiplayerX.Diagnostics;

using System.Globalization;
using System.Text;

internal static class NetLogSession
{
    public static TextWriter CreateServerLog()
    {
        var directory = ModEntry.Instance.Info.ModRoot.GetFilePath("NetLog");
        Directory.CreateDirectory(directory);
        var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, $"server_{timestamp}.log");
        var writer = new StreamWriter(
            new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite),
            new UTF8Encoding(false))
        {
            AutoFlush = true,
        };
        return TextWriter.Synchronized(writer);
    }
}
