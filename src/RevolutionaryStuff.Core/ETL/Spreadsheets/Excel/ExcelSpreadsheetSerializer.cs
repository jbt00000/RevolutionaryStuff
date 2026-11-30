using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using RevolutionaryStuff.Core.ETL.Spreadsheets;
using RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;
using XmlNames = RevolutionaryStuff.Core.ETL.Spreadsheets.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer : IExcelSpreadsheetSerializer
{
    private const int MaxColumns = 16_384;
    private const int MaxRows = 1_048_576;
    private static readonly XNamespace SpreadsheetNamespace = XmlNames.Namespaces.Spreadsheet;
    private static readonly XNamespace StrictSpreadsheetNamespace = XmlNames.Namespaces.StrictSpreadsheet;
    private static readonly XNamespace PackageRelationshipsNamespace = XmlNames.Namespaces.PackageRelationships;
    private static readonly XNamespace ContentTypesNamespace = XmlNames.Namespaces.PackageContentTypes;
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
        => ((IExcelSpreadsheetSerializer)this).WriteAsync(source, destination,
            new ExcelSpreadsheetWriteSettings { SpreadsheetSettings = settings }, cancellationToken);

    Task ISpreadsheetSerializer.WriteAsync(DataSet source, Stream destination, SpreadsheetWriteSettings settings,
        CancellationToken cancellationToken)
        => ((IExcelSpreadsheetSerializer)this).WriteAsync(source, destination,
            new ExcelSpreadsheetWriteSettings { SpreadsheetSettings = settings }, cancellationToken);

    #endregion

    #region IExcelSpreadsheetSerializer Members

    Task IExcelSpreadsheetSerializer.WriteAsync(DataTable source, Stream destination, ExcelSpreadsheetWriteSettings excelSettings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return WriteWorkbookAsync([source], destination, excelSettings, cancellationToken);
    }

    Task IExcelSpreadsheetSerializer.WriteAsync(DataSet source, Stream destination, ExcelSpreadsheetWriteSettings excelSettings,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        return WriteWorkbookAsync(source.Tables.Cast<DataTable>().ToArray(), destination, excelSettings, cancellationToken);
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
        var rootRelationships = await ReadPartAsync(archive, XmlNames.Parts.PackageRelationships, cancellationToken).ConfigureAwait(false);
        var relationshipElement = PackageRelationshipsNamespace + XmlNames.PackageRelationshipElements.Relationship;
        var workbookRel = rootRelationships.Elements(relationshipElement).FirstOrDefault(rel => IsRelationship(rel, XmlNames.RelationshipTypes.OfficeDocument))
            ?? throw new InvalidDataException("The package does not identify a workbook.");
        var workbookPath = ResolvePartPath("", workbookRel);
        var workbook = await ReadPartAsync(archive, workbookPath, cancellationToken).ConfigureAwait(false);
        var ns = workbook.Name.Namespace;
        if ((ns != SpreadsheetNamespace && ns != StrictSpreadsheetNamespace) || workbook.Name.LocalName != XmlNames.WorkbookElements.Workbook)
            throw new InvalidDataException("The package does not contain an Open XML workbook.");

        var relsPath = XmlNames.Parts.RelationshipsFor(workbookPath);
        var rels = (await ReadPartAsync(archive, relsPath, cancellationToken).ConfigureAwait(false))
            .Elements(relationshipElement).ToDictionary(rel => RequiredAttribute(rel, XmlNames.PackageRelationshipAttributes.Id), StringComparer.Ordinal);
        var relationshipNamespace = ns == StrictSpreadsheetNamespace
            ? XmlNames.Namespaces.StrictOfficeDocumentRelationships : XmlNames.Namespaces.OfficeDocumentRelationships;
        var sheetElements = workbook.Element(ns + XmlNames.WorkbookElements.Sheets) ?? throw new InvalidDataException("The workbook has no sheet list.");
        var sheets = new List<Sheet>();
        foreach (var sheet in sheetElements.Elements(ns + XmlNames.WorkbookElements.Sheet))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = RequiredAttribute(sheet, XName.Get(XmlNames.SheetAttributes.RelationshipId, relationshipNamespace));
            if (!rels.TryGetValue(id, out var rel))
                throw new InvalidDataException($"Worksheet relationship '{id}' was not found.");
            if (IsRelationship(rel, XmlNames.RelationshipTypes.Worksheet))
                sheets.Add(new Sheet(RequiredAttribute(sheet, XmlNames.SheetAttributes.Name), ResolvePartPath(workbookPath, rel)));
        }

        var sharedRel = rels.Values.FirstOrDefault(rel => IsRelationship(rel, XmlNames.RelationshipTypes.SharedStringTable));
        var sharedStrings = new List<string>();
        if (sharedRel != null)
        {
            var shared = await ReadPartAsync(archive, ResolvePartPath(workbookPath, sharedRel), cancellationToken).ConfigureAwait(false);
            foreach (var item in shared.Elements(ns + XmlNames.TextElements.SharedStringItem))
            {
                cancellationToken.ThrowIfCancellationRequested();
                sharedStrings.Add(ReadText(item, ns));
            }
        }

        var date1904 = (string)workbook.Element(ns + XmlNames.WorkbookElements.WorkbookProperties)?.Attribute("date1904");
        return new Workbook(ns, sheets.ToArray(), sharedStrings.ToArray(), date1904 is "1" or "true");
    }

    private static string RequiredAttribute(XElement element, XName name)
        => (string)element.Attribute(name) ?? throw new InvalidDataException($"Missing '{name.LocalName}' on '{element.Name.LocalName}'.");

    private static bool IsRelationship(XElement relationship, string type)
        => (string)relationship.Attribute(XmlNames.PackageRelationshipAttributes.Type) is var value
            && (value == XmlNames.RelationshipTypes.TransitionalUri(type) || value == XmlNames.RelationshipTypes.StrictUri(type));

    private static string ResolvePartPath(string sourcePath, XElement relationship)
    {
        var target = RequiredAttribute(relationship, XmlNames.PackageRelationshipAttributes.Target);
        if ((string)relationship.Attribute(XmlNames.PackageRelationshipAttributes.TargetMode) is not (null or "Internal") || target.Contains('\\')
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
        => string.Concat(element.Elements().Select(child => child.Name == ns + XmlNames.TextElements.Text ? DecodeText(child.Value)
            : child.Name == ns + XmlNames.TextElements.Run && child.Element(ns + XmlNames.TextElements.Text) is { } run ? DecodeText(run.Value) : ""));

    [GeneratedRegex("_x([0-9a-fA-F]{4})_", RegexOptions.CultureInvariant)]
    private static partial Regex EscapedTextPattern();

    private static string DecodeText(string text) => EscapedTextPattern().Replace(text,
        match => ((char)ushort.Parse(match.Groups[1].Value, NumberStyles.HexNumber, Invariant)).ToString());
}
