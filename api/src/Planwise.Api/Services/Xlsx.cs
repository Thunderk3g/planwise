using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Planwise.Services;

/// <summary>
/// A one-sheet Excel (.xlsx) file, written without a spreadsheet library (port of
/// app/services/xlsx.py).
///
/// Planwise needs only a table of text and numbers, so this writes the few XML parts Excel
/// needs. Text goes in as inline strings, never formulas, so a cell that starts with "="
/// stays text.
/// </summary>
public static partial class Xlsx
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>Characters XML 1.0 does not allow (Excel refuses the file if one gets in).</summary>
    [GeneratedRegex("[\\x00-\\x08\\x0b\\x0c\\x0e-\\x1f\\uFFFE\\uFFFF]")]
    private static partial Regex Illegal();

    [GeneratedRegex(@"[\[\]:*?/\\]")]
    private static partial Regex SheetNameChars();

    private const int MaxCell = 32_767; // Excel's limit on one cell's text

    private const string ContentTypes = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
        <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
        <Default Extension="xml" ContentType="application/xml"/>
        <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
        <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
        <Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
        </Types>
        """;

    private const string RootRels = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
        <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
        </Relationships>
        """;

    private const string WorkbookRels = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
        <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
        <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
        </Relationships>
        """;

    // Style 0 is plain; style 1 is bold, for the heading row.
    private const string Styles = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
        <fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts>
        <fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills>
        <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
        <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
        <cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs>
        <cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
        </styleSheet>
        """;

    private static string Column(int index)
    {
        var name = "";
        index += 1;
        while (index > 0)
        {
            var rest = (index - 1) % 26;
            index = (index - 1) / 26;
            name = (char)('A' + rest) + name;
        }
        return name;
    }

    /// <summary>&amp;, &lt; and &gt; escaped, as xml.sax.saxutils.escape does.</summary>
    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>The cell's text, as Python's str() gives it.</summary>
    private static string Str(object? value) => value switch
    {
        null => "",
        string s => s,
        bool b => b ? "True" : "False",
        double d => PythonFloat(d),
        float f => PythonFloat(f),
        decimal m => m.ToString(CultureInfo.InvariantCulture),
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    /// <summary>repr(float): whole numbers keep ".0".</summary>
    private static string PythonFloat(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        return text.Contains('.') || text.Contains('E') || text.Contains("NaN") || text.Contains("Infinity") ? text : text + ".0";
    }

    /// <summary>What Python writes as a number: int and float. A decimal goes in as text, as there.</summary>
    private static bool IsNumber(object value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double;

    private static string Cell(string reference, object? value, int style)
    {
        if (value is null || value is "") return "";
        if (value is bool flag) value = flag ? "Yes" : "No";
        if (IsNumber(value)) return $"<c r=\"{reference}\" s=\"{style}\"><v>{Str(value)}</v></c>";
        var text = Illegal().Replace(Str(value), "");
        if (text.Length > MaxCell) text = text[..MaxCell];
        return $"<c r=\"{reference}\" s=\"{style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Escape(text)}</t></is></c>";
    }

    /// <summary>Python's len(str(value or "")): code points, with falsy values (0, false) as empty.</summary>
    private static int Width(object? value)
    {
        if (value is null or false) return 0;
        if ((IsNumber(value) || value is decimal) && Convert.ToDouble(value, CultureInfo.InvariantCulture) == 0) return 0;
        var text = Str(value);
        return text.Length - text.Count(char.IsLowSurrogate);
    }

    /// <summary>An .xlsx file with one sheet: a bold heading row, then the rows.</summary>
    public static byte[] Workbook(string sheet, IReadOnlyList<string> header, IEnumerable<IReadOnlyList<object?>> rows)
    {
        var widths = header.Select(h => h.Length - h.Count(char.IsLowSurrogate)).ToArray();
        var table = new List<IReadOnlyList<object?>> { header.Cast<object?>().ToList() };
        table.AddRange(rows);
        foreach (var row in table)
            for (var i = 0; i < Math.Min(row.Count, widths.Length); i++)
                widths[i] = Math.Max(widths[i], Width(row[i]));
        var cols = new StringBuilder();
        for (var i = 0; i < widths.Length; i++)
            cols.Append(CultureInfo.InvariantCulture, $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{Math.Min(widths[i], 80) + 2}\" customWidth=\"1\"/>");
        var lines = new StringBuilder();
        for (var n = 0; n < table.Count; n++)
        {
            var style = n == 0 ? 1 : 0;
            lines.Append(CultureInfo.InvariantCulture, $"<row r=\"{n + 1}\">");
            for (var i = 0; i < table[n].Count; i++) lines.Append(Cell($"{Column(i)}{n + 1}", table[n][i], style));
            lines.Append("</row>");
        }
        var sheetXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\">" +
            "<sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" " +
            "activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews>" +
            $"<cols>{cols}</cols><sheetData>{lines}</sheetData></worksheet>";
        var name = Illegal().Replace(SheetNameChars().Replace(sheet, " "), "");
        if (name.Length > 31) name = name[..31];
        if (name.Length == 0) name = "Sheet1";
        var workbookXml =
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
            "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
            "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
            $"<sheets><sheet name=\"{Escape(name)}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>";

        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Write(string path, string content)
            {
                var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
                using var stream = entry.Open();
                stream.Write(new UTF8Encoding(false).GetBytes(content));
            }
            Write("[Content_Types].xml", ContentTypes);
            Write("_rels/.rels", RootRels);
            Write("xl/workbook.xml", workbookXml);
            Write("xl/_rels/workbook.xml.rels", WorkbookRels);
            Write("xl/styles.xml", Styles);
            Write("xl/worksheets/sheet1.xml", sheetXml);
        }
        return buffer.ToArray();
    }
}
