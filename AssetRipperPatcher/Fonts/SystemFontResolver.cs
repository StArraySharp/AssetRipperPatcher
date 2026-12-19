using Microsoft.Win32;
using System.Runtime.Versioning;

namespace AssetRipperPatcher.Fonts;

internal static class SystemFontResolver
{
    internal static string? Resolve(IEnumerable<string> names, uint style)
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ResolveWindows(names, style);
    }

    [SupportedOSPlatform("windows")]
    private static string? ResolveWindows(IEnumerable<string> names, uint style)
    {
        string systemFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string userFonts = Path.Join(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
        string[] directories = [systemFonts, userFonts];
        string[] candidates = names.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // DefaultStyle is often zero even when the name identifies a styled face,
        // such as COMICI. Preserve that exact face before looking up the family.
        if (style == 0 && FindByFileName() is { } exact) return exact;

        string suffix = style switch { 1 => " Bold", 2 => " Italic", 3 => " Bold Italic", _ => "" };
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            using RegistryKey? fonts = hive.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Fonts");
            if (fonts is null) continue;
            foreach (string name in candidates)
            {
                string expected = name + suffix;
                foreach (string entry in fonts.GetValueNames())
                {
                    string family = entry.Replace(" (TrueType)", "", StringComparison.OrdinalIgnoreCase)
                        .Replace(" (OpenType)", "", StringComparison.OrdinalIgnoreCase);
                    if (!family.Equals(expected, StringComparison.OrdinalIgnoreCase) || fonts.GetValue(entry) is not string file)
                        continue;
                    foreach (string directory in directories)
                    {
                        string path = Path.IsPathRooted(file) ? file : Path.Join(directory, file);
                        if (File.Exists(path) && Path.GetExtension(path).ToLowerInvariant() is ".ttf" or ".otf") return path;
                    }
                }
            }
        }
        return FindByFileName();

        string? FindByFileName()
        {
            foreach (string name in candidates)
            {
                string stem = Path.GetFileName(name);
                foreach (string directory in directories)
                {
                    foreach (string extension in new[] { ".ttf", ".otf" })
                    {
                        string path = Path.Join(directory, stem.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? stem : stem + extension);
                        if (File.Exists(path)) return path;
                    }
                }
            }
            return null;
        }
    }
}
