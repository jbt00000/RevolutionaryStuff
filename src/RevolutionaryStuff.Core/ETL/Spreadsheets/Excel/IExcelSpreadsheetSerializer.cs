using System.Data;
using System.IO;
using System.Threading;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

/// <summary>Reads and writes Excel Open XML (.xlsx) spreadsheets, not binary .xls files.</summary>
public interface IExcelSpreadsheetSerializer : ISpreadsheetSerializer
{
    /// <summary>Writes a new Excel workbook with a single worksheet.</summary>
    Task WriteAsync(DataTable source, Stream destination, ExcelSpreadsheetWriteSettings excelSettings,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a new Excel workbook with one worksheet per table.</summary>
    Task WriteAsync(DataSet source, Stream destination, ExcelSpreadsheetWriteSettings excelSettings,
        CancellationToken cancellationToken = default);
}
