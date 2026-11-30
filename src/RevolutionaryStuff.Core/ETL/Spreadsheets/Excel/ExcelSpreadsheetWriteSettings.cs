namespace RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

/// <summary>Per-call settings for writing an Excel workbook.</summary>
public class ExcelSpreadsheetWriteSettings
{
    /// <summary>Common spreadsheet settings. When null, the spreadsheet defaults apply.</summary>
    public SpreadsheetWriteSettings SpreadsheetSettings { get; set; }
}
