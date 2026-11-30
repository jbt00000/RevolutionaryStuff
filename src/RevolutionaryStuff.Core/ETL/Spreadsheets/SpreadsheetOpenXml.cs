namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

internal static class SpreadsheetOpenXml
{
    public static class Namespaces
    {
        public const string Spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        public const string StrictSpreadsheet = "http://purl.oclc.org/ooxml/spreadsheetml/main";
        public const string OfficeDocumentRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        public const string StrictOfficeDocumentRelationships = "http://purl.oclc.org/ooxml/officeDocument/relationships";
        public const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        public const string PackageContentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
    }

    public static class RelationshipTypes
    {
        public const string OfficeDocument = "officeDocument";
        public const string Worksheet = "worksheet";
        public const string SharedStringTable = "sharedStrings";

        public static string TransitionalUri(string type) => $"{Namespaces.OfficeDocumentRelationships}/{type}";
        public static string StrictUri(string type) => $"{Namespaces.StrictOfficeDocumentRelationships}/{type}";
    }

    public static class Parts
    {
        public const string ContentTypeManifest = "[Content_Types].xml";
        public const string PackageRelationships = "_rels/.rels";
        public const string Workbook = "xl/workbook.xml";
        public const string WorksheetsDirectoryName = "worksheets";
        public const string SharedStringTableFileName = "sharedStrings.xml";
        public const string WorkbookContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
        public const string WorksheetContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";
        public const string SharedStringTableContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml";

        public static string RelationshipsFor(string partPath)
        {
            var separator = partPath.LastIndexOf('/') + 1;
            return partPath[..separator] + "_rels/" + partPath[separator..] + ".rels";
        }

        public static string InWorkbookDirectory(string relativePath) => Workbook[..(Workbook.LastIndexOf('/') + 1)] + relativePath;
    }

    public static class WorkbookElements
    {
        public const string Workbook = "workbook";
        public const string WorkbookProperties = "workbookPr";
        public const string BookViews = "bookViews";
        public const string WorkbookView = "workbookView";
        public const string Sheets = "sheets";
        public const string Sheet = "sheet";
    }

    public static class WorksheetElements
    {
        public const string Worksheet = "worksheet";
        public const string SheetViews = "sheetViews";
        public const string SheetView = "sheetView";
        public const string Pane = "pane";
        public const string Selection = "selection";
        public const string SheetData = "sheetData";
        public const string Row = "row";
        public const string Cell = "c";
        public const string CellValue = "v";
        public const string AutoFilter = "autoFilter";
    }

    public static class PackageRelationshipElements
    {
        public const string Relationships = "Relationships";
        public const string Relationship = "Relationship";
    }

    public static class TextElements
    {
        public const string SharedStringTable = "sst";
        public const string SharedStringItem = "si";
        public const string InlineString = "is";
        public const string Run = "r";
        public const string Text = "t";
    }

    public static class CellTypes
    {
        public const string Number = "n";
        public const string Boolean = "b";
        public const string String = "str";
        public const string SharedString = "s";
        public const string InlineString = "inlineStr";
    }

    public static class PackageRelationshipAttributes
    {
        public const string Id = "Id";
        public const string Type = "Type";
        public const string Target = "Target";
        public const string TargetMode = "TargetMode";
    }

    public static class SheetAttributes
    {
        public const string Name = "name";
        public const string SheetId = "sheetId";
        public const string RelationshipId = "id";
    }

    public static class CellAttributes
    {
        public const string Reference = "r";
        public const string Type = "t";
        public const string StyleIndex = "s";
    }

    public static class RowAttributes
    {
        public const string Index = "r";
    }
}
