using System.Data;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer
{
    private const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WorksheetContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    private static async Task WriteWorkbookAsync(DataTable[] tables, Stream destination, SpreadsheetWriteSettings settings,
        CancellationToken cancellationToken)
    {
        Requires.WriteableStreamArg(destination);
        cancellationToken.ThrowIfCancellationRequested();
        if (tables.Length == 0)
            throw new ArgumentException("An Excel workbook requires at least one worksheet.", nameof(tables));

        var includeHeaders = settings?.IncludeColumnHeaders ?? true;
        var sheetNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sheets = new XElement(Main + "sheets");
        var workbookRels = new XElement(Relationships + "Relationships");
        var contentTypes = new XElement(ContentTypes + "Types",
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "rels"),
                new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ContentTypes + "Default", new XAttribute("Extension", "xml"),
                new XAttribute("ContentType", "application/xml")),
            ContentTypeOverride(WorkbookPath, WorkbookContentType));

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
            sheets.Add(new XElement(Main + "sheet", new XAttribute("name", name), new XAttribute("sheetId", i + 1),
                new XAttribute(XName.Get("id", RelationshipBase), id)));
            workbookRels.Add(CreateRelationship(id, "worksheet", $"worksheets/sheet{i + 1}.xml"));
            contentTypes.Add(ContentTypeOverride(SheetPath(i), WorksheetContentType));
        }

        await using var archive = await OpenAsync(destination, ZipArchiveMode.Create, cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, "[Content_Types].xml", contentTypes, cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, "_rels/.rels", new XElement(Relationships + "Relationships",
            CreateRelationship("rId1", "officeDocument", WorkbookPath)), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, WorkbookPath, new XElement(Main + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", RelationshipBase),
            new XElement(Main + "bookViews", new XElement(Main + "workbookView")), sheets), cancellationToken).ConfigureAwait(false);
        await WritePartAsync(archive, "xl/_rels/workbook.xml.rels", workbookRels, cancellationToken).ConfigureAwait(false);

        for (var i = 0; i < tables.Length; ++i)
            await WriteSheetAsync(archive, SheetPath(i), tables[i], includeHeaders, cancellationToken).ConfigureAwait(false);
    }

    private static string SheetPath(int index) => $"xl/worksheets/sheet{index + 1}.xml";

    private static XElement ContentTypeOverride(string path, string contentType)
        => new(ContentTypes + "Override", new XAttribute("PartName", "/" + path), new XAttribute("ContentType", contentType));

    private static XElement CreateRelationship(string id, string type, string target)
        => new(Relationships + "Relationship", new XAttribute("Id", id), new XAttribute("Type", $"{RelationshipBase}/{type}"),
            new XAttribute("Target", target));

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
        await writer.WriteStartElementAsync(null, "worksheet", Main.NamespaceName).ConfigureAwait(false);
        var hasHeader = includeHeaders && table.Columns.Count > 0;
        if (hasHeader)
        {
            var views = new XElement(Main + "sheetViews", new XElement(Main + "sheetView", new XAttribute("workbookViewId", 0),
                new XElement(Main + "pane", new XAttribute("ySplit", 1), new XAttribute("topLeftCell", "A2"),
                    new XAttribute("activePane", "bottomLeft"), new XAttribute("state", "frozen"))));
            await views.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteStartElementAsync(null, "sheetData", Main.NamespaceName).ConfigureAwait(false);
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
            await new XElement(Main + "autoFilter", new XAttribute("ref", range)).WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
        }
        await writer.WriteEndDocumentAsync().ConfigureAwait(false);
    }

    private static XElement CreateRow(int index) => new(Main + "row", new XAttribute("r", index + 1));

    private static XElement CreateCell(object value, int column, int row)
    {
        var cell = new XElement(Main + "c", new XAttribute("r", SpreadsheetHelpers.CreateCellReference(column, row)));
        switch (value)
        {
            case bool boolean:
                cell.Add(new XAttribute("t", "b"), new XElement(Main + "v", boolean ? "1" : "0"));
                break;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
            case float single when float.IsFinite(single):
            case double number when double.IsFinite(number):
                cell.Add(new XElement(Main + "v", Convert.ToString(value, Invariant)));
                break;
            default:
                var text = value is DateTime date ? date.ToString("O", Invariant) : Convert.ToString(value, Invariant) ?? "";
                cell.Add(new XAttribute("t", "inlineStr"), new XElement(Main + "is",
                    new XElement(Main + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), EncodeText(text))));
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
