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
    public async Task ToSpreadsheetOverloadsUseTheCanonicalWriterWithoutATemplate()
    {
        using var data = CreateDataSet();
        using var expected = new MemoryStream();
        IExcelSpreadsheetSerializer serializer = new ExcelSpreadsheetSerializer();
        await serializer.WriteAsync(data, expected);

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
    public void SaveSharedStringsEmptyCreate()
    {
        using var st = new MemoryStream();
        SpreadsheetHelpers.SaveSharedStrings(st);
        st.Position = 0;
        var d = SpreadsheetHelpers.LoadSharedStrings(st);
        Assert.HasCount(0, d);
    }

    [TestMethod]
    public void SaveSharedStringsManyCreate()
    {
        using var st = new MemoryStream();
        var sharedStrings = new Dictionary<string, int>();
        sharedStrings.FindOrCreateSharedString("Jason");
        sharedStrings.FindOrCreateSharedString("Bryce");
        sharedStrings.FindOrCreateSharedString("Thomas");
        for (var z = 0; z < 10000; ++z)
        {
            var num = Stuff.RandomWithRandomSeed.Next(1000000);
            var indexA = sharedStrings.FindOrCreateSharedString($"{z}");
            var indexB = sharedStrings.FindOrCreateSharedString($"{z}");
            Assert.AreEqual(indexA, indexB);
            sharedStrings.FindOrCreateSharedString($"{num}");
        }
        SpreadsheetHelpers.SaveSharedStrings(st, sharedStrings);
        st.Position = 0;
        var d = SpreadsheetHelpers.LoadSharedStrings(st);
        Assert.HasCount(sharedStrings.Count, d);
        foreach (var kvp in sharedStrings)
        {
            Assert.AreEqual(kvp.Value, d.FindOrCreateSharedString(kvp.Key));
        }
    }
}
