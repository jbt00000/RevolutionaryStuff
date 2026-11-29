using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using XmlNames = RevolutionaryStuff.Core.ETL.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer
{
    private static async Task WriteWorkbookAsync(DataTable[] tables, Stream destination, SpreadsheetWriteSettings settings,
        CancellationToken cancellationToken)
    {
        Requires.WriteableStreamArg(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (tables.Length == 0)
            throw new ArgumentException("An Excel workbook requires at least one worksheet.", nameof(tables));

        var includeHeaders = settings?.IncludeColumnHeaders ?? true;
        var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheets = new XElement(SpreadsheetNamespace + XmlNames.WorkbookElements.Sheets);
        var workbookRels = new XElement(PackageRelationshipsNamespace + XmlNames.PackageRelationshipElements.Relationships);
        var contentTypes = new XElement(ContentTypesNamespace + "Types",
            new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypesNamespace + "Default", new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")),
            ContentTypeOverride(XmlNames.Parts.Workbook, XmlNames.Parts.WorkbookContentType));

        for (var i = 0; i < tables.Length; ++i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var table = tables[i];
            var name = table.TableName.Length == 0 ? $"Sheet{i + 1}" : table.TableName;
            if (name.Length > 31 || name.IndexOfAny(['[', ']', ':', '*', '?', '/', '\\']) >= 0
                || name[0] == '\'' || name[^1] == '\'' || name.Any(char.IsControl) || !sheetNames.Add(name))
                throw new ArgumentException($"'{name}' is not a valid, unique Excel worksheet name.", nameof(tables));
            if (table.Columns.Count > MaxColumns || table.Rows.Count > MaxRows - (includeHeaders ? 1 : 0))
                throw new ArgumentException($"Table '{name}' exceeds Excel's worksheet size limits.", nameof(tables));

            var id = $"rId{i + 1}";
            sheets.Add(new XElement(SpreadsheetNamespace + XmlNames.WorkbookElements.Sheet,
                new XAttribute(XmlNames.SheetAttributes.Name, name), new XAttribute(XmlNames.SheetAttributes.SheetId, i + 1),
                new XAttribute(XName.Get(XmlNames.SheetAttributes.RelationshipId, XmlNames.Namespaces.OfficeDocumentRelationships), id)));
            workbookRels.Add(CreateRelationship(id, XmlNames.RelationshipTypes.Worksheet, SheetTarget(i)));
            contentTypes.Add(ContentTypeOverride(SheetPath(i), XmlNames.Parts.WorksheetContentType));
        }

        await using var archive = await OpenAsync(destination, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, XmlNames.Parts.ContentTypeManifest, contentTypes, cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, XmlNames.Parts.PackageRelationships,
            new XElement(PackageRelationshipsNamespace + XmlNames.PackageRelationshipElements.Relationships,
                CreateRelationship("rId1", XmlNames.RelationshipTypes.OfficeDocument, XmlNames.Parts.Workbook)), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, XmlNames.Parts.Workbook, new XElement(SpreadsheetNamespace + XmlNames.WorkbookElements.Workbook,
            new XAttribute(XNamespace.Xmlns + "r", XmlNames.Namespaces.OfficeDocumentRelationships),
            new XElement(SpreadsheetNamespace + XmlNames.WorkbookElements.BookViews,
                new XElement(SpreadsheetNamespace + XmlNames.WorkbookElements.WorkbookView)), sheets), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, XmlNames.Parts.RelationshipsFor(XmlNames.Parts.Workbook), workbookRels, cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < tables.Length; ++i)
            await WriteSheetAsync(archive, SheetPath(i), tables[i], includeHeaders, cancellationToken).ConfigureAwait(false);
    }

    private static string SheetTarget(int index) => $"{XmlNames.Parts.WorksheetsDirectoryName}/sheet{index + 1}.xml";

    private static string SheetPath(int index) => XmlNames.Parts.InWorkbookDirectory(SheetTarget(index));

    private static XElement ContentTypeOverride(string path, string contentType)
        => new(ContentTypesNamespace + "Override", new XAttribute("PartName", "/" + path), new XAttribute("ContentType", contentType));

    private static XElement CreateRelationship(string id, string type, string target)
        => new(PackageRelationshipsNamespace + XmlNames.PackageRelationshipElements.Relationship,
            new XAttribute(XmlNames.PackageRelationshipAttributes.Id, id),
            new XAttribute(XmlNames.PackageRelationshipAttributes.Type, XmlNames.RelationshipTypes.TransitionalUri(type)),
            new XAttribute(XmlNames.PackageRelationshipAttributes.Target, target));

    private static XmlWriter CreateWriter(Stream stream)
        => XmlWriter.Create(stream, new XmlWriterSettings { Async = true, Encoding = new UTF8Encoding(false), NewLineHandling = NewLineHandling.Entitize });

    private static async Task WritePartAsync(ZipArchive archive, string path, XElement root, CancellationToken cancellationToken)
    {
        await using var stream = await archive.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var writer = CreateWriter(stream);
        await root.SaveAsync(writer, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteSheetAsync(ZipArchive archive, string path, DataTable table, bool includeHeaders,
        CancellationToken cancellationToken)
    {
        await using var stream = await archive.CreateEntry(path).OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var writer = CreateWriter(stream);
        await writer.WriteStartDocumentAsync().ConfigureAwait(false);
        await writer.WriteStartElementAsync(null, XmlNames.WorksheetElements.Worksheet, XmlNames.Namespaces.Spreadsheet).ConfigureAwait(false);
        var hasHeader = includeHeaders && table.Columns.Count > 0;
        if (hasHeader)
        {
            var views = new XElement(SpreadsheetNamespace + XmlNames.WorksheetElements.SheetViews,
                new XElement(SpreadsheetNamespace + XmlNames.WorksheetElements.SheetView, new XAttribute("workbookViewId", 0),
                new XElement(SpreadsheetNamespace + XmlNames.WorksheetElements.Pane, new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen"))));
            await views.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteStartElementAsync(null, XmlNames.WorksheetElements.SheetData, XmlNames.Namespaces.Spreadsheet).ConfigureAwait(false);
        var index = 0;
        if (hasHeader)
        {
            var row = CreateRow(index);
            foreach (DataColumn column in table.Columns)
                row.Add(CreateCell(column.ColumnName, column.Ordinal, index));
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
                    row.Add(CreateCell(value, column, index));
            }
            await row.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
            ++index;
        }
        await writer.WriteEndElementAsync().ConfigureAwait(false);
        if (hasHeader)
        {
            var range = SpreadsheetHelpers.CreateCellReference(0, 0, table.Columns.Count - 1, index - 1);
            await new XElement(SpreadsheetNamespace + XmlNames.WorksheetElements.AutoFilter, new XAttribute("ref", range))
                .WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteEndDocumentAsync().ConfigureAwait(false);
    }

    private static XElement CreateRow(int index)
        => new(SpreadsheetNamespace + XmlNames.WorksheetElements.Row, new XAttribute(XmlNames.RowAttributes.Index, index + 1));

    private static XElement CreateCell(object value, int column, int row)
    {
        var cell = new XElement(SpreadsheetNamespace + XmlNames.WorksheetElements.Cell,
            new XAttribute(XmlNames.CellAttributes.Reference, SpreadsheetHelpers.CreateCellReference(column, row)));
        var valueElement = SpreadsheetNamespace + XmlNames.WorksheetElements.CellValue;
        switch (value)
        {
            case bool boolean:
                cell.Add(new XAttribute(XmlNames.CellAttributes.Type, XmlNames.CellTypes.Boolean), new XElement(valueElement, boolean ? "1" : "0"));
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
            case float single when float.IsFinite(single):
            case double number when double.IsFinite(number):
                cell.Add(new XElement(valueElement, Convert.ToString(value, Invariant)));
                break;
            default:
                var text = value is DateTime date ? date.ToString("O", Invariant) : Convert.ToString(value, Invariant) ?? "";
                cell.Add(new XAttribute(XmlNames.CellAttributes.Type, XmlNames.CellTypes.InlineString),
                    new XElement(SpreadsheetNamespace + XmlNames.TextElements.InlineString,
                        new XElement(SpreadsheetNamespace + XmlNames.TextElements.Text, new XAttribute(XNamespace.Xml + "space", "preserve"), EncodeText(text))));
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
