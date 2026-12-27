using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickPackage.Core;

/// <summary>One entry of the official AUR package metadata archive.</summary>
public sealed class AurIndexEntry
{
    public string Name { get; init; } = string.Empty;
    public string PackageBase { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public int Votes { get; init; }
    public double Popularity { get; init; }
    public long OutOfDate { get; init; }
    public string Maintainer { get; init; } = string.Empty;
    public long FirstSubmitted { get; init; }
    public long LastModified { get; init; }

    public Package ToPackage() => new()
    {
        Name = Name,
        PackageId = Name,
        Version = Version,
        Description = Description,
        Origin = "AUR",
        Url = Url,
        Backend = Backend.Aur,
        Installed = false,
        Foreign = true,
        Maintainer = Maintainer,
        Votes = Votes,
        Popularity = Popularity,
        OutOfDate = OutOfDate > 0,
        FirstSubmitted = FirstSubmitted,
        LastModified = LastModified,
    };
}

/// <summary>
/// Downloads and caches the complete AUR metadata archive
/// (<c>packages-meta-v1.json.gz</c>). The archive contains every package base,
/// so it is what makes a local "All AUR packages" scope possible; the RPC
/// search endpoint refuses broad queries and cannot enumerate the repository.
///
/// The compressed archive is about 11 MB and expands to about 58 MB of JSON.
/// Parsing streams the JSON and writes a compact one-line-per-package cache,
/// so only one entry is materialized at a time. The cache is reused for a day
/// to avoid downloading the archive on every launch.
/// </summary>
public static class AurIndexStore
{
    private const string ArchiveUrl =
        "https://aur.archlinux.org/packages-meta-v1.json.gz";
    private const string Header = "quickpackage-aur-index-v1";
    private static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);

    public static string DirectoryPath
        => Path.Combine(AppInfo.DataDirectory, "aur-index");

    private static string IndexPath
        => Path.Combine(DirectoryPath, "packages-v1.tsv");

    public static bool IsCacheFresh()
    {
        try
        {
            return File.Exists(IndexPath)
                && DateTime.UtcNow - File.GetLastWriteTimeUtc(IndexPath) < MaxAge;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the cached index when it is fresh, otherwise downloads and
    /// parses the archive. A failed download falls back to the stale cache;
    /// without a cache the result is empty.
    /// </summary>
    public static async Task<IReadOnlyList<AurIndexEntry>> LoadOrFetchAsync(
        OnlineService online, CancellationToken cancellationToken)
    {
        var cached = TryRead(IndexPath);
        if (cached is not null && IsCacheFresh())
            return cached;

        var fetched = await DownloadAsync(online, cancellationToken)
            .ConfigureAwait(false);
        return fetched is { Count: > 0 } ? fetched : cached ?? [];
    }

    private static async Task<List<AurIndexEntry>?> DownloadAsync(
        OnlineService online, CancellationToken cancellationToken)
    {
        var temporary = IndexPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using var client = online.CreateClient(
                Backend.Aur, TimeSpan.FromMinutes(5));
            using var response = await client.GetAsync(
                    ArchiveUrl, HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;

            Directory.CreateDirectory(DirectoryPath);
            await using var compressed = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var gzip = new GZipStream(
                compressed, CompressionMode.Decompress);
            await using var writer = new StreamWriter(
                temporary, append: false, new UTF8Encoding(false));

            var entries = new List<AurIndexEntry>(140_000);
            await writer.WriteLineAsync(Header).ConfigureAwait(false);
            await foreach (var item in JsonSerializer
                               .DeserializeAsyncEnumerable(
                                   gzip, AppJsonContext.Default.AurMetaJson,
                                   cancellationToken)
                               .ConfigureAwait(false))
            {
                if (item is null || string.IsNullOrEmpty(item.Name))
                    continue;
                var entry = new AurIndexEntry
                {
                    Name = item.Name,
                    PackageBase = item.PackageBase ?? item.Name,
                    Version = item.Version ?? string.Empty,
                    Description = item.Description ?? string.Empty,
                    Url = item.URL ?? string.Empty,
                    Votes = item.NumVotes,
                    Popularity = item.Popularity,
                    OutOfDate = item.OutOfDate ?? 0,
                    Maintainer = item.Maintainer ?? string.Empty,
                    FirstSubmitted = item.FirstSubmitted,
                    LastModified = item.LastModified,
                };
                entries.Add(entry);
                await WriteEntryAsync(writer, entry).ConfigureAwait(false);
            }

            await writer.WriteAsync(
                "#END\t" + entries.Count.ToString(CultureInfo.InvariantCulture) + "\n")
                .ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            writer.Close();
            if (entries.Count == 0)
            {
                TryDelete(temporary);
                return null;
            }
            File.Move(temporary, IndexPath, overwrite: true);
            return entries;
        }
        catch (OperationCanceledException)
        {
            TryDelete(temporary);
            throw;
        }
        catch
        {
            TryDelete(temporary);
            return null;
        }
    }

    private static List<AurIndexEntry>? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path))
                return null;
            using var reader = new StreamReader(path);
            if (reader.ReadLine() != Header)
                return null;
            var entries = new List<AurIndexEntry>(140_000);
            var ended = false;
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("#END\t", StringComparison.Ordinal))
                {
                    if (!int.TryParse(
                            line[5..], NumberStyles.Integer, CultureInfo.InvariantCulture,
                            out var expected)
                        || expected != entries.Count
                        || reader.ReadLine() is not null)
                    {
                        return null;
                    }
                    ended = true;
                    break;
                }
                var fields = line.Split('\t');
                if (fields.Length != 11
                    || !int.TryParse(
                        fields[5], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var votes)
                    || !double.TryParse(
                        fields[6], NumberStyles.Float, CultureInfo.InvariantCulture,
                        out var popularity)
                    || !long.TryParse(
                        fields[7], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var outOfDate)
                    || !long.TryParse(
                        fields[9], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var firstSubmitted)
                    || !long.TryParse(
                        fields[10], NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out var lastModified)
                    || fields[0].Length == 0)
                {
                    // A truncated or corrupt line means the cache is not
                    // complete and must be downloaded again.
                    return null;
                }
                entries.Add(new AurIndexEntry
                {
                    Name = Decode(fields[0]),
                    PackageBase = Decode(fields[1]),
                    Version = Decode(fields[2]),
                    Description = Decode(fields[3]),
                    Url = Decode(fields[4]),
                    Votes = votes,
                    Popularity = popularity,
                    OutOfDate = outOfDate,
                    Maintainer = Decode(fields[8]),
                    FirstSubmitted = firstSubmitted,
                    LastModified = lastModified,
                });
            }
            return ended && entries.Count > 0 ? entries : null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task WriteEntryAsync(
        StreamWriter writer, AurIndexEntry entry)
    {
        await writer.WriteAsync(Encode(entry.Name)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(Encode(entry.PackageBase)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(Encode(entry.Version)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(Encode(entry.Description)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(Encode(entry.Url)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(
            entry.Votes.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(
            entry.Popularity.ToString("R", CultureInfo.InvariantCulture))
            .ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(
            entry.OutOfDate.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(Encode(entry.Maintainer)).ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(
            entry.FirstSubmitted.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);
        await writer.WriteAsync('\t').ConfigureAwait(false);
        await writer.WriteAsync(
            entry.LastModified.ToString(CultureInfo.InvariantCulture))
            .ConfigureAwait(false);
        await writer.WriteAsync('\n').ConfigureAwait(false);
    }

    private static string Encode(string value)
    {
        if (value.Length == 0)
            return string.Empty;
        var builder = new StringBuilder(value.Length + 8);
        foreach (var character in value)
        {
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '\t': builder.Append("\\t"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                default: builder.Append(character); break;
            }
        }
        return builder.ToString();
    }

    private static string Decode(string value)
    {
        if (!value.Contains('\\'))
            return value;
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; ++i)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                builder.Append(value[i]);
                continue;
            }
            var next = value[++i];
            builder.Append(next switch
            {
                't' => '\t',
                'n' => '\n',
                'r' => '\r',
                '\\' => '\\',
                _ => next,
            });
        }
        return builder.ToString();
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Leftovers are harmless and get replaced next time.
        }
    }
}

/// <summary>JSON shape of one entry in packages-meta-v1.json.gz.</summary>
internal sealed class AurMetaJson
{
    public string? Name { get; set; }
    public string? PackageBase { get; set; }
    public string? Version { get; set; }
    public string? Description { get; set; }
    public string? URL { get; set; }
    public int NumVotes { get; set; }
    public double Popularity { get; set; }
    public long? OutOfDate { get; set; }
    public string? Maintainer { get; set; }
    public long FirstSubmitted { get; set; }
    public long LastModified { get; set; }
}
