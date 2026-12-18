namespace Nst;

/// <summary>download: fetches one file from an https URL, such as a release's font or picture, byte for byte into a new file
/// under the places nst may touch, so a session needs no shell of its own to bring a binary file in.</summary>
/// <remarks>Redirects are followed by hand, at most MaxRedirects, each only to an https URL, so a download never falls back to
/// plain http; the whole run is cut off after DownloadTimeoutMs and a body over DownloadMaxBytes is refused, the half-written
/// file removed, so nothing half made is left to be taken for the file.</remarks>
public static class Download
{
    /// <summary>How many redirects one download follows before it gives up.</summary>
    public const int MaxRedirects = 10;

    [NstAction("download", "fetch one file from an https URL, such as a release's font at https://github.com/<owner>/<repo>/releases/download/<tag>/<file>, byte for byte into to, a new file, its folders made when missing, and print the final URL, the bytes written and the first 12 hex digits of its SHA-256: redirects are followed, each only to https; refused in one line for a URL that is not https, and refused for a to that exists already, lies outside the places nst may touch or inside a repository's .git folder or a worktree's .git file; ended after DownloadTimeoutMs, and a file over DownloadMaxBytes is refused and nothing kept; never put a downloaded file into a repository without saying where it came from, its URL, in the commit message and the result", 3)]
    public static int Run(TextWriter output, string url, string to)
    {
        if (Https(url) is not { } uri)
        {
            output.WriteLine($"refused: {url} is not an https URL, such as https://github.com/<owner>/<repo>/releases/download/<tag>/<file>");
            return 1;
        }
        var target = FileActions.Changeable(FileActions.Places(), to);
        if (File.Exists(target) || Directory.Exists(target))
        {
            output.WriteLine($"refused: {target} already exists; nothing was downloaded");
            return 1;
        }
        var partial = target + ".nst-download";
        try
        {
            return Fetch(output, uri, target, partial);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException)
        {
            if (File.Exists(partial)) File.Delete(partial);
            output.WriteLine(e is OperationCanceledException
                ? $"the download of {url} did not end within DownloadTimeoutMs; nothing was kept"
                : $"the download of {url} failed: {e.Message}; nothing was kept");
            return 1;
        }
    }

    /// <summary>Follows uri's https redirects, then writes its body to partial within DownloadMaxBytes and moves it to target.</summary>
    static int Fetch(TextWriter output, Uri uri, string target, string partial)
    {
        var max = Settings.Positive("DownloadMaxBytes");
        using var timeout = new CancellationTokenSource(Settings.Positive("DownloadTimeoutMs"));
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("nst");
        HttpResponseMessage response;
        for (var hops = 0; ; hops++)
        {
            response = client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).GetAwaiter().GetResult();
            var code = (int)response.StatusCode;
            if (code is < 300 or >= 400) break;
            var location = response.Headers.Location;
            response.Dispose();
            if (location is null) { output.WriteLine($"{uri} answered {code} with no place to go; nothing was downloaded"); return 1; }
            var next = location.IsAbsoluteUri ? location : new Uri(uri, location);
            if (next.Scheme != Uri.UriSchemeHttps) { output.WriteLine($"refused: {uri} redirects to {next}, which is not https; nothing was downloaded"); return 1; }
            if (hops >= MaxRedirects) { output.WriteLine($"refused: more than {MaxRedirects} redirects; nothing was downloaded"); return 1; }
            uri = next;
        }
        using (response)
        {
            if (!response.IsSuccessStatusCode) { output.WriteLine($"{uri} answered {(int)response.StatusCode} {response.ReasonPhrase}; nothing was downloaded"); return 1; }
            if (response.Content.Headers.ContentLength is long length && length > max)
            {
                output.WriteLine($"refused: {uri} holds {length} bytes, over DownloadMaxBytes {max}; nothing was downloaded");
                return 1;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            long total = 0;
            using (var body = response.Content.ReadAsStream(timeout.Token))
            using (var file = File.Create(partial))
            {
                var buffer = new byte[81920];
                for (int read; (read = body.ReadAsync(buffer, timeout.Token).AsTask().GetAwaiter().GetResult()) > 0;)
                {
                    total += read;
                    if (total > max) break;
                    file.Write(buffer, 0, read);
                }
            }
            if (total > max)
            {
                File.Delete(partial);
                output.WriteLine($"refused: {uri} holds more than DownloadMaxBytes {max} bytes; nothing was kept");
                return 1;
            }
            File.Move(partial, target);
        }
        var bytes = File.ReadAllBytes(target);
        output.WriteLine($"downloaded {uri} to {target}: {bytes.Length} bytes, sha256 {FileActions.Sha(bytes)}");
        return 0;
    }

    /// <summary>url as an https URI with a host and no user name or password in it, else null.</summary>
    static Uri? Https(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? uri : null;
}
