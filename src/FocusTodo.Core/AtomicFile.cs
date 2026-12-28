namespace FocusTodo.Core;

internal static class AtomicFile
{
    internal static bool Transient(Exception e) =>
        e is UnauthorizedAccessException || e is IOException && (e.HResult & 0xffff) is 11 or 16 or 32 or 33;

    public static async Task WriteAsync(string target, string content)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temp = Path.Combine(directory, $".{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temp, content).ConfigureAwait(false);
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Move(temp, target, overwrite: true);
                    return;
                }
                catch (Exception e) when (attempt < 5 && Transient(e))
                {
                    await Task.Delay(15 + attempt * 20).ConfigureAwait(false);
                }
            }
        }
        finally { File.Delete(temp); }
    }
}
