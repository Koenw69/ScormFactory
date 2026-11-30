using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ScormFactory.Core;

public static class Scorm12Packager
{
    private static readonly XNamespace Imscp = "http://www.imsproject.org/xsd/imscp_rootv1p1p2";
    private static readonly XNamespace Adlcp = "http://www.adlnet.org/xsd/adlcp_rootv1p2";
    private static readonly XNamespace Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private static readonly UTF8Encoding Utf8 = new(false);

    public static string CreatePackage(string courseFolder, string packagePath)
    {
        if (string.IsNullOrWhiteSpace(courseFolder) || !Directory.Exists(courseFolder))
            throw new DirectoryNotFoundException("The generated course folder does not exist.");
        if (string.IsNullOrWhiteSpace(packagePath))
            throw new ArgumentException("A package file path is required.", nameof(packagePath));

        var source = Path.GetFullPath(courseFolder);
        var destination = Path.GetFullPath(packagePath);
        if (destination.StartsWith(Path.TrimEndingDirectorySeparator(source) + Path.DirectorySeparatorChar,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("The SCORM package must be outside the generated course folder.", nameof(packagePath));

        var metadataPath = Path.Combine(source, "course-metadata.json");
        if (!File.Exists(metadataPath))
            throw new InvalidDataException("The generated course is missing course-metadata.json.");

        using var metadata = JsonDocument.Parse(File.ReadAllText(metadataPath, Utf8));
        var root = metadata.RootElement;
        var course = root.GetProperty("course");
        var identifier = RequiredString(course, "identifier");
        var title = RequiredString(course, "title");
        var pages = root.GetProperty("pages").EnumerateArray()
            .Select(p => RequiredFileName(p, "file"))
            .ToArray();
        if (pages.Length == 0 || pages.Distinct(StringComparer.OrdinalIgnoreCase).Count() != pages.Length)
            throw new InvalidDataException("Course metadata must contain unique page files.");

        var files = Directory.GetFiles(source, "*", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .Where(name => name is not null && name != "imsmanifest.xml")
            .Select(name => name!)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        foreach (var page in pages)
            if (!files.Contains(page, StringComparer.Ordinal))
                throw new InvalidDataException($"Course page '{page}' is missing from the generated course folder.");
        if (files.Length == 0)
            throw new InvalidDataException("The generated course folder contains no files.");

        var manifest = CreateManifest(identifier, title, pages, files);
        var destinationFolder = Path.GetDirectoryName(destination)!;
        if (!Directory.Exists(destinationFolder))
            throw new DirectoryNotFoundException("The package destination folder does not exist.");

        var temporaryPath = Path.Combine(destinationFolder, "." + Path.GetFileName(destination) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var archive = ZipFile.Open(temporaryPath, ZipArchiveMode.Create))
            {
                var manifestEntry = archive.CreateEntry("imsmanifest.xml");
                using (var stream = manifestEntry.Open())
                    stream.Write(Utf8.GetBytes(manifest));

                foreach (var file in files)
                    archive.CreateEntryFromFile(Path.Combine(source, file), file, CompressionLevel.Optimal);
            }

            File.Move(temporaryPath, destination, true);
            return destination;
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static string CreateManifest(string identifier, string title, IReadOnlyList<string> pages, IReadOnlyList<string> files)
    {
        var resourceId = "RESOURCE-" + identifier;
        var itemId = "ITEM-" + identifier;
        var manifest = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XElement(Imscp + "manifest",
                new XAttribute("identifier", "MANIFEST-" + identifier),
                new XAttribute("version", "1.0"),
                new XAttribute(XNamespace.Xmlns + "adlcp", Adlcp),
                new XAttribute(XNamespace.Xmlns + "xsi", Xsi),
                new XAttribute(Xsi + "schemaLocation",
                    $"{Imscp} imscp_rootv1p1p2.xsd {Adlcp} adlcp_rootv1p2.xsd"),
                new XElement(Imscp + "metadata",
                    new XElement(Imscp + "schema", "ADL SCORM"),
                    new XElement(Imscp + "schemaversion", "1.2")),
                new XElement(Imscp + "organizations",
                    new XAttribute("default", "ORG-" + identifier),
                    new XElement(Imscp + "organization",
                        new XAttribute("identifier", "ORG-" + identifier),
                        new XElement(Imscp + "title", title),
                        new XElement(Imscp + "item",
                            new XAttribute("identifier", itemId),
                            new XAttribute("identifierref", resourceId),
                            new XElement(Imscp + "title", title)))),
                new XElement(Imscp + "resources",
                    new XElement(Imscp + "resource",
                        new XAttribute("identifier", resourceId),
                        new XAttribute("type", "webcontent"),
                        new XAttribute(Adlcp + "scormtype", "sco"),
                        new XAttribute("href", pages[0]),
                        files.Select(file => new XElement(Imscp + "file", new XAttribute("href", file)))))));

        return manifest.ToString(SaveOptions.DisableFormatting);
    }

    private static string RequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"Course metadata is missing a valid '{propertyName}'.");
        return value.GetString()!;
    }

    private static string RequiredFileName(JsonElement element, string propertyName)
    {
        var file = RequiredString(element, propertyName);
        if (Path.GetFileName(file) != file || file is "." or "..")
            throw new InvalidDataException($"Course metadata contains an unsafe page filename: '{file}'.");
        return file;
    }
}
