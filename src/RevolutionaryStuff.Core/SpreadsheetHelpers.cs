using System.Data;
using System.IO;
using System.IO.Compression;
using System.Xml;
using RevolutionaryStuff.Core.Collections;
using RevolutionaryStuff.Core.ETL;
using RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;
using ExcelXmlNames = RevolutionaryStuff.Core.ETL.Spreadsheets.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core;

public static class SpreadsheetHelpers
{
    private static readonly IExcelSpreadsheetSerializer ExcelSerializer = new ExcelSpreadsheetSerializer();
    private static readonly string WorksheetRelationshipType = ExcelXmlNames.RelationshipTypes.TransitionalUri(ExcelXmlNames.RelationshipTypes.Worksheet);
    private static readonly string SharedStringTableRelationshipType = ExcelXmlNames.RelationshipTypes.TransitionalUri(ExcelXmlNames.RelationshipTypes.SharedStringTable);

    extension(DataSet source)
    {
        public void ToSpreadSheet(Stream outputStream, Stream templateSpreadsheetStream = null)
        {
            if (templateSpreadsheetStream == null)
            {
                // Run the async writer outside the caller's synchronization context before blocking.
                Task.Run(() => ExcelSerializer.WriteAsync(source, outputStream)).GetAwaiter().GetResult();
                return;
            }

            var outFn = FileSystemHelpers.GetTempFileName(MimeType.Application.SpreadSheet.MicrosoftExcelOpenXml.PrimaryFileExtension);
            try
            {
                source.ToSpreadSheet(outFn, templateSpreadsheetStream);
                outputStream.CopyFrom(outFn);
            }
            finally
            {
                FileSystemHelpers.FileTryDelete(outFn);
            }
        }
        public void ToSpreadSheet(string outputPath, Stream templateSpreadsheetStream = null)
        {
            ArgumentNullException.ThrowIfNull(source);
            Requires.Text(outputPath);
            if (templateSpreadsheetStream == null)
            {
                outputPath = Path.GetFullPath(outputPath);
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                using var outputStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
                source.ToSpreadSheet(outputStream);
                return;
            }

            WriteWithTemplate(source, outputPath, templateSpreadsheetStream);
        }
    }

    private static void WriteWithTemplate(DataSet source, string outputPath, Stream templateSpreadsheetStream)
    {
        Requires.ReadableStreamArg(templateSpreadsheetStream);

        var dir = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(dir);
        try
        {
            var tfn = FileSystemHelpers.GetTempFileName(MimeType.Application.SpreadSheet.MicrosoftExcelOpenXml.PrimaryFileExtension, dir);
            templateSpreadsheetStream.CopyTo(tfn);
            var workDir = Path.Combine(dir, "t");
            ZipFile.ExtractToDirectory(tfn, workDir);
            var sharedStringsPath = Path.Combine(workDir, ExcelXmlNames.Parts.InWorkbookDirectory(ExcelXmlNames.Parts.SharedStringTableFileName));
            var indexBySharedString = LoadSharedStrings(sharedStringsPath);

            var itemsByType = new MultipleValueDictionary<string, Item>
            {
                { SharedStringTableRelationshipType, new Item(ExcelXmlNames.Parts.SharedStringTableFileName) }
            };
            foreach (DataTable dt in source.Tables)
            {
                var fn = RegexHelpers.Common.NonWordChars().Replace(dt.TableName, " ").ToUpperCamelCase();
                var target = $"{ExcelXmlNames.Parts.WorksheetsDirectoryName}/{fn}.xml";
                var sheetPath = Path.Combine(workDir, ExcelXmlNames.Parts.InWorkbookDirectory(target));
                SaveSheet(sheetPath, indexBySharedString, dt);
                itemsByType.Add(WorksheetRelationshipType, new Item(target) { Name = dt.TableName });
        }

            SaveSharedStrings(sharedStringsPath, indexBySharedString);
            SaveRels(Path.Combine(workDir, ExcelXmlNames.Parts.RelationshipsFor(ExcelXmlNames.Parts.Workbook)), itemsByType);
            SaveWorkbook(Path.Combine(workDir, ExcelXmlNames.Parts.Workbook), itemsByType);
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
            FileSystemHelpers.FileTryDelete(outputPath);
            ZipFile.CreateFromDirectory(workDir, outputPath);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private static void SaveWorkbook(string relsPath, MultipleValueDictionary<string, Item> itemsByType)
    {
        var doc = new XmlDocument();
        doc.Load(relsPath);
        var mgr = new XmlNamespaceManager(doc.NameTable);
        mgr.AddNamespace("z", ExcelXmlNames.Namespaces.Spreadsheet);
        var sheetsNode = (XmlElement)doc.DocumentElement.SelectSingleNode($"//z:{ExcelXmlNames.WorkbookElements.Sheets}", mgr);
        foreach (var item in itemsByType[WorksheetRelationshipType].Where(z => z.IsNew))
        {
            var el = doc.CreateElement(ExcelXmlNames.WorkbookElements.Sheet, ExcelXmlNames.Namespaces.Spreadsheet);
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.SheetAttributes.Name, null, item.Name));
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.SheetAttributes.SheetId, null, (sheetsNode.ChildNodes.Count + 1).ToString()));
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.SheetAttributes.RelationshipId, ExcelXmlNames.Namespaces.OfficeDocumentRelationships, item.Id, "r"));
            sheetsNode.AppendChild(el);
        }
        doc.Save(relsPath);
    }

    private static void SaveRels(string relsPath, MultipleValueDictionary<string, Item> itemsByType)
    {
        var doc = new XmlDocument();
        doc.Load(relsPath);
        var relsNode = doc.DocumentElement;
        foreach (var relNode in relsNode.ChildNodes.OfType<XmlElement>())
        {
            if (relNode.NamespaceURI != ExcelXmlNames.Namespaces.PackageRelationships || relNode.LocalName != ExcelXmlNames.PackageRelationshipElements.Relationship) continue;
            var id = relNode.GetAttribute(ExcelXmlNames.PackageRelationshipAttributes.Id);
            var type = relNode.GetAttribute(ExcelXmlNames.PackageRelationshipAttributes.Type);
            var target = relNode.GetAttribute(ExcelXmlNames.PackageRelationshipAttributes.Target);
            foreach (var item in itemsByType[type])
            {
                if (0 == string.Compare(item.Target, target, true))
                {
                    item.Id = id;
                    break;
                }
            }
        }
        foreach (var kvp in itemsByType.AtomEnumerable.Where(z => z.Value.Id == null))
        {
            var item = kvp.Value;
            item.Id = Item.CreateId();
            item.IsNew = true;
            var el = doc.CreateElement(ExcelXmlNames.PackageRelationshipElements.Relationship, ExcelXmlNames.Namespaces.PackageRelationships);
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.PackageRelationshipAttributes.Id, null, item.Id));
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.PackageRelationshipAttributes.Type, null, kvp.Key));
            el.Attributes.Append(doc.CreateAttributeWithValue(ExcelXmlNames.PackageRelationshipAttributes.Target, null, item.Target));
            relsNode.AppendChild(el);
        }
        doc.Save(relsPath);
    }

    private class Item
    {
        public static string CreateId()
            => $"rId{Stuff.RandomWithRandomSeed.Next()}";

        public string Target;
        public string Id;
        public string Name;
        public bool IsNew;

        public Item(string path, string id = null)
        {
            Target = path.Replace("\\", "/");
            Id = id;
        }
    }

    private static void SaveSheet(string path, IDictionary<string, int> indexBySharedString, DataTable dt)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var writer = XmlWriter.Create(path);
        writer.WriteStartDocument(true);
        writer.WriteStartElement(ExcelXmlNames.WorksheetElements.Worksheet, ExcelXmlNames.Namespaces.Spreadsheet);
        {
            writer.WriteStartElement(ExcelXmlNames.WorksheetElements.SheetViews, ExcelXmlNames.Namespaces.Spreadsheet);
            {
                writer.WriteStartElement(ExcelXmlNames.WorksheetElements.SheetView, ExcelXmlNames.Namespaces.Spreadsheet);
                writer.WriteAttributeString("tabSelected", "1");
                writer.WriteAttributeString("workbookViewId", "0");
                {
                    writer.WriteElement(ExcelXmlNames.WorksheetElements.Pane, ExcelXmlNames.Namespaces.Spreadsheet, null, new { ySplit = 1, topLeftCell = "A2", activePane = "bottomLeft", state = "frozen" });
                    writer.WriteElement(ExcelXmlNames.WorksheetElements.Selection, ExcelXmlNames.Namespaces.Spreadsheet, null, new { pane = "bottomLeft" });
                }
                writer.WriteEndElement(); //SheetView
            }
            writer.WriteEndElement(); //SheetViews
            writer.WriteStartElement(ExcelXmlNames.WorksheetElements.SheetData, ExcelXmlNames.Namespaces.Spreadsheet);
            {
                WriteTableHeaders(writer, dt.Columns, indexBySharedString);
                var rowNum = 1;
                foreach (DataRow row in dt.Rows)
                {
                    WriteRow(writer, row, indexBySharedString, rowNum++);
                }
            }
            writer.WriteEndElement(); //sheetdata
            writer.WriteElement(ExcelXmlNames.WorksheetElements.AutoFilter, ExcelXmlNames.Namespaces.Spreadsheet, null, new { @ref = CreateCellReference(0, 0, dt.Columns.Count - 1, dt.Rows.Count) });
        }
        writer.WriteEndElement(); //worksheet
        writer.WriteEndDocument();
    }

    private static void WriteRow(XmlWriter writer, DataRow row, IDictionary<string, int> indexBySharedString, int absRowNum)
    {
        writer.WriteStartElement(ExcelXmlNames.WorksheetElements.Row, ExcelXmlNames.Namespaces.Spreadsheet);
        writer.WriteAttributeString(ExcelXmlNames.RowAttributes.Index, (1 + absRowNum).ToString());
        var colNum = 0;
        foreach (var val in row.ItemArray)
        {
            WriteCell(writer, colNum++, absRowNum, val, indexBySharedString);
        }
        writer.WriteEndElement(); //row
    }

    private static void WriteTableHeaders(XmlWriter writer, DataColumnCollection cols, IDictionary<string, int> indexBySharedString)
    {
        writer.WriteStartElement(ExcelXmlNames.WorksheetElements.Row, ExcelXmlNames.Namespaces.Spreadsheet);
        writer.WriteAttributeString(ExcelXmlNames.RowAttributes.Index, "1");
        foreach (DataColumn col in cols)
        {
            WriteCell(writer, col.Ordinal, 0, col.ColumnName, indexBySharedString, 14);
        }
        writer.WriteEndElement(); //row
    }

    private static void WriteCell(XmlWriter writer, int colNum, int rowNum, object val, IDictionary<string, int> indexBySharedString, int? style = null)
    {
        string cellType;
        string cellValue;

        if (val == null || val == DBNull.Value) val = "";
        var t = val.GetType();
        if (t.IsNumber())
        {
            cellValue = val.ToString();
            cellType = ExcelXmlNames.CellTypes.Number;
        }
        else if (t == typeof(bool))
        {
            cellValue = (bool)val ? "1" : "0";
            cellType = ExcelXmlNames.CellTypes.Boolean;
        }
        else if (t == typeof(DateTime))
        {
            cellValue = ((DateTime)val).Date.ToShortDateString();
            cellType = ExcelXmlNames.CellTypes.String;
        }
        else
        {
            cellValue = FindOrCreateSharedString(indexBySharedString, Stuff.ObjectToString(val)).ToString();
            cellType = ExcelXmlNames.CellTypes.SharedString;
        }


        writer.WriteStartElement(ExcelXmlNames.WorksheetElements.Cell, ExcelXmlNames.Namespaces.Spreadsheet);
        writer.WriteAttributeString(ExcelXmlNames.CellAttributes.Reference, CreateCellReference(colNum, rowNum));
        if (style != null)
        {
            writer.WriteAttributeString(ExcelXmlNames.CellAttributes.StyleIndex, style.ToString());
        }
        writer.WriteAttributeString(ExcelXmlNames.CellAttributes.Type, cellType);
        writer.WriteElement(ExcelXmlNames.WorksheetElements.CellValue, ExcelXmlNames.Namespaces.Spreadsheet, cellValue);
        writer.WriteEndElement(); //cell
    }

    public static string CreateCellReference(int colStart, int rowStart, int colEnd, int rowEnd)
    {
        return CreateCellReference(colStart, rowStart) + ":" + CreateCellReference(colEnd, rowEnd);
    }

    public static string CreateCellReference(int colNum, int rowNum)
    {
        var cr = "";
        for (; ; )
        {
            cr = ((char)('A' + (colNum % 26))) + cr;
            if (colNum < 26) break;
            colNum = (colNum / 26) - 1;
        }
        cr += (rowNum + 1).ToString();
        return cr;
    }

    extension(IDictionary<string, int> sources)
    {
        internal int FindOrCreateSharedString(string s)
        {
            if (!sources.TryGetValue(s, out var pos))
            {
                pos = sources.Count;
                sources[s] = pos;
            }
            return pos;
        }
    }

    private static IDictionary<string, int> LoadSharedStrings(string sharedStringsPath)
    {
        Requires.Text(sharedStringsPath);

        using var st = File.Exists(sharedStringsPath) ? (Stream)File.OpenRead(sharedStringsPath) : new MemoryStream();
        return LoadSharedStrings(st);
    }

    internal static IDictionary<string, int> LoadSharedStrings(Stream st)
    {
        Requires.ReadableStreamArg(st);

        var d = new Dictionary<string, int>();
        if (st.Length > 0)
        {
            var reader = XmlReader.Create(st, new XmlReaderSettings { CloseInput = false });
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == ExcelXmlNames.TextElements.Text && reader.NamespaceURI == ExcelXmlNames.Namespaces.Spreadsheet)
                {
                    for (; reader.Read();)
                    {
                        if (reader.NodeType == XmlNodeType.Text)
                        {
                            d[reader.Value] = d.Count;
                            break;
                        }
                    }
                }
            }
        }
        return d;
    }

    private static void SaveSharedStrings(string sharedStringsPath, IDictionary<string, int> sharedStrings)
    {
        Requires.Text(sharedStringsPath);
        using var st = File.Create(sharedStringsPath);
        SaveSharedStrings(st, sharedStrings);
    }

    internal static void SaveSharedStrings(Stream st, IDictionary<string, int> sharedStrings = null)
    {
        Requires.WriteableStreamArg(st);
        sharedStrings ??= new Dictionary<string, int>();

        using var writer = XmlWriter.Create(st);
        writer.WriteStartDocument(true);
        writer.WriteStartElement(ExcelXmlNames.TextElements.SharedStringTable, ExcelXmlNames.Namespaces.Spreadsheet);
        writer.WriteAttributeString("count", sharedStrings.Count.ToString());
        writer.WriteAttributeString("uniqueCount", sharedStrings.Count.ToString());
        var lastNum = -1;
        foreach (var kvp in sharedStrings.ToList().OrderBy(z => z.Value))
        {
            if (++lastNum != kvp.Value) throw new Exception("Shared strings not in order or zero based");
            writer.WriteStartElement(ExcelXmlNames.TextElements.SharedStringItem, ExcelXmlNames.Namespaces.Spreadsheet);
            writer.WriteStartElement(ExcelXmlNames.TextElements.Text, ExcelXmlNames.Namespaces.Spreadsheet);
            writer.WriteString(kvp.Key);
            writer.WriteEndElement();//t                    
            writer.WriteEndElement();//si                    
        }
        writer.WriteEndElement();//sst
        writer.WriteEndDocument();
        writer.Flush();
    }
}
