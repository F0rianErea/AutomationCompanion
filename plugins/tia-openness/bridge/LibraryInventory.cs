using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Siemens.Engineering;
using Siemens.Engineering.Library;
using Siemens.Engineering.Library.MasterCopies;
using Siemens.Engineering.Library.Types;

internal static class LibraryInventory
{
    public static object List(TiaPortal portal, Request request)
    {
        var file = GetConfiguredLibrary();
        var libraries = portal.GlobalLibraries;
        var opened = libraries.GetGlobalLibraryInfos().FirstOrDefault(info => info.IsOpen &&
            string.Equals(info.Path?.FullName, file.FullName, StringComparison.OrdinalIgnoreCase));
        GlobalLibrary library = opened == null ? libraries.Open(file, OpenMode.ReadOnly) : libraries.Open(opened);

        var matches = Entries(library, request.kind)
            .Where(entry => request.search == null ||
                entry.Name.IndexOf(request.search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                entry.Folders.Any(folder => folder.IndexOf(request.search, StringComparison.OrdinalIgnoreCase) >= 0))
            .OrderBy(entry => entry.Kind, StringComparer.Ordinal)
            .ThenBy(entry => string.Join("/", entry.Folders), StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Skip(request.offset)
            .Take(request.limit + 1)
            .ToArray();

        return new
        {
            library = library.Name,
            file = file.Name,
            offset = request.offset,
            nextOffset = matches.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            objects = matches.Take(request.limit).Select(entry => new
            {
                name = entry.Name,
                kind = entry.Kind,
                folders = entry.Folders,
                versions = entry.Type?.Versions.Cast<LibraryTypeVersion>().Select(version => new
                {
                    number = version.VersionNumber.ToString(),
                    state = version.State.ToString(),
                    isDefault = version.IsDefault
                }).ToArray()
            }).ToArray()
        };
    }

    private static FileInfo GetConfiguredLibrary()
    {
        string path = Environment.GetEnvironmentVariable("TIA_OPENNESS_LIBRARY");
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Configure TIA_OPENNESS_LIBRARY avec le chemin absolu du fichier .al21.");
        if (string.Equals(Path.GetExtension(path), ".zal21", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Restaure cette archive .zal21 dans TIA Portal et configure le fichier .al21 obtenu.");
        if (!Path.IsPathRooted(path) || !string.Equals(Path.GetExtension(path), ".al21", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("TIA_OPENNESS_LIBRARY doit être un chemin absolu vers un fichier .al21.");

        var file = new FileInfo(path);
        if (!file.Exists)
            throw new FileNotFoundException("La bibliothèque .al21 configurée est introuvable sur le poste TIA.", file.FullName);
        return file;
    }

    private static IEnumerable<(string Name, string Kind, string[] Folders, LibraryType Type)> Entries(ILibrary library, string kind)
    {
        var root = Array.Empty<string>();
        if (kind != "masterCopy")
        {
            foreach (var item in Types(library.TypeFolder, root))
                yield return (item.Type.Name, "type", item.Folders, item.Type);
        }
        if (kind != "type")
        {
            foreach (var item in MasterCopies(library.MasterCopyFolder, root))
                yield return (item.Name, "masterCopy", item.Folders, null);
        }
    }

    private static IEnumerable<(LibraryType Type, string[] Folders)> Types(LibraryTypeFolder folder, string[] path)
    {
        foreach (LibraryType type in folder.Types)
            yield return (type, path);
        foreach (LibraryTypeUserFolder child in folder.Folders)
            foreach (var item in Types(child, path.Concat(new[] { child.Name }).ToArray()))
                yield return item;
    }

    private static IEnumerable<(string Name, string[] Folders)> MasterCopies(MasterCopyFolder folder, string[] path)
    {
        foreach (MasterCopy copy in folder.MasterCopies)
            yield return (copy.Name, path);
        foreach (MasterCopyUserFolder child in folder.Folders)
            foreach (var item in MasterCopies(child, path.Concat(new[] { child.Name }).ToArray()))
                yield return item;
    }
}
