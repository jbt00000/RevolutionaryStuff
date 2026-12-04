using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RevolutionaryStuff.Core.ETL;
using RevolutionaryStuff.Core.ETL.Spreadsheets;
using RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

namespace RevolutionaryStuff.Core.Tests;

[TestClass]
public class ExcelSpreadsheetSerializerTests
{
    private static FileStream OpenFixture(string name) => File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [TestMethod]
    public void CoreRegistersOneExcelSerializerForBothInterfaces()
    {
        using var provider = new ServiceCollection().UseRevolutionaryStuffCore().BuildServiceProvider();
        using var scope = provider.CreateScope();
        Assert.AreSame(provider.GetRequiredService<ISpreadsheetSerializer>(),
            scope.ServiceProvider.GetRequiredService<IExcelSpreadsheetSerializer>());
    }

    [TestMethod]
    public async Task ReadAsyncReadsSharedStringsSparseCellsAndCachedValuesFromDisk()
    {
        using var source = OpenFixture("SharedStrings.xlsx");
        using var destination = new DataSet();
        destination.Tables.Add("Existing");
        await Serializer().ReadWorkbookAsync(source, destination, new SpreadsheetReadSettings
        {
            DefaultSheetSettings = new SpreadsheetTableReadSettings
            {
                SkipWhileTester = row => Equals(row[0], "synthetic title"),
                TreatAllValuesAsText = true,
                RowNumberColumnName = "Index",
            },
        });

        CollectionAssert.AreEqual(new[] { "Existing", "Orders", "Notes" },
            destination.Tables.Cast<DataTable>().Select(table => table.TableName).ToArray());
        var orders = destination.Tables["Orders"];
        Assert.HasCount(2, orders.Rows);
        Assert.AreEqual(typeof(string), orders.Columns["Amount"].DataType);
        Assert.AreEqual("North Wind", orders.Rows[0]["Name"]);
        Assert.AreEqual("1", orders.Rows[0]["Active"]);
        Assert.AreEqual("1.25E+2", orders.Rows[0]["Amount"]);
        Assert.AreEqual("5", orders.Rows[0]["Total"]);
        Assert.AreEqual("edge", orders.Rows[0]["Far"]);
        Assert.AreEqual(2, orders.Rows[1]["Index"]);
        Assert.IsTrue(orders.Rows[1].IsNull("Far"));
        Assert.AreEqual("  preserve spaces  ", destination.Tables["Notes"].Rows[0]["Text"]);
        Assert.IsTrue(source.CanRead);
    }

    [TestMethod]
    public async Task ReadAsyncUsesTypedTableFactoryAndReportsRowConversionFailures()
    {
        using var source = OpenFixture("SharedStrings.xlsx");
        using var destination = new DataSet();
        var errors = new List<(Exception Error, int Row)>();
        await Serializer().ReadWorkbookAsync(source, destination, new SpreadsheetReadSettings
        {
            SheetSettings = [new()
            {
                SheetName = "orders",
                SkipRawRows = 1,
                SkipWhileTester = _ => throw new InvalidOperationException("Explicit row count must win."),
                RowAddErrorHandler = (error, row) => errors.Add((error, row)),
                UseSheetNameForTableName = false,
            }],
            CreateDataTable = () =>
            {
                var table = new DataTable("Typed");
                table.Columns.Add("Amount", typeof(decimal));
                table.Columns.Add("Date", typeof(DateTime));
                table.Columns.Add("Active", typeof(bool));
                return table;
            },
        });

        Assert.HasCount(1, destination.Tables);
        var result = destination.Tables["Typed"];
        Assert.HasCount(1, result.Rows);
        CollectionAssert.AreEqual(new object[] { 125m, new DateTime(2024, 1, 2), true }, result.Rows[0].ItemArray);
        Assert.HasCount(1, errors);
        Assert.IsInstanceOfType<FormatException>(errors[0].Error);
        Assert.AreEqual(2, errors[0].Row);
    }

    [TestMethod]
    public async Task ReadAsyncSupportsMappingDuplicatesAndFiltering()
    {
        using var source = OpenFixture("SharedStrings.xlsx");
        using var table = new DataTable();
        await Serializer().ReadSheetAsync(source, table, new SpreadsheetTableReadSettings
        {
            SheetNumber = 1,
            ColumnMapper = name => name == "Drop" ? null : "Value",
            DuplicateColumnRenamer = info => info.ColumnName + "2",
            ShouldAddRow = (_, fields) => !Equals(fields[1], "second"),
        });

        Assert.AreEqual("Notes", table.TableName);
        CollectionAssert.AreEqual(new[] { "Value", "Value2" }, table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToArray());
        Assert.IsEmpty(table.Rows);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ReadAsyncProvidesDuplicateColumnContext(bool useExistingColumns)
    {
        using var original = new DataTable("Duplicates");
        foreach (var name in new[] { "First", "Drop", "Second", "OtherFirst", "Third", "OtherSecond" })
            original.Columns.Add(name);
        original.Rows.Add("a", "ignored", "b", "x", "c", "y");
        using var source = new MemoryStream();
        await Serializer().WriteSheetAsync(original, source);
        source.Position = 0;
        using var table = new DataTable();
        var expectedNames = new[] { "Value", "Value2", "Other", "Value3", "Other2" };
        if (useExistingColumns)
            foreach (var name in expectedNames)
                table.Columns.Add(name);
        var duplicates = new List<DuplicateColumnNameInfo>();
        await Serializer().ReadSheetAsync(source, table, new SpreadsheetTableReadSettings
        {
            ColumnMapper = name => name == "Drop" ? null : name.StartsWith("Other", StringComparison.Ordinal) ? "Other" : "Value",
            DuplicateColumnRenamer = info =>
            {
                duplicates.Add(info);
                return info.ColumnName + (info.DuplicateCount + 1);
            },
        });

        CollectionAssert.AreEqual(new[]
        {
            new DuplicateColumnNameInfo(table, "Value", 2, 1),
            new DuplicateColumnNameInfo(table, "Value", 4, 2),
            new DuplicateColumnNameInfo(table, "Other", 5, 1),
        }, duplicates.ToArray());
        CollectionAssert.AreEqual(expectedNames, table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToArray());
        Assert.HasCount(1, table.Rows);
        CollectionAssert.AreEqual(new object[] { "a", "b", "x", "c", "y" }, table.Rows[0].ItemArray);
    }

    [TestMethod]
    public async Task ReadAsyncProvidesDuplicateContextForRowNumberColumn()
    {
        using var source = OpenFixture("InlineStrings.xlsx");
        using var table = new DataTable();
        var duplicates = new List<DuplicateColumnNameInfo>();
        await Serializer().ReadSheetAsync(source, table, new SpreadsheetTableReadSettings
        {
            RowNumberColumnName = "Index",
            ColumnMapper = _ => "Index",
            DuplicateColumnRenamer = info =>
            {
                duplicates.Add(info);
                return info.ColumnName + info.DuplicateCount;
            },
        });

        CollectionAssert.AreEqual(new[]
        {
            new DuplicateColumnNameInfo(table, "Index", 0, 1),
            new DuplicateColumnNameInfo(table, "Index", 1, 2),
            new DuplicateColumnNameInfo(table, "Index", 2, 3),
        }, duplicates.ToArray());
        CollectionAssert.AreEqual(new[] { "Index", "Index1", "Index2", "Index3" },
            table.Columns.Cast<DataColumn>().Select(column => column.ColumnName).ToArray());
        Assert.HasCount(1, table.Rows);
        Assert.AreEqual(0, table.Rows[0]["Index"]);
        Assert.AreEqual("  Rocket  ", table.Rows[0]["Index1"]);
    }

    [TestMethod]
    [DataRow("missing")]
    [DataRow("null")]
    [DataRow("duplicate")]
    public async Task ReadAsyncRejectsUnresolvedDuplicateColumnNames(string resolution)
    {
        using var source = OpenFixture("SharedStrings.xlsx");
        using var table = new DataTable();
        var settings = new SpreadsheetTableReadSettings
        {
            SheetNumber = 1,
            ColumnMapper = _ => "Value",
        };
        if (resolution != "missing")
            settings.DuplicateColumnRenamer = info => resolution == "null" ? null : info.ColumnName;

        await Assert.ThrowsAsync<DuplicateNameException>(() => Serializer().ReadSheetAsync(source, table, settings));
    }

    [TestMethod]
    public async Task ReadAsyncHandlesInlineStringsAnd1904DatesWithoutSharedStringPart()
    {
        using var file = OpenFixture("InlineStrings.xlsx");
        using var source = new NonSeekableStream(file);
        using var table = new DataTable();
        table.Columns.Add("Item");
        table.Columns.Add("Date", typeof(DateTime));
        table.Columns.Add("Active", typeof(bool));
        await Serializer().ReadSheetAsync(source, table);

        Assert.AreEqual("Inline", table.TableName);
        Assert.HasCount(1, table.Rows);
        CollectionAssert.AreEqual(new object[] { "  Rocket  ", new DateTime(1904, 1, 2), false }, table.Rows[0].ItemArray);
        Assert.IsTrue(source.CanRead);
        Assert.IsTrue(file.CanRead);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task WriteAsyncCreatesWorkbookPartsAndRoundTripsTabularValues(bool useSharedStrings)
    {
        using var data = new DataSet();
        var items = data.Tables.Add("One & Two");
        items.Columns.Add("Text");
        items.Columns.Add("Number", typeof(decimal));
        items.Columns.Add("Boolean", typeof(bool));
        var text = " =2+2 <&> _x0041_\r\u0001 \U0001F680 ";
        items.Rows.Add(text, 12.5m, true);
        var notes = data.Tables.Add("Second");
        notes.Columns.Add("Text");
        notes.Rows.Add("another sheet");
        notes.Rows.Add(text);
        using var bytes = new MemoryStream();
        using var output = new NonSeekableStream(bytes);
        if (useSharedStrings)
            await Serializer().WriteWorkbookAsync(data, output);
        else
            await Serializer().WriteAsync(data, output, new ExcelSpreadsheetWriteSettings { UseSharedStrings = false });

        Assert.IsTrue(output.CanWrite);
        bytes.Position = 0;
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Read, leaveOpen: true))
        {
            Assert.IsNotNull(archive.GetEntry("[Content_Types].xml"));
            Assert.IsNotNull(archive.GetEntry("_rels/.rels"));
            var workbook = ReadPart(archive, "xl/workbook.xml");
            var ns = workbook.Name.Namespace;
            CollectionAssert.AreEqual(new[] { "One & Two", "Second" }, workbook.Element(ns + "sheets")
                .Elements(ns + "sheet").Select(sheet => (string)sheet.Attribute("name")).ToArray());
            var sheet = ReadPart(archive, "xl/worksheets/sheet1.xml");
            var cells = sheet.Descendants(ns + "c").ToDictionary(cell => (string)cell.Attribute("r"));
            Assert.AreEqual(useSharedStrings ? "s" : "inlineStr", (string)cells["A2"].Attribute("t"));
            Assert.IsNull(cells["A2"].Element(ns + "f"));
            Assert.AreEqual("12.5", cells["B2"].Element(ns + "v").Value);
            Assert.AreEqual("b", (string)cells["C2"].Attribute("t"));
            var otherSheet = ReadPart(archive, "xl/worksheets/sheet2.xml");
            var contentTypes = ReadPart(archive, "[Content_Types].xml");
            var sharedStringOverride = contentTypes.Elements().SingleOrDefault(element => (string)element.Attribute("PartName") == "/xl/sharedStrings.xml");
            var relationships = ReadPart(archive, "xl/_rels/workbook.xml.rels");
            var sharedStringRelationship = relationships.Elements().SingleOrDefault(element => (string)element.Attribute("Target") == "sharedStrings.xml");
            if (useSharedStrings)
            {
                Assert.AreEqual("application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml", (string)sharedStringOverride.Attribute("ContentType"));
                Assert.AreEqual("http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings", (string)sharedStringRelationship.Attribute("Type"));
                var sharedStrings = ReadPart(archive, "xl/sharedStrings.xml");
                Assert.AreEqual(ns + "sst", sharedStrings.Name);
                Assert.AreEqual(5, sharedStrings.Elements(ns + "si").Count());
                var otherCells = otherSheet.Descendants(ns + "c").ToDictionary(cell => (string)cell.Attribute("r"));
                Assert.AreEqual(cells["A1"].Element(ns + "v").Value, otherCells["A1"].Element(ns + "v").Value);
                Assert.AreEqual(cells["A2"].Element(ns + "v").Value, otherCells["A3"].Element(ns + "v").Value);
                Assert.IsFalse(sheet.Descendants(ns + "is").Any());
            }
            else
            {
                Assert.IsNull(sharedStringOverride);
                Assert.IsNull(sharedStringRelationship);
                Assert.IsNull(archive.GetEntry("xl/sharedStrings.xml"));
            }
        }

        bytes.Position = 0;
        using var result = new DataSet();
        await Serializer().ReadWorkbookAsync(bytes, result);
        CollectionAssert.AreEqual(new object[] { text, "12.5", "True" }, result.Tables[0].Rows[0].ItemArray);
        Assert.AreEqual("another sheet", result.Tables[1].Rows[0][0]);
        Assert.AreEqual(text, result.Tables[1].Rows[1][0]);
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task WriteAndReadAsyncSupportHeaderlessTablesAndCustomConversion(bool useExcelSettings, bool writeDataSet)
    {
        using var data = new DataSet();
        var table = data.Tables.Add("Values");
        table.Columns.Add("Value", typeof(int));
        table.Rows.Add(42);
        using var stream = new MemoryStream();
        var settings = new SpreadsheetWriteSettings { IncludeColumnHeaders = false };
        var serializer = Serializer();
        if (useExcelSettings)
        {
            var excelSettings = new ExcelSpreadsheetWriteSettings { SpreadsheetSettings = settings };
            await (writeDataSet ? serializer.WriteAsync(data, stream, excelSettings) : serializer.WriteAsync(table, stream, excelSettings));
        }
        else
        {
            ISpreadsheetSerializer spreadsheetSerializer = serializer;
            await (writeDataSet ? spreadsheetSerializer.WriteWorkbookAsync(data, stream, settings) : spreadsheetSerializer.WriteSheetAsync(table, stream, settings));
        }
        stream.Position = 0;
        using var result = table.Clone();
        await serializer.ReadSheetAsync(stream, result, new SpreadsheetTableReadSettings
        {
            HasHeaderRow = false,
            TypeConverter = (value, _) => int.Parse((string)value) + 1,
        });

        Assert.HasCount(1, result.Rows);
        Assert.AreEqual(43, result.Rows[0][0]);
    }

    [TestMethod]
    public async Task CancellationLeavesStreamsOpen()
    {
        using var input = OpenFixture("SharedStrings.xlsx");
        using var output = new MemoryStream();
        using var table = new DataTable();
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Serializer().ReadSheetAsync(input, table,
            new SpreadsheetTableReadSettings { SkipWhileTester = _ => { cancellation.Cancel(); return true; } }, cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Serializer().WriteSheetAsync(table, output, cancellationToken: cancellation.Token));
        await Assert.ThrowsAsync<OperationCanceledException>(() => Serializer().WriteAsync(table, output,
            new ExcelSpreadsheetWriteSettings(), cancellation.Token));
        Assert.IsTrue(input.CanRead);
        Assert.IsTrue(output.CanWrite);
        Assert.AreEqual(0L, output.Length);
    }

    private static IExcelSpreadsheetSerializer Serializer() => new ExcelSpreadsheetSerializer();

    private static XElement ReadPart(ZipArchive archive, string path)
    {
        using var stream = archive.GetEntry(path).Open();
        return XElement.Load(stream);
    }

    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        private bool Disposed;

        public override bool CanRead => !Disposed && inner.CanRead;
        public override bool CanWrite => !Disposed && inner.CanWrite;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new InvalidOperationException("Use asynchronous I/O.");
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Use asynchronous I/O.");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Use asynchronous I/O.");
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            => inner.WriteAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
