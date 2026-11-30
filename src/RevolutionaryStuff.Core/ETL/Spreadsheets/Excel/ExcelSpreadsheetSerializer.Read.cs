using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using RevolutionaryStuff.Core.ETL.Spreadsheets;
using ExcelXmlNames = RevolutionaryStuff.Core.ETL.Spreadsheets.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer
{
    private static async Task ReadSheetAsync(ZipArchive archive, Workbook workbook, Sheet sheet, DataTable table,
        SpreadsheetTableReadSettings settings, CancellationToken cancellationToken)
    {
        Requires.ZeroRows(table);
        if (settings.SkipRawRows < 0)
            throw new ArgumentOutOfRangeException(nameof(settings), "The number of rows to skip cannot be negative.");
        var sourceColumns = table.Columns.Cast<DataColumn>().ToArray();
        if (!settings.HasHeaderRow && sourceColumns.Length == 0)
            throw new ArgumentException("Reading without a header requires destination columns.", nameof(table));
        if (settings.UseSheetNameForTableName)
            table.TableName = sheet.Name;

        await using var stream = await GetEntry(archive, sheet.Path).OpenAsync(cancellationToken).ConfigureAwait(false);
        using var reader = CreateReader(stream);
        var ns = workbook.Namespace;
        if (await reader.MoveToContentAsync().ConfigureAwait(false) != XmlNodeType.Element
            || reader.LocalName != ExcelXmlNames.WorksheetElements.Worksheet || reader.NamespaceURI != ns.NamespaceName)
            throw new InvalidDataException($"'{sheet.Path}' is not an Open XML worksheet.");
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element && reader.Depth == 1 && reader.LocalName == ExcelXmlNames.WorksheetElements.SheetData && reader.NamespaceURI == ns.NamespaceName)
                break;
        }
        if (reader.EOF)
            throw new InvalidDataException($"Worksheet '{sheet.Name}' has no sheet data element.");
        if (reader.IsEmptyElement)
            return;

        var rowNumber = 0;
        var dataRowIndex = 0;
        var headerPending = settings.HasHeaderRow;
        var skipping = settings.SkipRawRows is null && settings.SkipWhileTester != null;
        var columnMap = sourceColumns;
        DataColumn rowNumberColumn = null;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.Depth <= 1)
                break;
            if (reader.NodeType != XmlNodeType.Element || reader.Depth != 2 || reader.LocalName != ExcelXmlNames.WorksheetElements.Row || reader.NamespaceURI != ns.NamespaceName)
                continue;

            using var subtree = reader.ReadSubtree();
            var row = (await XDocument.LoadAsync(subtree, LoadOptions.PreserveWhitespace, cancellationToken).ConfigureAwait(false)).Root;
            var nextRow = GetRowNumber(row, ns, rowNumber + 1);
            if (nextRow <= rowNumber || nextRow > MaxRows)
                throw new InvalidDataException($"Invalid worksheet row number: {nextRow}.");

            while (++rowNumber < nextRow)
                ProcessRow(Array.Empty<object>());
            if (rowNumber > settings.SkipRawRows.GetValueOrDefault())
                ProcessRow(ReadCells(row, workbook, settings.TreatAllValuesAsText, rowNumber, cancellationToken));
        }

        void ProcessRow(IList<object> values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rowNumber <= settings.SkipRawRows.GetValueOrDefault())
                return;
            if (skipping && settings.SkipWhileTester(values))
                return;
            skipping = false;

            if (settings.RowNumberColumnName != null && rowNumberColumn == null)
            {
                rowNumberColumn = table.Columns[settings.RowNumberColumnName]
                    ?? table.Columns.Add(settings.RowNumberColumnName, typeof(int));
                if (rowNumberColumn.DataType != typeof(int) && rowNumberColumn.DataType != typeof(long))
                    throw new InvalidOperationException("The row number column must be an Int32 or Int64 column.");
                if (!settings.HasHeaderRow)
                    columnMap = sourceColumns.Where(column => column != rowNumberColumn).ToArray();
            }

            if (headerPending)
            {
                columnMap = MapColumns(table, sourceColumns.Length == 0, rowNumberColumn, values, settings);
                headerPending = false;
                return;
            }

            var index = dataRowIndex++;
            if (values.Count == 0)
                return;
            var fields = new object[table.Columns.Count];
            try
            {
                for (var i = 0; i < columnMap.Length; ++i)
                {
                    var column = columnMap[i];
                    if (column == null)
                        continue;
                    var value = i < values.Count ? values[i] : null;
                    fields[column.Ordinal] = value == null ? DBNull.Value : column.DataType.IsInstanceOfType(value) ? value
                        : settings.TypeConverter != null ? settings.TypeConverter(value, column.DataType)
                        : ConvertCellValue(value, column.DataType, workbook.Uses1904Dates);
                }

                var shouldAdd = fields.Any(value => value != null && value != DBNull.Value && value is not "");
                if (rowNumberColumn != null)
                    fields[rowNumberColumn.Ordinal] = index;
                if (settings.ShouldAddRow?.Invoke(table, fields) ?? shouldAdd)
                    table.Rows.Add(fields);
            }
            catch (Exception ex) when (settings.RowAddErrorHandler != null && ex is not OperationCanceledException)
            {
                settings.RowAddErrorHandler(ex, index);
            }
        }
    }

    private static DataColumn[] MapColumns(DataTable table, bool createColumns, DataColumn rowNumberColumn,
        IList<object> headers, SpreadsheetTableReadSettings settings)
    {
        var map = new DataColumn[headers.Count];
        var mapped = new HashSet<DataColumn>();
        for (var i = 0; i < headers.Count; ++i)
        {
            var name = Convert.ToString(headers[i], Invariant).TrimOrNull();
            if (name == null)
                continue;
            if (settings.ColumnMapper != null)
                name = settings.ColumnMapper(name);
            if (name == null)
                continue;
            var column = table.Columns[name];
            if (column != null && (column == rowNumberColumn || mapped.Contains(column)))
            {
                name = settings.DuplicateColumnRenamer?.Invoke(table, name)
                    ?? throw new DuplicateNameException($"Duplicate mapped column '{name}'.");
                column = table.Columns[name];
                if (column != null && (column == rowNumberColumn || mapped.Contains(column)))
                    throw new DuplicateNameException($"Duplicate mapped column '{name}'.");
            }
            if (column == null && createColumns)
                column = table.Columns.Add(name, typeof(string));
            if (column != null)
                mapped.Add(column);
            map[i] = column;
        }
        return map;
    }

    private static int GetRowNumber(XElement row, XNamespace ns, int fallback)
    {
        if ((string)row.Attribute(ExcelXmlNames.RowAttributes.Index) is { } number)
            return ParseRowNumber(number);
        return (string)row.Element(ns + ExcelXmlNames.WorksheetElements.Cell)?.Attribute(ExcelXmlNames.CellAttributes.Reference) is { } reference
            ? ParseCellReference(reference).Row : fallback;
    }

    private static int ParseRowNumber(ReadOnlySpan<char> number)
        => int.TryParse(number, NumberStyles.None, Invariant, out var value) && value > 0 && value <= MaxRows
            ? value : throw new InvalidDataException($"Invalid worksheet row number '{number}'.");

    private static (int Column, int Row) ParseCellReference(string reference)
    {
        var column = 0;
        var i = 0;
        while (i < reference.Length && reference[i] is >= 'A' and <= 'Z')
        {
            column = column * 26 + reference[i++] - 'A' + 1;
            if (column > MaxColumns)
                break;
        }
        if (column == 0 || column > MaxColumns)
            throw new InvalidDataException($"Invalid cell reference '{reference}'.");
        return (column - 1, ParseRowNumber(reference.AsSpan(i)));
    }

    private static IList<object> ReadCells(XElement row, Workbook workbook, bool asText, int rowNumber, CancellationToken cancellationToken)
    {
        var ns = workbook.Namespace;
        var values = new List<object>();
        foreach (var cell in row.Elements(ns + ExcelXmlNames.WorksheetElements.Cell))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reference = (string)cell.Attribute(ExcelXmlNames.CellAttributes.Reference);
            var (column, cellRow) = reference != null ? ParseCellReference(reference) : (values.Count, rowNumber);
            if (column < values.Count || column >= MaxColumns || cellRow != rowNumber)
                throw new InvalidDataException($"Invalid cell position '{reference}' in worksheet row {rowNumber}.");
            while (values.Count < column)
                values.Add(null);
            values.Add(ReadCellValue(cell, workbook, asText));
        }
        return values;
    }

    private static object ReadCellValue(XElement cell, Workbook workbook, bool asText)
    {
        var ns = workbook.Namespace;
        var type = (string)cell.Attribute(ExcelXmlNames.CellAttributes.Type);
        if (type == ExcelXmlNames.CellTypes.InlineString)
            return cell.Element(ns + ExcelXmlNames.TextElements.InlineString) is { } inline ? ReadText(inline, ns) : null;
        var value = cell.Element(ns + ExcelXmlNames.WorksheetElements.CellValue)?.Value;
        if (value == null)
            return null;
        return type switch
        {
            ExcelXmlNames.CellTypes.SharedString => int.TryParse(value, NumberStyles.None, Invariant, out var index) && index < workbook.SharedStrings.Length
                ? workbook.SharedStrings[index] : throw new InvalidDataException($"Invalid shared string index '{value}'."),
            ExcelXmlNames.CellTypes.Boolean when !asText => value switch
            {
                "1" => true,
                "0" => false,
                _ => throw new InvalidDataException($"Invalid Boolean cell value '{value}'."),
            },
            ExcelXmlNames.CellTypes.String => DecodeText(value),
            _ => value,
        };
    }

    private static object ConvertCellValue(object value, Type type, bool uses1904Dates)
    {
        if (value is string text)
        {
            if (type == typeof(DateTime) && double.TryParse(text, NumberStyles.Float, Invariant, out var serial))
                return DateTime.FromOADate(uses1904Dates ? serial + 1462 : serial is > 0 and < 60 ? serial + 1 : serial);
            if (type == typeof(decimal) && decimal.TryParse(text, NumberStyles.Float, Invariant, out var number))
                return number;
            if (type == typeof(bool) && text is "0" or "1")
                return text == "1";
        }
        return Convert.ChangeType(value, type, Invariant);
    }
}
