using System.Net;
using System.Security.Cryptography;
using FocusTodo.Core;

namespace FocusTodo.Desktop;

public sealed class UpdateClient(HttpMessageHandler? handler = null) : IDisposable
{
    private readonly HttpClient http = new(handler ?? new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    });

    public void Dispose() => http.Dispose();

    private async Task<HttpResponseMessage> GetAsync(Uri url, CancellationToken token)
    {
        for (int redirects = 0; redirects <= 5; redirects++)
        {
            if (url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort || url.UserInfo.Length != 0 ||
                url.Host is not ("github.com" or "objects.githubusercontent.com" or "release-assets.githubusercontent.com"))
                throw new InvalidDataException("更新链接不在允许的 GitHub 域名内");

            var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK) return response;
            using (response)
            {
                if ((int)response.StatusCode is 301 or 302 or 303 or 307 or 308 &&
                    response.Headers.Location is { } next)
                    url = new Uri(url, next);
                else
                    throw new HttpRequestException("GitHub 请求失败", null, response.StatusCode);
            }
        }
        throw new InvalidDataException("更新链接重定向次数过多");
    }

    public async Task<StableUpdate> CheckAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await GetAsync(new($"{StableUpdate.Releases}/latest/download/latest.json"),
            timeout.Token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(65536, timeout.Token).ConfigureAwait(false);
        return StableUpdate.Parse(await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false));
    }

    public async Task<string> DownloadAsync(StableUpdate update, string root, IProgress<int>? progress,
        CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        var token = timeout.Token;
        using var response = await GetAsync(update.DownloadUrl, token).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var directory = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N")));
        var path = Path.Combine(directory.FullName, StableUpdate.Installer);
        try
        {
            await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            var total = update.Size ?? response.Content.Headers.ContentLength;
            int last = -1;
            while (await stream.ReadAsync(buffer, token).ConfigureAwait(false) is int count && count > 0)
            {
                if (file.Length + count >= StableUpdate.SizeLimit || file.Length + count > update.Size)
                    throw new InvalidDataException("安装包超过预期大小");
                hash.AppendData(buffer, 0, count);
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                if (total is > 0)
                {
                    int percent = (int)Math.Min(99, 100 * file.Length / total.Value);
                    if (percent != last) progress?.Report(last = percent);
                }
            }
            token.ThrowIfCancellationRequested();
            if (file.Length == 0 || update.Size is long size && file.Length != size)
                throw new InvalidDataException("安装包下载不完整，请重试");
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包 SHA-256 校验失败，已停止安装");
            progress?.Report(100);
            return path;
        }
        catch
        {
            Remove(directory);
            throw;
        }
    }

    public static void Clean(string root, DateTime now)
    {
        try
        {
            var parent = new DirectoryInfo(root);
            if (!parent.Exists || parent.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var dir in parent.EnumerateDirectories())
                if (Guid.TryParseExact(dir.Name, "N", out _) && dir.LastWriteTimeUtc < now.AddDays(-1))
                    Remove(dir);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal static void Remove(DirectoryInfo dir)
    {
        try
        {
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            File.Delete(Path.Combine(dir.FullName, StableUpdate.Installer));
            dir.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
