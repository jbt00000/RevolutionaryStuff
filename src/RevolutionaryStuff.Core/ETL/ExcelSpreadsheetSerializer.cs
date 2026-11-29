using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer : IExcelSpreadsheetSerializer
{
    private const int MaxColumns = 16_384;
    private const int MaxRows = 1_048_576;
    private const string RelationshipBase = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string StrictRelationshipBase = "http://purl.oclc.org/ooxml/officeDocument/relationships";
    private const string WorkbookPath = "xl/workbook.xml";
    private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace StrictMain = "http://purl.oclc.org/ooxml/spreadsheetml/main";
    private static readonly XNamespace Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace ContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly Uri PackageRoot = new("https://xlsx.invalid/");

    private sealed record Sheet(string Name, string Path);
    private sealed record Workbook(XNamespace Namespace, Sheet[] Sheets, string[] SharedStrings, bool Uses1904Dates)
    {
        public Sheet SelectSheet(SpreadsheetTableReadSettings settings)
        {
            if (settings.SheetName != null)
            {
                if (settings.SheetNumber.HasValue)
                    throw new ArgumentException("Specify either a sheet name or a sheet index, not both.", nameof(settings));
                return Sheets.FirstOrDefault(sheet => string.Equals(sheet.Name, settings.SheetName, StringComparison.OrdinalIgnoreCase))
                    ?? throw new ArgumentException($"Worksheet '{settings.SheetName}' was not found.", nameof(settings));
            }

            var index = settings.SheetNumber ?? 0;
            return index >= 0 && index < Sheets.Length ? Sheets[index]
                : throw new ArgumentOutOfRangeException(nameof(settings), index, "Worksheet index is out of range.");
        }
    }

    #region ISpreadsheetSerializer Members

    async Task ISpreadsheetSerializer.ReadAsync(Stream source, DataTable destination, SpreadsheetTableReadSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Requires.ReadableStreamArg(source);
        cancellationToken.ThrowIfCancellationRequested();
        settings ??= new SpreadsheetTableReadSettings();
        await using var archive = await OpenAsync(source, ZipArchiveMode.Read, cancellationToken).ConfigureAwait(false);
        var workbook = await ReadWorkbookAsync(archive, cancellationToken).ConfigureAwait(false);
        await ReadSheetAsync(archive, workbook, workbook.SelectSheet(settings), destination, settings, cancellationToken).ConfigureAwait(false);
    }

    async Task ISpreadsheetSerializer.ReadAsync(Stream source, DataSet destination, SpreadsheetReadSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Requires.ReadableStreamArg(source);
        cancellationToken.ThrowIfCancellationRequested();
        settings ??= new SpreadsheetReadSettings();
        await using var archive = await OpenAsync(source, ZipArchiveMode.Read, cancellationToken).ConfigureAwait(false);
        var workbook = await ReadWorkbookAsync(archive, cancellationToken).ConfigureAwait(false);
        var explicitSheets = settings.SheetSettings;
        var selections = explicitSheets is { Count: > 0 }
            ? explicitSheets.Select(sheetSettings => (workbook.SelectSheet(sheetSettings ?? throw new ArgumentException("Sheet settings cannot contain null entries.", nameof(settings))), sheetSettings))
            : workbook.Sheets.Select(sheet => (sheet, settings.LoadAllSheetsDefaultSettings ?? new SpreadsheetTableReadSettings()));

        foreach (var (sheet, sheetSettings) in selections)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var table = settings.CreateDataTable == null ? new DataTable()
                : settings.CreateDataTable() ?? throw new InvalidOperationException("The table factory returned null.");
            await ReadSheetAsync(archive, workbook, sheet, table, sheetSettings, cancellationToken).ConfigureAwait(false);
            destination.Tables.Add(table);
        }
    }

    Task ISpreadsheetSerializer.WriteAsync(DataTable source, Stream destination, SpreadsheetWriteSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return WriteWorkbookAsync([source], destination, settings, cancellationToken);
    }

    Task ISpreadsheetSerializer.WriteAsync(DataSet source, Stream destination, SpreadsheetWriteSettings settings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return WriteWorkbookAsync(source.Tables.Cast<DataTable>().ToArray(), destination, settings, cancellationToken);
    }

    #endregion

    private static Task<ZipArchive> OpenAsync(Stream stream, ZipArchiveMode mode, CancellationToken cancellationToken)
        => ZipArchive.CreateAsync(stream, mode, leaveOpen: true, entryNameEncoding: null, cancellationToken: cancellationToken);

    private static XmlReader CreateReader(Stream stream)
        => XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });

    private static ZipArchiveEntry GetEntry(ZipArchive archive, string path)
        => archive.GetEntry(path) ?? throw new InvalidDataException($"The workbook is missing package part '{path}'.");

    private static async Task<XElement> ReadPartAsync(ZipArchive archive, string path, CancellationToken cancellationToken)
    {
        await using var stream = await GetEntry(archive, path).OpenAsync(cancellationToken).ConfigureAwait(false);
        using var reader = CreateReader(stream);
        return (await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancellationToken).ConfigureAwait(false)).Root;
    }

    private static async Task<Workbook> ReadWorkbookAsync(ZipArchive archive, CancellationToken cancellationToken)
    {
        var rootRelationships = await ReadPartAsync(archive, "_rels/.rels", cancellationToken).ConfigureAwait(false);
        var workbookRel = rootRelationships.Elements(Relationships + "Relationship").FirstOrDefault(rel => IsRelationship(rel, "officeDocument"))
            ?? throw new InvalidDataException("The package does not identify a workbook.");
        var workbookPath = ResolvePartPath("", workbookRel);
        var workbook = await ReadPartAsync(archive, workbookPath, cancellationToken).ConfigureAwait(false);
        var ns = workbook.Name.Namespace;
        if ((ns != Main && ns != StrictMain) || workbook.Name.LocalName != "workbook")
            throw new InvalidDataException("The package does not contain an Open XML workbook.");

        var separator = workbookPath.LastIndexOf('/') + 1;
        var relsPath = workbookPath[..separator] + "_rels/" + workbookPath[separator..] + ".rels";
        var rels = (await ReadPartAsync(archive, relsPath, cancellationToken).ConfigureAwait(false))
            .Elements(Relationships + "Relationship").ToDictionary(rel => RequiredAttribute(rel, "Id"), StringComparer.Ordinal);
        var relationshipNamespace = ns == StrictMain ? StrictRelationshipBase : RelationshipBase;
        var sheetElements = workbook.Element(ns + "sheets") ?? throw new InvalidDataException("The workbook has no sheet list.");
        var sheets = new List<Sheet>();
        foreach (var sheet in sheetElements.Elements(ns + "sheet"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = RequiredAttribute(sheet, XName.Get("id", relationshipNamespace));
            if (!rels.TryGetValue(id, out var rel))
                throw new InvalidDataException($"Worksheet relationship '{id}' was not found.");
            if (IsRelationship(rel, "worksheet"))
                sheets.Add(new Sheet(RequiredAttribute(sheet, "name"), ResolvePartPath(workbookPath, rel)));
        }

        var sharedRel = rels.Values.FirstOrDefault(rel => IsRelationship(rel, "sharedStrings"));
        var sharedStrings = new List<string>();
        if (sharedRel != null)
        {
            var shared = await ReadPartAsync(archive, ResolvePartPath(workbookPath, sharedRel), cancellationToken).ConfigureAwait(false);
            foreach (var item in shared.Elements(ns + "si"))
            {
                cancellationToken.ThrowIfCancellationRequested();
                sharedStrings.Add(ReadText(item, ns));
            }
        }

        var date1904 = (string)workbook.Element(ns + "workbookPr")?.Attribute("date1904");
        return new Workbook(ns, sheets.ToArray(), sharedStrings.ToArray(), date1904 is "1" or "true");
    }

    private static string RequiredAttribute(XElement element, XName name)
        => (string)element.Attribute(name) ?? throw new InvalidDataException($"Missing '{name.LocalName}' on '{element.Name.LocalName}'.");

    private static bool IsRelationship(XElement relationship, string type)
        => (string)relationship.Attribute("Type") is var value
            && (value == $"{RelationshipBase}/{type}" || value == $"{StrictRelationshipBase}/{type}");

    private static string ResolvePartPath(string sourcePath, XElement relationship)
    {
        var target = RequiredAttribute(relationship, "Target");
        if ((string)relationship.Attribute("TargetMode") is not (null or "Internal") || target.Contains('\\')
            || target.StartsWith("//", StringComparison.Ordinal) || target.Contains(':')
            || !Uri.TryCreate(new Uri(PackageRoot, sourcePath), target, out var resolved)
            || !PackageRoot.IsBaseOf(resolved) || resolved.Query.Length > 0 || resolved.Fragment.Length > 0)
            throw new InvalidDataException($"'{target}' is not an internal workbook part.");

        var path = Uri.UnescapeDataString(resolved.AbsolutePath[1..]);
        if (path.Contains('\\') || path.Split('/').Any(segment => segment is "" or "." or ".."))
            throw new InvalidDataException($"'{target}' is not a valid workbook part name.");
        return path;
    }

    private static string ReadText(XElement element, XNamespace ns)
        => string.Concat(element.Elements().Select(child => child.Name == ns + "t" ? DecodeText(child.Value)
            : child.Name == ns + "r" && child.Element(ns + "t") is { } run ? DecodeText(run.Value) : ""));

    [GeneratedRegex("_x([0-9a-fA-F]{4})_", RegexOptions.CultureInvariant)]
    private static partial Regex EscapedTextPattern();

    private static string DecodeText(string text) => EscapedTextPattern().Replace(text,
        match => ((char)ushort.Parse(match.Groups[1].Value, NumberStyles.HexNumber, Invariant)).ToString());
}
