using System.Data;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets;

/// <summary>Describes a duplicate column name encountered while mapping a worksheet header.</summary>
/// <param name="Table">The destination table.</param>
/// <param name="ColumnName">The mapped column name before duplicate renaming.</param>
/// <param name="ColumnIndex">The zero-based source column index, including skipped columns.</param>
/// <param name="DuplicateCount">The number of collisions with this destination column in the current header, starting at one.</param>
public record DuplicateColumnNameInfo(DataTable Table, string ColumnName, int ColumnIndex, int DuplicateCount);
