using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;
using ExcelXmlNames = RevolutionaryStuff.Core.ETL.Spreadsheets.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer
{
    private static async Task WriteWorkbookAsync(DataTable[] tables, Stream destination, ExcelSpreadsheetWriteSettings excelSettings,
        CancellationToken cancellationToken)
    {
        Requires.WriteableStreamArg(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (tables.Length == 0)
            throw new ArgumentException("An Excel workbook requires at least one worksheet.", nameof(tables));

        var includeHeaders = excelSettings?.SpreadsheetSettings?.IncludeColumnHeaders ?? true;
        var sharedStrings = (excelSettings?.UseSharedStrings ?? true) ? new SharedStringTable() : null;
        var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheets = new XElement(SpreadsheetNamespace + ExcelXmlNames.WorkbookElements.Sheets);
        var workbookRels = new XElement(PackageRelationshipsNamespace + ExcelXmlNames.PackageRelationshipElements.Relationships);
        var contentTypes = new XElement(ContentTypesNamespace + "Types",
            new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")),
            ContentTypeOverride(ExcelXmlNames.Parts.Workbook, ExcelXmlNames.Parts.WorkbookContentType));

        for (var i = 0; i < tables.Length; ++i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var table = tables[i];
            var name = table.TableName.Length == 0 ? $"Sheet{i + 1}" : table.TableName;
            if (name.Length > 31 || name.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\']) >= 0
                || name[0] == '\'' || name[^1] == '\'' || name.Any(char.IsControl) || !sheetNames.Add(name))
                throw new ArgumentException($"'{name}' is not a valid, unique Excel worksheet name.", nameof(tables));
            if (table.Columns.Count > ExcelCellReference.MaxColumns || table.Rows.Count > ExcelCellReference.MaxRows - (includeHeaders ? 1 : 0))
                throw new ArgumentException($"Table '{name}' exceeds Excel's worksheet size limits.", nameof(tables));

            var id = $"rId{i + 1}";
            sheets.Add(new XElement(SpreadsheetNamespace + ExcelXmlNames.WorkbookElements.Sheet,
                new XAttribute(ExcelXmlNames.SheetAttributes.Name, name), new XAttribute(ExcelXmlNames.SheetAttributes.SheetId, i + 1),
                new XAttribute(XName.Get(ExcelXmlNames.SheetAttributes.RelationshipId, ExcelXmlNames.Namespaces.OfficeDocumentRelationships), id)));
            workbookRels.Add(CreateRelationship(id, ExcelXmlNames.RelationshipTypes.Worksheet, SheetTarget(i)));
            contentTypes.Add(ContentTypeOverride(SheetPath(i), ExcelXmlNames.Parts.WorksheetContentType));
        }

        await using var archive = await OpenAsync(destination, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false);
        for (var i = 0; i < tables.Length; ++i)
            await WriteSheetAsync(archive, SheetPath(i), tables[i], includeHeaders, sharedStrings, cancellationToken).ConfigureAwait(false);

        if (sharedStrings is { Count: > 0 })
        {
            var target = ExcelXmlNames.Parts.SharedStringTableFileName;
            var path = ExcelXmlNames.Parts.InWorkbookDirectory(target);
            workbookRels.Add(CreateRelationship($"rId{tables.Length + 1}", ExcelXmlNames.RelationshipTypes.SharedStringTable, target));
            contentTypes.Add(ContentTypeOverride(path, ExcelXmlNames.Parts.SharedStringTableContentType));
            await using var stream = await archive.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
            await sharedStrings.WriteAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        await WritePartAsync(archive, ExcelXmlNames.Parts.ContentTypeManifest, contentTypes, cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, ExcelXmlNames.Parts.PackageRelationships,
            new XElement(PackageRelationshipsNamespace + ExcelXmlNames.PackageRelationshipElements.Relationships,
                CreateRelationship("rId1", ExcelXmlNames.RelationshipTypes.OfficeDocument, ExcelXmlNames.Parts.Workbook)), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, ExcelXmlNames.Parts.Workbook, new XElement(SpreadsheetNamespace + ExcelXmlNames.WorkbookElements.Workbook,
            new XAttribute(XNamespace.Xmlns + "r", ExcelXmlNames.Namespaces.OfficeDocumentRelationships),
            new XElement(SpreadsheetNamespace + ExcelXmlNames.WorkbookElements.BookViews,
                new XElement(SpreadsheetNamespace + ExcelXmlNames.WorkbookElements.WorkbookView)), sheets), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, ExcelXmlNames.Parts.RelationshipsFor(ExcelXmlNames.Parts.Workbook), workbookRels, cancellationToken).ConfigureAwait(false);
    }

    private static string SheetTarget(int index) => $"{ExcelXmlNames.Parts.WorksheetsDirectoryName}/sheet{index + 1}.xml";

    private static string SheetPath(int index) => ExcelXmlNames.Parts.InWorkbookDirectory(SheetTarget(index));

    private static XElement ContentTypeOverride(string path, string contentType)
        => new(ContentTypesNamespace + "Override", new XAttribute("PartName", "/" + path), new XAttribute("ContentType", contentType));

    private static XElement CreateRelationship(string id, string type, string target)
        => new(PackageRelationshipsNamespace + ExcelXmlNames.PackageRelationshipElements.Relationship,
            new XAttribute(ExcelXmlNames.PackageRelationshipAttributes.Id, id),
            new XAttribute(ExcelXmlNames.PackageRelationshipAttributes.Type, ExcelXmlNames.RelationshipTypes.TransitionalUri(type)),
            new XAttribute(ExcelXmlNames.PackageRelationshipAttributes.Target, target));

    private static XmlWriter CreateWriter(Stream stream)
        => XmlWriter.Create(stream, new XmlWriterSettings { Async = true, Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });

    private static async Task WritePartAsync(ZipArchive archive, string path, XElement root, CancellationToken cancellationToken)
    {
        await using var stream = await archive.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var writer = CreateWriter(stream);
        await root.SaveAsync(writer, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteSheetAsync(ZipArchive archive, string path, DataTable table, bool includeHeaders,
        SharedStringTable sharedStrings, CancellationToken cancellationToken)
    {
        await using var stream = await archive.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var writer = CreateWriter(stream);
        await writer.WriteStartDocumentAsync().ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, ExcelXmlNames.WorksheetElements.Worksheet, ExcelXmlNames.Namespaces.Spreadsheet).ConfigureAwait(false);
        var hasHeader = includeHeaders && table.Columns.Count > 0;
        if (hasHeader)
        {
            var views = new XElement(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.SheetViews,
                new XElement(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.SheetView, new XAttribute("workbookViewId", 0),
                new XElement(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.Pane, new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen"))));
            await views.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteStartElementAsync(null, ExcelXmlNames.WorksheetElements.SheetData, ExcelXmlNames.Namespaces.Spreadsheet).ConfigureAwait(false);
        var index = 0;
        if (hasHeader)
        {
            var row = CreateRow(index);
            foreach (DataColumn column in table.Columns)
                row.Add(CreateCell(column.ColumnName, column.Ordinal, index, sharedStrings));
            await row.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
            ++index;
        }

        foreach (DataRow data in table.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data.RowState == DataRowState.Deleted)
                continue;
            var row = CreateRow(index);
            for (var column = 0; column < table.Columns.Count; ++column)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = data[column];
                if (value != DBNull.Value)
                    row.Add(CreateCell(value, column, index, sharedStrings));
            }
            await row.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
            ++index;
        }
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        if (hasHeader)
        {
            var range = ExcelCellReference.FormatRange(0, 0, table.Columns.Count - 1, index - 1);
            await new XElement(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.AutoFilter, new XAttribute("ref", range))
                .WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteEndDocumentAsync().ConfigureAwait(false);
    }

    private static XElement CreateRow(int index)
        => new(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.Row, new XAttribute(ExcelXmlNames.RowAttributes.Index, index + 1));

    private static XElement CreateCell(object value, int column, int row, SharedStringTable sharedStrings)
    {
        var cell = new XElement(SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.Cell,
            new XAttribute(ExcelXmlNames.CellAttributes.Reference, ExcelCellReference.Format(column, row)));
        var valueElement = SpreadsheetNamespace + ExcelXmlNames.WorksheetElements.CellValue;
        switch (value)
        {
            case bool boolean:
                cell.Add(new XAttribute(ExcelXmlNames.CellAttributes.Type, ExcelXmlNames.CellTypes.Boolean), new XElement(valueElement, boolean ? "1" : "0"));
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
            case float single when float.IsFinite(single):
            case double number when double.IsFinite(number):
                cell.Add(new XElement(valueElement, Convert.ToString(value, Invariant)));
                break;
            default:
                var text = value is DateTime date ? date.ToString("O", Invariant) : Convert.ToString(value, Invariant) ?? "";
                if (sharedStrings != null)
                    cell.Add(new XAttribute(ExcelXmlNames.CellAttributes.Type, ExcelXmlNames.CellTypes.SharedString),
                        new XElement(valueElement, sharedStrings.GetOrAdd(text)));
                else
                    cell.Add(new XAttribute(ExcelXmlNames.CellAttributes.Type, ExcelXmlNames.CellTypes.InlineString),
                        new XElement(SpreadsheetNamespace + ExcelXmlNames.TextElements.InlineString, CreateTextElement(text)));
                break;
        }
        return cell;
    }

    private static string EncodeText(string text)
    {
        text = EscapedTextPattern().Replace(text, match => "_x005F_" + match.Value[1..]);
        var encoded = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; ++i)
        {
            var character = text[i];
            if (char.IsHighSurrogate(character) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                encoded.Append(character).Append(text[++i]);
            else if (XmlConvert.IsXmlChar(character))
                encoded.Append(character);
            else
                encoded.Append($"_x{(int)character:X4}_");
        }
        return encoded.ToString();
    }
}
