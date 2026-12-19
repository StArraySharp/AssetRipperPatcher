using System.Text.Encodings.Web;
using System.Text.Json;
using AssetRipper.Export.Configuration;
using AssetRipper.Export.UnityProjects;
using AssetRipper.Import.Logging;
using AssetRipper.IO.Files;
using AssetRipper.Processing;

namespace AssetRipperPatcher.Addressables;

internal sealed class AddressableCatalogExporter : IPostExporter
{
    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    public void DoPostExport(GameData gameData, FullConfiguration settings, FileSystem fileSystem)
    {
        var platform = gameData.PlatformStructure;
        if (platform?.StreamingAssetsPath is not { Length: > 0 } source)
        {
            return;
        }

        FileSystem input = platform.FileSystem;
        string directory = input.Path.Join(source, "aa");
        if (!input.Directory.Exists(directory))
        {
            return;
        }

        try
        {
            var entries = ExportCatalogs(input, directory, fileSystem, settings.AuxiliaryFilesPath);
            if (AppState.RebuildAddressables)
                AddressableRebuild.Write(fileSystem, settings.ProjectRootPath, entries, settings.Version.Major >= 6000);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Logger.Warning(LogCategory.Export, $"[Addressables] Could not finish catalog export: {ex.Message}");
        }
    }

    internal static List<AddressableRebuild.Entry> ExportCatalogs(FileSystem input, string directory, FileSystem output, string outputDirectory)
    {
        List<AddressableRebuild.Entry> entries = [];
        List<object> catalogs = [];
        List<object> unreadableCatalogs = [];
        foreach (string path in input.Directory.EnumerateFiles(directory, "catalog*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal))
        {
            string extension = input.Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".json" or ".bin"))
            {
                continue;
            }
            string source = input.Path.GetRelativePath(directory, path).Replace('\\', '/');
            try
            {
                byte[] data = input.File.ReadAllBytes(path);
                AddressableCatalog catalog = extension == ".bin"
                    ? new BinaryCatalogReader(data).Read() : JsonCatalogReader.Read(data);
                var byId = catalog.Locations.ToDictionary(location => location.Id);
                var resources = catalog.Locations.Select(location => new
                {
                    location.Id,
                    location.Address,
                    location.InternalId,
                    location.Provider,
                    location.ResourceType,
                    location.Keys,
                    location.Dependencies,
                    BundlePaths = location.GetBundlePaths(byId),
                }).ToArray();
                var bundles = catalog.Locations.Where(location => location.IsBundle).Select(location => location.Id).ToArray();
                if (AppState.RebuildAddressables) entries.AddRange(AddressableRebuild.BuildEntries(catalog));
                catalogs.Add(new { Source = source, catalog.Format, catalog.LocatorId, BundleLocationIds = bundles, Locations = resources });
                Logger.Info(LogCategory.Export, $"[Addressables] {source}: {resources.Length - bundles.Length} resource location(s), {bundles.Length} bundle location(s).");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException
                or FormatException or ArgumentException or IndexOutOfRangeException or KeyNotFoundException or InvalidOperationException)
            {
                unreadableCatalogs.Add(new { Source = source, Error = ex.Message });
                Logger.Warning(LogCategory.Export, $"[Addressables] Skipped '{source}': {ex.Message}");
            }
        }
        if (catalogs.Count == 0 && unreadableCatalogs.Count == 0)
        {
            return entries;
        }
        output.Directory.Create(outputDirectory);
        using Stream stream = output.File.Create(output.Path.Join(outputDirectory, "addressables_catalog.json"));
        JsonSerializer.Serialize(stream, new { Catalogs = catalogs, UnreadableCatalogs = unreadableCatalogs }, ReportOptions);
        return entries;
    }
}
