using System.Text.Json;
using QuickPackage.ViewModels;

namespace QuickPackage.Core;

/// <summary>
/// Headless checks for the code paths that Native AOT handles differently:
/// source-generated JSON and reflection-based caption notifications. The
/// release workflow runs this on every published binary.
/// </summary>
internal static class AotSelfTest
{
    public static bool Run()
    {
        try
        {
            if (!JsonRoundTrips())
            {
                Console.Error.WriteLine("AOT self-test failed: JSON round-trip");
                return false;
            }

            var captions = new LocStrings();
            var changed = 0;
            captions.PropertyChanged += (_, _) => ++changed;
            captions.NotifyAll();
            if (changed == 0)
            {
                Console.Error.WriteLine("AOT self-test failed: caption notifications");
                return false;
            }

            Console.WriteLine("AOT self-test passed");
            return true;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("AOT self-test failed: " + exception);
            return false;
        }
    }

    private static bool JsonRoundTrips()
    {
        var catalog = new PackageCatalog
        {
            Packages =
            [
                new PackageCatalogEntry
                {
                    Backend = Backend.Apt,
                    Name = "quickpackage-selftest",
                    PackageId = "quickpackage-selftest:amd64",
                    Installed = true,
                    Explicit = true,
                    Versions =
                    [
                        new PackageCatalogVersion { Version = "1.2.3" },
                    ],
                },
            ],
        };
        var catalogJson = PackageCatalogStore.Serialize(catalog);
        if (!catalogJson.Contains("\"Backend\": \"Apt\"", StringComparison.Ordinal))
            return false;
        var catalogBack = PackageCatalogStore.Deserialize(catalogJson);
        if (catalogBack.Packages.Count != 1)
            return false;
        var catalogEntry = catalogBack.Packages[0];
        if (catalogEntry.Backend != Backend.Apt
            || catalogEntry.PackageId != "quickpackage-selftest:amd64"
            || !catalogEntry.Installed
            || catalogEntry.Versions.Count != 1
            || catalogEntry.Versions[0].Version != "1.2.3")
        {
            return false;
        }

        // Older releases wrote enums as strings. Keep that shape readable
        // without reflection-based converters under Native AOT.
        const string legacyCatalogJson = """
            {"SchemaVersion":1,"Packages":[{"Backend":"Apt","Name":"legacy","PackageId":"legacy:amd64","Installed":true,"Explicit":true,"FirstSeen":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00","Versions":[{"Version":"1.0","FirstSeen":"2026-01-01T00:00:00+00:00","LastSeen":"2026-01-01T00:00:00+00:00"}]}]}
            """;
        var legacyCatalog = PackageCatalogStore.Deserialize(legacyCatalogJson);
        if (legacyCatalog.Packages.Count != 1
            || legacyCatalog.Packages[0].Backend != Backend.Apt)
        {
            return false;
        }

        var snapshots = new List<PackageSnapshot>
        {
            new()
            {
                Id = "selftest",
                Packages =
                [
                    new SnapshotEntry
                    {
                        Backend = Backend.Pacman,
                        Name = "quickpackage-selftest",
                        PackageId = "quickpackage-selftest",
                        Version = "1.2.3",
                        Explicit = true,
                    },
                ],
            },
        };
        var snapshotJson = SnapshotStore.Serialize(snapshots);
        var snapshotBack = SnapshotStore.Deserialize(snapshotJson);
        if (snapshotBack.Count != 1 || snapshotBack[0].Packages.Count != 1)
            return false;
        var snapshotEntry = snapshotBack[0].Packages[0];
        if (snapshotEntry.Backend != Backend.Pacman
            || snapshotEntry.PackageId != "quickpackage-selftest"
            || snapshotEntry.Explicit != true)
        {
            return false;
        }

        const string legacySnapshotJson = """
            [{"Id":"legacy","SchemaVersion":1,"CreatedAt":"2026-01-01T00:00:00+00:00","Packages":[{"Backend":"Pacman","Name":"legacy","PackageId":"legacy","Version":"1.0"}]}]
            """;
        var legacySnapshots = SnapshotStore.Deserialize(legacySnapshotJson);
        if (legacySnapshots.Count != 1
            || legacySnapshots[0].Packages.Count != 1
            || legacySnapshots[0].Packages[0].Backend != Backend.Pacman)
        {
            return false;
        }

        var appImages = new List<AppImageEntry>
        {
            new()
            {
                Id = "selftest",
                Name = "QuickPackage self-test",
                FilePath = "/tmp/QuickPackage.AppImage",
                Size = 42,
            },
        };
        var appImageJson = JsonSerializer.Serialize(
            appImages, AppJsonContext.Default.ListAppImageEntry);
        var appImagesBack = JsonSerializer.Deserialize(
            appImageJson, AppJsonContext.Default.ListAppImageEntry);
        return appImagesBack is { Count: 1 }
            && appImagesBack[0].Id == "selftest"
            && appImagesBack[0].Size == 42;
    }
}
