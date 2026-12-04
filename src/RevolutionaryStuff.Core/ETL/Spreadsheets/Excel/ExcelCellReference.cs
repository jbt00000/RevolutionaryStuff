using System.Globalization;
using System.IO;

namespace RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

internal static class ExcelCellReference
{
    internal const int MaxColumns = 16_384;
    internal const int MaxRows = 1_048_576;

    internal static string Format(int column, int row)
    {
        var reference = "";
        for (; ; )
        {
            reference = (char)('A' + (column % 26)) + reference;
            if (column < 26) break;
            column = (column / 26) - 1;
        }
        return reference + (row + 1).ToString(CultureInfo.InvariantCulture);
    }

    internal static string FormatRange(int startColumn, int startRow, int endColumn, int endRow)
        => Format(startColumn, startRow) + ":" + Format(endColumn, endRow);

    internal static int ParseRowNumber(ReadOnlySpan<char> number)
        => int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 && value <= MaxRows
            ? value : throw new InvalidDataException($"Invalid worksheet row number '{number}'.");

    internal static (int Column, int RowNumber) Parse(string reference)
    {
        var column = 0;
        var i = 0;
        while (i < reference.Length && reference[i] is >= 'A' and <= 'Z')
        {
            column = (column * 26) + reference[i++] - 'A' + 1;
            if (column > MaxColumns)
                break;
        }
        if (column == 0 || column > MaxColumns)
            throw new InvalidDataException($"Invalid cell reference '{reference}'.");
        return (column - 1, ParseRowNumber(reference.AsSpan(i)));
    }
}
