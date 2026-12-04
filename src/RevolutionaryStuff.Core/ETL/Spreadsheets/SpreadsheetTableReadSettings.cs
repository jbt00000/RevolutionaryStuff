using System.Data;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

public class SpreadsheetTableReadSettings
{
    /// <summary>Zero-based worksheet index. When neither name nor index is supplied, selects the first worksheet.</summary>
    public int? SheetNumber { get; set; }
    public string SheetName { get; set; }
    public bool UseSheetNameForTableName { get; set; } = true;
    /// <summary>Skips this many worksheet rows before reading the header or data. Takes precedence over <see cref="SkipWhileTester"/>.</summary>
    public int? SkipRawRows { get; set; }
    public Func<IList<object>, bool> SkipWhileTester { get; set; }
    public bool TreatAllValuesAsText { get; set; }
    /// <summary>Uses the first remaining row as column names. A headerless read requires existing columns.</summary>
    public bool HasHeaderRow { get; set; } = true;
    public string RowNumberColumnName { get; set; }
    /// <summary>Returns a replacement name when a mapped header collides with an already mapped column or the row number column.</summary>
    public Func<DuplicateColumnNameInfo, string> DuplicateColumnRenamer { get; set; }
    public Func<string, string> ColumnMapper { get; set; }
    public Func<object, Type, object> TypeConverter { get; set; }
    /// <summary>Overrides the default filter, which skips rows with no data in mapped columns.</summary>
    public Func<DataTable, object[], bool> ShouldAddRow { get; set; }
    /// <summary>Handles row conversion or insertion errors. Receives the zero-based data row index after skipping rows and headers.</summary>
    public Action<Exception, int> RowAddErrorHandler { get; set; }
}
