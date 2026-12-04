using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RevolutionaryStuff.Core.ETL;
using RevolutionaryStuff.Core.ETL.Spreadsheets.Excel;

namespace RevolutionaryStuff.Core.Tests;

[TestClass]
public class SpreadsheetHelperTests
{
    [TestMethod]
    [DataRow(0, 0, "A1")]
    [DataRow(25, 4, "Z5")]
    [DataRow(26, 4, "AA5")]
    [DataRow(16383, 1048575, "XFD1048576")]
    public void CellReferencesRoundTripAcrossColumnBoundaries(int column, int row, string expected)
    {
        Assert.AreEqual(expected, SpreadsheetHelpers.CreateCellReference(column, row));
        Assert.AreEqual((column, row + 1), ExcelCellReference.Parse(expected));
    }

    [TestMethod]
    public void CreateCellReferenceFormatsBothRangeEndpoints()
    {
        Assert.AreEqual("Z5:AA8", SpreadsheetHelpers.CreateCellReference(25, 4, 26, 7));
    }

    [TestMethod]
    public async Task ToSpreadsheetOverloadsUseTheCanonicalWriterWithoutATemplate()
    {
        using var data = CreateDataSet();
        using var expected = new MemoryStream();
        IExcelSpreadsheetSerializer serializer = new ExcelSpreadsheetSerializer();
        await serializer.WriteWorkbookAsync(data, expected);

        using var output = new MemoryStream();
        data.ToSpreadSheet(output);
        output.Position = 0;
        expected.Position = 0;
        using var expectedArchive = new ZipArchive(expected, ZipArchiveMode.Read);
        using var streamArchive = new ZipArchive(output, ZipArchiveMode.Read);
        AssertSameWorkbookParts(expectedArchive, streamArchive);

        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.xlsx");
        try
        {
            data.ToSpreadSheet(path);
            using var fileArchive = ZipFile.OpenRead(path);
            AssertSameWorkbookParts(expectedArchive, fileArchive);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ToSpreadsheetPreservesTheExplicitTemplatePath()
    {
        using var data = CreateDataSet();
        using var template = typeof(SpreadsheetHelpers).Assembly.GetEmbeddedResourceAsStream("Template.xlsx");
        using var output = new MemoryStream();
        data.ToSpreadSheet(output, template);
        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.IsNotNull(archive.GetEntry("xl/styles.xml"));
        using var sharedStrings = archive.GetEntry("xl/sharedStrings.xml").Open();
        using var reader = new StreamReader(sharedStrings);
        StringAssert.Contains(reader.ReadToEnd(), "test value");
    }

    private static DataSet CreateDataSet()
    {
        var data = new DataSet();
        var table = data.Tables.Add("Example");
        table.Columns.Add("Text");
        table.Rows.Add("test value");
        return data;
    }

    private static void AssertSameWorkbookParts(ZipArchive expected, ZipArchive actual)
    {
        CollectionAssert.AreEquivalent(expected.Entries.Select(entry => entry.FullName).ToArray(),
            actual.Entries.Select(entry => entry.FullName).ToArray());
        foreach (var entry in expected.Entries)
        {
            using var expectedPart = new StreamReader(entry.Open());
            using var actualPart = new StreamReader(actual.GetEntry(entry.FullName).Open());
            Assert.AreEqual(expectedPart.ReadToEnd(), actualPart.ReadToEnd(), entry.FullName);
        }
    }

    [TestMethod]
    public async Task EmptySharedStringTableRoundTrips()
    {
        using var st = new MemoryStream();
        await new ExcelSpreadsheetSerializer.SharedStringTable().WriteAsync(st);
        st.Position = 0;
        var table = ExcelSpreadsheetSerializer.SharedStringTable.Load(st);
        Assert.AreEqual(0, table.Count);
    }

    [TestMethod]
    public async Task SharedStringTableRoundTripsIndexes()
    {
        using var st = new MemoryStream();
        var table = new ExcelSpreadsheetSerializer.SharedStringTable();
        var textValues = new List<string> { "", "  ", " leading ", "_x0041_", "line\r\n\u0001" };
        textValues.AddRange(Enumerable.Range(0, 10000).Select(index => index.ToString()));
        for (var index = 0; index < textValues.Count; ++index)
        {
            Assert.AreEqual(index, table.GetOrAdd(textValues[index]));
            Assert.AreEqual(index, table.GetOrAdd(textValues[index]));
        }
        await table.WriteAsync(st);
        st.Position = 0;
        var loaded = ExcelSpreadsheetSerializer.SharedStringTable.Load(st);
        Assert.AreEqual(textValues.Count, loaded.Count);
        for (var index = 0; index < textValues.Count; ++index)
            Assert.AreEqual(index, loaded.GetOrAdd(textValues[index]));
    }
}
