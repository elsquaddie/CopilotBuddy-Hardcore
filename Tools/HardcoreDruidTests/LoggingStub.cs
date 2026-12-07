namespace Styx.Helpers;

// The behavior-tree source reports caught exceptions through the desktop logger.
internal static class Logging
{
    public static string ApplicationPath { get; set; } = Path.Combine(Path.GetTempPath(), "hardcore-druid-tests");
    public static void WriteException(Exception ex) => Console.Error.WriteLine(ex);
}
