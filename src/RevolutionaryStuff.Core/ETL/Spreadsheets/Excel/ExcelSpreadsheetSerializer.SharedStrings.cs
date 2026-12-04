using System.IO;
using System.Threading;
using System.Xml.Linq;
using XmlNames = RevolutionaryStuff.Core.ETL.Spreadsheets.SpreadsheetOpenXml;

namespace RevolutionaryStuff.Core.ETL;

internal sealed partial class ExcelSpreadsheetSerializer
{
    private static string[] ReadSharedStrings(XElement root, XNamespace ns, CancellationToken cancellationToken = default)
    {
        if (root.Name != ns + XmlNames.TextElements.SharedStringTable)
            throw new InvalidDataException("The shared string table has an invalid root element.");

        return root.Elements(ns + XmlNames.TextElements.SharedStringItem).Select(item =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ReadText(item, ns);
        }).ToArray();
    }

    private static XElement CreateTextElement(string text)
        => new(SpreadsheetNamespace + XmlNames.TextElements.Text, new XAttribute(XNamespace.Xml + "space", "preserve"), EncodeText(text));

    internal sealed class SharedStringTable
    {
        private readonly List<string> Values = [];
        private readonly Dictionary<string, int> IndexByValue = [with(StringComparer.Ordinal)];

        internal int Count => Values.Count;

        internal static SharedStringTable Load(Stream source)
        {
            using var reader = CreateReader(source);
            var table = new SharedStringTable();
            foreach (var value in ReadSharedStrings(XElement.Load(reader, LoadOptions.PreserveWhitespace), SpreadsheetNamespace))
            {
                // Existing worksheet cells address entries by position, even when two entries have equal text.
                table.IndexByValue.TryAdd(value, table.Values.Count);
                table.Values.Add(value);
            }
            return table;
        }

        internal int GetOrAdd(string value)
        {
            if (IndexByValue.TryGetValue(value, out var index))
                return index;

            index = Values.Count;
            IndexByValue.Add(value, index);
            Values.Add(value);
            return index;
        }

        internal async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
        {
            var writer = CreateWriter(destination);
            await using (writer.ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await writer.WriteStartDocumentAsync().ConfigureAwait(false);
                await writer.WriteStartElementAsync(null, XmlNames.TextElements.SharedStringTable, XmlNames.Namespaces.Spreadsheet).ConfigureAwait(false);
                foreach (var value in Values)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = new XElement(SpreadsheetNamespace + XmlNames.TextElements.SharedStringItem, CreateTextElement(value));
                    await item.WriteToAsync(writer, cancellationToken).ConfigureAwait(false);
                }
                await writer.WriteEndDocumentAsync().ConfigureAwait(false);
            }
        }
    }
}
