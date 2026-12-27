namespace FocusTodo.Core;

public sealed class FocusTodoStoreRepository(StorePaths paths)
{
    internal StorePaths Paths => paths;
    internal event Action<string>? Written;

    public async Task<FocusTodoStore> ReadAsync()
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = File.Open(paths.StoreFile, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, new System.Text.UTF8Encoding(false, true));
                return StoreJson.Parse(await reader.ReadToEndAsync());
            }
            catch (FileNotFoundException) { return new(); }
            catch (DirectoryNotFoundException) { return new(); }
            catch (Exception e) when (attempt < 4 && (AtomicFile.Transient(e) || e is System.Text.Json.JsonException))
            {
                await Task.Delay(15 + attempt * 15);
            }
        }
    }

    public Task<FocusTodoStore> SaveAsync(FocusTodoStore before, FocusTodoStore after) =>
        UpdateAsync(current => StorePatch.Apply(current, before, after));

    // Re-evaluate live binding and completion conditions under the shared store lock.
    public async Task<FocusTodoStore> UpdateAsync(Func<FocusTodoStore, FocusTodoStore> edit,
        CancellationToken token = default)
    {
        await using var lease = await StoreLock.AcquireAsync(paths, token: token);
        var current = await ReadAsync();
        token.ThrowIfCancellationRequested();
        var previous = StoreJson.Serialize(current);
        var next = edit(current);
        if (ReferenceEquals(next, current)) return current;

        var signature = StoreJson.Serialize(next);
        if (signature != previous)
        {
            await AtomicFile.WriteAsync(paths.StoreFile, signature);
            Written?.Invoke(signature);
        }
        return next;
    }
}
