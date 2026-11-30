using RevolutionaryStuff.Core.ETL.Spreadsheets;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

/// <summary>Reads and writes Excel Open XML (.xlsx) spreadsheets, not binary .xls files.</summary>
public interface IExcelSpreadsheetSerializer : ISpreadsheetSerializer;
