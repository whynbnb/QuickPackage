using System.Text.Json.Serialization;

namespace QuickPackage.Core;

/// <summary>
/// Source-generated JSON metadata for every persisted type. Native AOT
/// disables reflection-based serialization, so the persisted models are
/// registered here and serialized through this context.
/// </summary>
[JsonSourceGenerationOptions(
    WriteIndented = true,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(PackageCatalog))]
[JsonSerializable(typeof(PackageTagStore))]
[JsonSerializable(typeof(List<PackageSnapshot>))]
[JsonSerializable(typeof(List<AppImageEntry>))]
[JsonSerializable(typeof(AurMetaJson))]
internal sealed partial class AppJsonContext : JsonSerializerContext;
