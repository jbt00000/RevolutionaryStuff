# RevolutionaryStuff.Core

Foundation utilities and helpers used across all RevolutionaryStuff libraries, including collection helpers, DI extensions, configuration, reflection, and general-purpose abstractions.

## Spreadsheet import and export

`UseRevolutionaryStuffCore()` registers the same Excel serializer as `ISpreadsheetSerializer` (`RevolutionaryStuff.Core.ETL.Spreadsheets`) and `IExcelSpreadsheetSerializer` (`RevolutionaryStuff.Core.ETL.Spreadsheets.Excel`). Its async methods read `.xlsx` worksheets into a `DataTable` or `DataSet` and write new workbooks without the Open XML SDK. The Excel-specific `WriteAsync` overloads accept `ExcelSpreadsheetWriteSettings`, whose `SpreadsheetSettings` property holds the common `SpreadsheetWriteSettings`. The generic write overloads continue to accept the common settings directly.

By default, the first row supplies column names and automatically created columns are strings. To convert values to specific types, supply a row-empty table with typed columns, or a factory that creates one for each worksheet. The importer reads cached formula values, not calculated results, and does not infer dates or retain formatting from styles. The writer emits `DateTime` values as ISO text and does not support templates. The synchronous `ToSpreadSheet` helpers use the same writer unless an explicit template stream is supplied, in which case they retain the legacy template behavior.

To rename duplicate mapped headers, set `SpreadsheetTableReadSettings.DuplicateColumnRenamer` to a callback accepting `DuplicateColumnNameInfo` and returning the replacement name. The info supplies the destination table, mapped name, zero-based source column index (including skipped columns), and collision count for that destination column in the current header (starting at 1). For example, `info => info.ColumnName + (info.DuplicateCount + 1)` adds suffixes starting at 2. A missing callback, null result, or replacement that still collides causes a `DuplicateNameException`.

Excel writes use a workbook-wide shared string table by default, reusing an index for text repeated across worksheets. To write inline strings instead, set `ExcelSpreadsheetWriteSettings.UseSharedStrings` to `false`.

Input and output streams remain open. If an operation fails or is canceled, it may leave partially populated tables or partial output.

## What is Revolutionary Stuff
[Revolutionary Stuff](https://revolutionarystuff.com/) is a company [I](https://www.jasonthomas.com/) created a while back to work on creative ideas.

These libraries are a collection of utilities and tools I've created since .NET 1 Beta 2 (don't worry, there have been a few updates since then).

I use these is virtually all of the .NET projects I create to speed my development. 

## License Agreement

Somewhere deep in the GitHub repo and in the NuGet packages you'll find a license agreement.  It's the MIT license.  You can use this code in your projects, commercial or otherwise, with no restrictions.

I offer no warranties of any sort.  But if you find a bug or want to request a change, post a message to the [Issues](https://github.com/jbt00000/RevolutionaryStuff/issues).