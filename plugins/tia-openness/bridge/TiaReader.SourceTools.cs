using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;

internal sealed partial class TiaReader
{
    private const int MaxSearchSourceBytes = 8 * 1024 * 1024;
    private const int PreviewLineLimit = 12;
    private const int ExcerptLimit = 240;

    // Skip comments (including nested comments) and quoted strings before recognizing SCL keywords.
    private static readonly Regex SclWords = new Regex(
        @"//[^\r\n]*|\(\*(?>[^(*]+|\((?!\*)|\*(?!\))|(?<nested>\(\*)|(?<-nested>\*\)))*(?(nested)(?!))\*\)|""(?:\$[\s\S]|[^""$])*""|'(?:\$[\s\S]|[^'$])*'|(?<word>[A-Za-z_][A-Za-z0-9_]*)",
        RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private object FindInCode(string project, PlcSoftware plc, Request request)
    {
        if (string.IsNullOrEmpty(request.search)) throw new ArgumentException("Indique le texte ou le motif à rechercher.");

        var options = RegexOptions.CultureInvariant;
        if (!request.caseSensitive) options |= RegexOptions.IgnoreCase;
        string pattern = request.format == "regex" ? request.search : Regex.Escape(request.search);
        var expression = new Regex(pattern, options, TimeSpan.FromMilliseconds(150));

        var folder = request.folders ?? Array.Empty<string>();
        var candidates = Objects(plc, request.unit == null ? "all" : "unit", request.unit, "block")
            .Where(item => !(item.Block is DataBlock) && Matches(item.Name, request.name) &&
                item.Folders.Length >= folder.Length &&
                item.Folders.Take(folder.Length).SequenceEqual(folder, StringComparer.OrdinalIgnoreCase))
            .Skip(request.offset).Take(request.limit + 1).ToArray();

        var results = new List<object>();
        var unsearchable = new List<object>();
        foreach (var item in candidates.Take(request.limit))
        {
            string id = ObjectId(item);
            try
            {
                var source = ReadSearchSource(item);
                var hits = FindMatches(source.Text, expression).Take(request.matchLimit + 1).ToArray();
                if (hits.Length == 0) continue;

                results.Add(new
                {
                    id,
                    item = Describe(item),
                    format = source.Format,
                    matches = hits.Take(request.matchLimit).ToArray(),
                    matchesTruncated = hits.Length > request.matchLimit
                });
            }
            catch (RegexMatchTimeoutException)
            {
                unsearchable.Add(new { id, item = Describe(item), reason = "Temps maximal de recherche du motif dépassé." });
            }
            catch (EngineeringException error)
            {
                unsearchable.Add(new { id, item = Describe(item), reason = Clip(error.Message) });
            }
            catch (InvalidOperationException error)
            {
                unsearchable.Add(new { id, item = Describe(item), reason = Clip(error.Message) });
            }
        }

        return new
        {
            project,
            unit = request.unit,
            folders = folder,
            offset = request.offset,
            nextOffset = candidates.Length > request.limit ? (int?)(request.offset + request.limit) : null,
            attempted = Math.Min(candidates.Length, request.limit),
            results,
            unsearchable
        };
    }

    private static (string Text, string Format) ReadSearchSource(PlcObject item)
    {
        string temp = MakeTempDirectory();
        try
        {
            string language = item.Block.ProgrammingLanguage.ToString();
            if (language == "SCL" || language == "STL")
            {
                var file = new FileInfo(Path.Combine(temp, language == "SCL" ? "block.scl" : "block.awl"));
                GenerateSource(item, file);
                return (ReadSearchFile(file), "source");
            }

            FileInfo[] documents;
            try
            {
                item.Block.ExportAsDocuments(new DirectoryInfo(temp), "block");
                documents = Directory.GetFiles(temp, "*.s7dcl", SearchOption.AllDirectories)
                    .Select(path => new FileInfo(path)).ToArray();
            }
            catch (EngineeringException)
            {
                // A failed export can leave partial documents. Use SimaticML instead.
                documents = Array.Empty<FileInfo>();
            }
            if (documents.Length > 0)
            {
                if (documents.Sum(file => file.Length) > MaxSearchSourceBytes)
                    throw new InvalidOperationException("Documents du bloc supérieurs à 8 Mio.");

                return (string.Join("\n", documents.OrderBy(file => file.FullName, StringComparer.Ordinal)
                    .Select(ReadSearchFile)), "simaticSd");
            }

            var xml = new FileInfo(Path.Combine(temp, "block.xml"));
            item.Block.Export(xml, ExportOptions.None);
            return (ReadSearchFile(xml), "xml");
        }
        finally
        {
            DeleteTempDirectory(temp);
        }
    }

    private static string ReadSearchFile(FileInfo file)
    {
        if (file.Length > MaxSearchSourceBytes)
            throw new InvalidOperationException("Export du bloc supérieur à 8 Mio.");

        return File.ReadAllText(file.FullName, Encoding.UTF8);
    }

    private static IEnumerable<object> FindMatches(string source, Regex expression)
    {
        using (var reader = new StringReader(source))
        {
            int lineNumber = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                lineNumber++;
                foreach (Match match in expression.Matches(line))
                {
                    int start = Math.Max(0, match.Index - ExcerptLimit / 3);
                    if (start > 0 && char.IsLowSurrogate(line[start])) start--;
                    yield return new
                    {
                        line = lineNumber,
                        column = match.Index + 1,
                        length = match.Length,
                        excerpt = ClipFrom(line, start),
                        excerptStartColumn = start + 1
                    };
                }
            }
        }
    }

    private object PreviewSclImport(string project, PlcSoftware plc, Request request)
    {
        string source = NormalizeScl(request.source);
        var proposed = SclDeclaration(source);
        string proposedSha256 = ComputeHash(request.source);
        if (string.IsNullOrEmpty(request.objectId))
        {
            var folders = request.folders ?? Array.Empty<string>();
            var destination = ResolveSclDestination(plc, request.unit, folders);
            var collision = ExistingSclName(destination.Root, destination.Sources, request.unit, request.name);
            return new
            {
                project,
                action = collision == null ? "create" : "conflict",
                target = new { name = request.name, unit = request.unit, folders, blockType = proposed.BlockType },
                existing = collision == null ? null : new { id = ObjectId(collision), item = Describe(collision) },
                proposedSha256,
                declaration = CompareLines("", proposed.Text)
            };
        }

        var target = FindSclTarget(plc, request.objectId);
        if (target.Block.GetType().Name != proposed.BlockType)
            throw new InvalidOperationException("Le type du bloc proposé doit correspondre au FB ou FC existant.");

        string current;
        string temp = MakeTempDirectory();
        try
        {
            var file = new FileInfo(Path.Combine(temp, "current.scl"));
            GenerateSource(target, file);
            current = ReadSearchFile(file);
        }
        finally
        {
            DeleteTempDirectory(temp);
        }

        string normalizedCurrent = NormalizeScl(current);
        var originalDeclaration = SclDeclaration(normalizedCurrent);
        return new
        {
            project,
            action = normalizedCurrent == source ? "unchanged" : "update",
            target = new { id = ObjectId(target), item = Describe(target), number = target.Block.Number },
            expectedSha256 = ComputeHash(current),
            proposedSha256,
            source = CompareLines(normalizedCurrent, source),
            declaration = CompareLines(originalDeclaration.Text, proposed.Text)
        };
    }

    private PlcObject FindSclTarget(PlcSoftware plc, string objectId)
    {
        var item = Objects(plc, "all", null, "block").SingleOrDefault(entry => ObjectId(entry) == objectId);
        if (item == null)
            throw new InvalidOperationException("Bloc introuvable. Relance tia_list_objects.");
        if (!IsSclFunction(item.Block))
            throw new InvalidOperationException("La mise à jour cible un FB ou FC existant en SCL.");
        return item;
    }

    private static (PlcBlockGroup Root, PlcBlockGroup Current, PlcBlockUserGroup Folder,
        PlcExternalSourceSystemGroup Sources) ResolveSclDestination(PlcSoftware plc, string unitName, string[] folders)
    {
        var unit = unitName == null ? null : Units(plc).SingleOrDefault(candidate => candidate.Name == unitName);
        if (unitName != null && unit == null)
            throw new InvalidOperationException("Software Unit introuvable sur cet automate.");

        PlcBlockGroup root = unit == null ? plc.BlockGroup : unit.BlockGroup;
        var sources = unit == null ? plc.ExternalSourceGroup : unit.ExternalSourceGroup;
        PlcBlockUserGroup folder = null;
        PlcBlockGroup current = root;
        foreach (var segment in folders)
        {
            folder = current.Groups.Find(segment);
            if (folder == null)
                throw new InvalidOperationException("Sous-dossier de blocs introuvable : " + segment);
            current = folder;
        }

        return (root, current, folder, sources);
    }

    private static PlcObject ExistingSclName(PlcBlockGroup root, PlcExternalSourceSystemGroup sources, string unit, string name) =>
        Blocks(root, sources, unit, Array.Empty<string>())
            .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeScl(string source) =>
        source.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');

    private static (string BlockType, string Text) SclDeclaration(string source)
    {
        string blockType = null;
        foreach (Match match in SclWords.Matches(source))
        {
            var word = match.Groups["word"];
            if (!word.Success) continue;
            if (blockType == null)
            {
                string keyword = word.Value.ToUpperInvariant();
                if (keyword != "FUNCTION" && keyword != "FUNCTION_BLOCK") break;
                blockType = keyword == "FUNCTION" ? "FC" : "FB";
            }
            if (string.Equals(word.Value, "BEGIN", StringComparison.OrdinalIgnoreCase))
                return (blockType, source.Substring(0, word.Index).TrimEnd());
        }
        throw new ArgumentException("Impossible de repérer une déclaration FB ou FC suivie de BEGIN.");
    }

    private static object CompareLines(string current, string proposed)
    {
        var before = current.Length == 0 ? Array.Empty<string>() : current.Split('\n');
        var after = proposed.Length == 0 ? Array.Empty<string>() : proposed.Split('\n');
        int first = 0;
        while (first < before.Length && first < after.Length && before[first] == after[first]) first++;
        if (first == before.Length && first == after.Length)
            return new { changed = false };

        int lastBefore = before.Length;
        int lastAfter = after.Length;
        while (lastBefore > first && lastAfter > first && before[lastBefore - 1] == after[lastAfter - 1])
        {
            lastBefore--;
            lastAfter--;
        }

        return new
        {
            changed = true,
            startLine = first + 1,
            current = ChangedLines(before, first, lastBefore - first),
            proposed = ChangedLines(after, first, lastAfter - first)
        };
    }

    private static object ChangedLines(string[] lines, int start, int count) => new
    {
        lineCount = count,
        lines = lines.Skip(start).Take(Math.Min(count, PreviewLineLimit)).Select(Clip).ToArray(),
        omittedLines = Math.Max(0, count - PreviewLineLimit)
    };

    private static string Clip(string line) => ClipFrom(line, 0);

    private static string ClipFrom(string line, int start)
    {
        if (line.Length - start <= ExcerptLimit) return line.Substring(start);
        int length = char.IsHighSurrogate(line[start + ExcerptLimit - 1]) ? ExcerptLimit - 1 : ExcerptLimit;
        return line.Substring(start, length) + "…";
    }
}
