namespace AutodeployVspc.Service.Hosting;

/// <summary>
/// Puts a file or folder just written in its final place. An antivirus or a backup agent that reads
/// it can hold it for a moment, and Windows then refuses the rename: try again for a few seconds.
/// </summary>
public static class FileMove
{
    private const int Attempts = 20;

    public static void Replace(string from, string to) => Retry(() => File.Move(from, to, overwrite: true), static () => true);

    /// <summary>Fails at once when <paramref name="to"/> exists.</summary>
    public static void New(string from, string to) => Retry(() => File.Move(from, to, overwrite: false), () => !File.Exists(to));

    public static void Folder(string from, string to) => Retry(() => Directory.Move(from, to), () => !Directory.Exists(to));

    private static void Retry(Action move, Func<bool> worthRetrying)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException
                && e is not (FileNotFoundException or DirectoryNotFoundException)
                && attempt < Attempts && worthRetrying())
            {
                Thread.Sleep(100 * Math.Min(attempt, 5));
            }
        }
    }
}
