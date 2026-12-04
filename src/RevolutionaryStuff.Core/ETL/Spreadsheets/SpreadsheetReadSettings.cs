using System.Data;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

public class SpreadsheetReadSettings
{
    public IList<SpreadsheetTableReadSettings> SheetSettings { get; set; }
    public SpreadsheetTableReadSettings DefaultSheetSettings { get; set; }
    public Func<DataTable> CreateDataTable { get; set; }
}
