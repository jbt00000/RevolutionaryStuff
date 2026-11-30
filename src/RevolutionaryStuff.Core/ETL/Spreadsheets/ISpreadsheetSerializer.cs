using System.Data;
using System.IO;
using System.Threading;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

/// <summary>Reads and writes tabular spreadsheet data. Caller-owned streams remain open.</summary>
/// <remarks>Failure or cancellation can leave partially populated tables or partial output.</remarks>
public interface ISpreadsheetSerializer
{
    /// <summary>Reads one sheet into a table with no rows. Existing columns determine the destination schema.</summary>
    Task ReadAsync(Stream source, DataTable destination, SpreadsheetTableReadSettings settings = null,
        CancellationToken cancellationToken = default);

    /// <summary>Adds a table for each selected sheet. With no selection, reads all worksheets in workbook order.</summary>
    Task ReadAsync(Stream source, DataSet destination, SpreadsheetReadSettings settings = null,
        CancellationToken cancellationToken = default);

    Task<DataSet> ReadAsync(Stream source, SpreadsheetReadSettings settings = null,
        CancellationToken cancellationToken = default)
    { 
        DataSet ds = new DataSet();
        return ReadAsync(source, ds, settings, cancellationToken).ContinueWith(t => ds, cancellationToken);
    }

    /// <summary>Writes a new spreadsheet with a single sheet.</summary>
    Task WriteAsync(DataTable source, Stream destination, SpreadsheetWriteSettings settings = null,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a new spreadsheet with one sheet per table.</summary>
    Task WriteAsync(DataSet source, Stream destination, SpreadsheetWriteSettings settings = null,
        CancellationToken cancellationToken = default);
}
