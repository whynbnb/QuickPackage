using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace QuickPackage.Core;

/// <summary>Web lookups that honour the app's proxy settings.</summary>
public sealed class OnlineService
{
    private ProxySettings _proxy;

    public OnlineService(ProxySettings proxy) => _proxy = proxy;

    public void SetProxy(ProxySettings proxy) => _proxy = proxy;

    internal HttpClient CreateClient(Backend backend, TimeSpan timeout)
    {
        var handler = new HttpClientHandler();
        var url = _proxy.Url;
        if (url.Length > 0 && _proxy.IsEnabledFor(backend))
        {
            handler.UseProxy = true;
            handler.Proxy = new WebProxy(url);
        }
        else
        {
            handler.UseProxy = false;
        }
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("QuickPackage/1.0 (package manager)");
        return client;
    }

    /// <summary>
    /// Downloads a historical pacman repository database from the Arch Linux
    /// Archive and extracts its package names. This is the only reliable way
    /// to tell which packages are new: the sync database itself has no
    /// "added to repository" field.
    /// </summary>
    public async Task<(bool Ok, List<string> Names)> GetArchivePackageNamesAsync(
        DateOnly date, string repo, CancellationToken cancellationToken)
    {
        var stamp = date.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture);
        var url = $"https://archive.archlinux.org/repos/{stamp}/"
            + $"{Uri.EscapeDataString(repo)}/os/x86_64/{Uri.EscapeDataString(repo)}.db";
        try
        {
            using var client = CreateClient(Backend.Pacman, TimeSpan.FromSeconds(120));
            var data = await DownloadWithRangesAsync(client, url, cancellationToken)
                .ConfigureAwait(false);
            if (data is null)
                return (false, []);
            using var memory = new MemoryStream(data, writable: false);
            using var gzip = new GZipStream(memory, CompressionMode.Decompress);
            using var tar = new TarReader(gzip);
            var names = new List<string>();
            while (await tar.GetNextEntryAsync(copyData: false, cancellationToken)
                   .ConfigureAwait(false) is { } entry)
            {
                if (entry.DataStream is null
                    || !entry.Name.EndsWith("/desc", StringComparison.Ordinal))
                {
                    continue;
                }
                using var reader = new StreamReader(
                    entry.DataStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024, leaveOpen: true);
                var inName = false;
                while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false)
                       is { } line)
                {
                    if (line == "%NAME%")
                    {
                        inName = true;
                        continue;
                    }
                    if (inName)
                    {
                        if (line.Length > 0)
                            names.Add(line);
                        break;
                    }
                }
            }
            // An empty archive is a parsing or transport failure, not a
            // valid empty repository; treating it as success would mark every
            // package in the repository as newly added.
            return (names.Count > 0, names);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (false, []);
        }
    }

    /// <summary>
    /// archive.archlinux.org throttles a single long download, while parallel
    /// range requests are much faster. Returns the complete file contents.
    /// </summary>
    private static async Task<byte[]?> DownloadWithRangesAsync(
        HttpClient client, string url, CancellationToken cancellationToken)
    {
        long? length = null;
        var supportsRanges = false;
        try
        {
            using var head = await client.SendAsync(
                    new HttpRequestMessage(HttpMethod.Head, url), cancellationToken)
                .ConfigureAwait(false);
            if (head.IsSuccessStatusCode)
            {
                length = head.Content.Headers.ContentLength;
                supportsRanges = head.Headers.AcceptRanges.Contains("bytes");
            }
        }
        catch
        {
            // Fall through to a plain download.
        }

        if (supportsRanges && length is > 1_048_576)
        {
            try
            {
                var buffer = new byte[length.Value];
                var parts = (int)Math.Min(
                    8, (length.Value + 1_048_575) / 1_048_576);
                var chunk = (length.Value + parts - 1) / parts;
                var tasks = new List<Task>(parts);
                for (var part = 0; part < parts; ++part)
                {
                    var start = part * chunk;
                    var end = Math.Min(length.Value - 1, start + chunk - 1);
                    if (start > end)
                        continue;
                    tasks.Add(DownloadRangeAsync(
                        client, url, start, end, buffer, cancellationToken));
                }
                await Task.WhenAll(tasks).ConfigureAwait(false);
                return buffer;
            }
            catch
            {
                // Retry with a single request below.
            }
        }

        try
        {
            using var response = await client.GetAsync(
                    url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content
                .ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static async Task DownloadRangeAsync(
        HttpClient client, string url, long start, long end, byte[] destination,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(start, end);
        using var response = await client.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Archive range request failed.");
        var data = await response.Content
            .ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (data.Length != end - start + 1)
            throw new IOException("Archive range response had an unexpected length.");
        data.CopyTo(destination, start);
    }

    /// <summary>Searches the AUR RPC index by name and description.</summary>
    public async Task<List<Package>> SearchAurAsync(
        string query, CancellationToken cancellationToken)
    {
        var results = new List<Package>();
        var text = query.Trim();
        if (text.Length == 0)
            return results;

        using var client = CreateClient(Backend.Aur, TimeSpan.FromSeconds(20));
        var url = "https://aur.archlinux.org/rpc/v5/search/"
            + Uri.EscapeDataString(text) + "?by=name-desc";
        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return results;
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("results", out var array)
            || array.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var entry in array.EnumerateArray())
        {
            var name = GetString(entry, "Name");
            if (name.Length == 0)
                continue;
            var outOfDate = entry.TryGetProperty("OutOfDate", out var outOfDateValue)
                && outOfDateValue.ValueKind == JsonValueKind.Number
                ? outOfDateValue.GetInt64()
                : 0;
            results.Add(new Package
            {
                Name = name,
                PackageId = name,
                Version = GetString(entry, "Version"),
                Description = GetString(entry, "Description"),
                Origin = "AUR",
                Url = GetString(entry, "URL"),
                Backend = Backend.Aur,
                Installed = false,
                Foreign = true,
                RemoteSearch = true,
                Maintainer = GetString(entry, "Maintainer"),
                Votes = GetInt(entry, "NumVotes"),
                Popularity = GetDouble(entry, "Popularity"),
                OutOfDate = outOfDate > 0,
            });
        }
        return results;
    }

    /// <summary>Searches crates.io by name and description.</summary>
    public async Task<List<Package>> SearchCratesAsync(
        string query, CancellationToken cancellationToken)
    {
        var results = new List<Package>();
        var text = query.Trim();
        if (text.Length == 0)
            return results;

        using var client = CreateClient(Backend.Cargo, TimeSpan.FromSeconds(20));
        var url = "https://crates.io/api/v1/crates?per_page=25&q=" + Uri.EscapeDataString(text);
        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return results;
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("crates", out var array)
            || array.ValueKind != JsonValueKind.Array)
            return results;

        foreach (var entry in array.EnumerateArray())
        {
            var name = GetString(entry, "name");
            if (name.Length == 0)
                continue;
            results.Add(new Package
            {
                Name = name,
                PackageId = name,
                Version = GetString(entry, "max_version"),
                Description = GetString(entry, "description"),
                Origin = "crates.io",
                Backend = Backend.Cargo,
                Installed = false,
                RemoteSearch = true,
                Url = "https://crates.io/crates/" + Uri.EscapeDataString(name),
            });
        }
        return results;
    }

    public sealed record NewsItem(string Title, DateTimeOffset? Date, string Summary, string Url);

    public async Task<List<NewsItem>> GetArchNewsAsync(
        bool chinese, CancellationToken cancellationToken)
    {
        using var client = CreateClient(Backend.Pacman, TimeSpan.FromSeconds(20));
        // Arch publishes news in English only. The Arch Linux CN community
        // mirrors the announcements with Chinese translations.
        var url = chinese
            ? "https://www.archlinuxcn.org/feed/"
            : "https://archlinux.org/feeds/news/";
        var xml = await client.GetStringAsync(url, cancellationToken).ConfigureAwait(false);
        var document = XDocument.Parse(xml);
        var items = new List<NewsItem>();
        foreach (var item in document.Descendants("item").Take(20))
        {
            var title = item.Element("title")?.Value.Trim() ?? string.Empty;
            var link = item.Element("link")?.Value.Trim() ?? string.Empty;
            var description = item.Element("description")?.Value ?? string.Empty;
            var dateText = item.Element("pubDate")?.Value;
            DateTimeOffset.TryParse(dateText, out var date);
            items.Add(new NewsItem(
                title,
                string.IsNullOrEmpty(dateText) ? null : date,
                StripHtml(description),
                link));
        }
        return items;
    }

    public sealed record MirrorInfo(
        string Url,
        string Country,
        string LastSync,
        double? Completion,
        double? Delay,
        double? Score);

    public async Task<List<MirrorInfo>> GetMirrorStatusAsync(CancellationToken cancellationToken)
    {
        using var client = CreateClient(Backend.Pacman, TimeSpan.FromSeconds(30));
        var json = await client.GetStringAsync(
            "https://archlinux.org/mirrors/status/json/", cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var mirrors = new List<MirrorInfo>();
        if (!document.RootElement.TryGetProperty("urls", out var array)
            || array.ValueKind != JsonValueKind.Array)
            return mirrors;

        var configured = ReadMirrorlist();
        foreach (var entry in array.EnumerateArray())
        {
            if (!entry.TryGetProperty("url", out var urlValue))
                continue;
            var url = urlValue.GetString() ?? string.Empty;
            if (!configured.Any(mirror => url.StartsWith(mirror, StringComparison.OrdinalIgnoreCase)))
                continue;
            mirrors.Add(new MirrorInfo(
                url,
                GetString(entry, "country"),
                GetString(entry, "last_sync"),
                GetNullableDouble(entry, "completion_pct"),
                GetNullableDouble(entry, "delay"),
                GetNullableDouble(entry, "score")));
        }
        return mirrors;
    }

    private static List<string> ReadMirrorlist()
    {
        var mirrors = new List<string>();
        try
        {
            const string path = "/etc/pacman.d/mirrorlist";
            if (!File.Exists(path))
                return mirrors;
            foreach (var rawLine in File.ReadLines(path))
            {
                var line = rawLine.Trim();
                if (!line.StartsWith("Server", StringComparison.OrdinalIgnoreCase))
                    continue;
                var separator = line.IndexOf('=');
                if (separator < 0)
                    continue;
                var url = line[(separator + 1)..].Trim();
                // The configured URL ends in /$repo/os/$arch; match its base.
                var placeholder = url.IndexOf("$repo", StringComparison.Ordinal);
                if (placeholder > 0)
                    url = url[..placeholder];
                if (url.Length > 0)
                    mirrors.Add(url);
            }
        }
        catch
        {
            // A missing or unreadable mirrorlist simply yields no matches.
        }
        return mirrors;
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    /// <summary>
    /// Reads an optional numeric member. The mirror status feed reports
    /// <c>null</c> for mirrors that have never completed a sync, so the
    /// value must not be read with <see cref="JsonElement.GetDouble"/> directly.
    /// </summary>
    private static double? GetNullableDouble(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static double GetDouble(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : 0;

    private static int GetInt(JsonElement element, string name)
        => element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var number)
            ? number
            : 0;

    private static string StripHtml(string html)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(
            html, "<[^>]+>", " ");
        return WebUtility.HtmlDecode(
            System.Text.RegularExpressions.Regex.Replace(text, @"\s+", " ").Trim());
    }
}
