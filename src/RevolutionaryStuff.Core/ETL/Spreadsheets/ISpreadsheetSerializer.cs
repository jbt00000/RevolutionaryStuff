using System.Data;
using System.IO;
using System.Threading;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

/// <summary>Reads and writes tabular spreadsheet data. Caller-owned streams remain open.</summary>
/// <remarks>Failure or cancellation can leave partially populated tables or partial output.</remarks>
public interface ISpreadsheetSerializer
{
    /// <summary>Reads one sheet into a table with no rows. Existing columns determine the destination schema.</summary>
    Task ReadSheetAsync(Stream source, DataTable destination, SpreadsheetTableReadSettings settings = null,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a table for each selected sheet. With no selection, reads all worksheets in workbook order.</summary>
    Task ReadWorkbookAsync(Stream source, DataSet destination, SpreadsheetReadSettings settings = null,
        CancellationToken cancellationToken = default);

    async Task<DataTable> ReadSheetAsync(Stream source, SpreadsheetTableReadSettings settings = null,
        CancellationToken cancellationToken = default)
    {
        DataTable dt = new();
        await ReadSheetAsync(source, dt, settings, cancellationToken);
        return dt;
    }

    async Task<DataSet> ReadWorkbookAsync(Stream source, SpreadsheetReadSettings settings = null,
        CancellationToken cancellationToken = default)
    { 
        DataSet ds = new();
        await ReadWorkbookAsync(source, ds, settings, cancellationToken);
        return ds;
    }

    /// <summary>Writes a new spreadsheet with a single sheet.</summary>
    Task WriteSheetAsync(DataTable source, Stream destination, SpreadsheetWriteSettings settings = null,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a new spreadsheet with one sheet per table.</summary>
    Task WriteWorkbookAsync(DataSet source, Stream destination, SpreadsheetWriteSettings settings = null,
        CancellationToken cancellationToken = default);
}
