using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using SkiaSharp;

namespace Pomodoro;

public static class Export
{
    static string Csv(string s)
    {
        if (s.TrimStart().StartsWithAny("=+-@") || s.StartsWith('\t') || s.StartsWith('\r'))
            s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
    static bool StartsWithAny(this string text, string chars) => text.Length > 0 && chars.Contains(text[0]);

    public static Task<string> Write(string folder, string name, string format, List<string[]> rows) => Task.Run(() =>
    {
        if (!Directory.Exists(folder)) throw new IOException("Choose an available export folder in Settings.");
        string ext = format == "Excel" ? "xlsx" : format.ToLowerInvariant();
        string file = Path.Combine(folder, $"{name}-{DateTime.Now:yyyyMMdd-HHmmss-fffffff}.{ext}");
        string temp = file + ".tmp";
        try
        {
            switch (format)
            {
                case "CSV": File.WriteAllLines(temp, rows.Select(r => string.Join(",", r.Select(Csv))), Encoding.UTF8); break;
                case "TXT": File.WriteAllLines(temp, rows.Select(r => string.Join("  |  ", r))); break;
                case "JSON": File.WriteAllText(temp, JsonSerializer.Serialize(rows.Skip(1).Select(r => rows[0].Zip(r).ToDictionary(x => x.First, x => x.Second)))); break;
                case "Excel": Excel(temp, rows); break;
                case "PDF": Pdf(temp, rows); break;
                default: throw new InvalidDataException("Invalid export format.");
            }
            File.Move(temp, file);
            return file;
        }
        finally { File.Delete(temp); }
    });

    static void Excel(string path, List<string[]> rows)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        void Entry(string name, string text)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(text);
        }
        const string sheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string relationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        Entry("[Content_Types].xml", """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
            <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
            <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
            <Override PartName="/xl/sheet.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);
        Entry("_rels/.rels", $"""<Relationships xmlns="{relationships}"><Relationship Id="r1" Type="{rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Entry("xl/workbook.xml", $"""<workbook xmlns="{sheet}" xmlns:r="{rel}"><sheets><sheet name="Study" sheetId="1" r:id="r1"/></sheets></workbook>""");
        Entry("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="{relationships}"><Relationship Id="r1" Type="{rel}/worksheet" Target="sheet.xml"/></Relationships>""");
        using var xml = XmlWriter.Create(archive.CreateEntry("xl/sheet.xml").Open(), new XmlWriterSettings { CloseOutput = true });
        xml.WriteStartElement("worksheet", sheet);
        xml.WriteStartElement("sheetData", sheet);
        foreach (var row in rows)
        {
            xml.WriteStartElement("row", sheet);
            foreach (var value in row)
            {
                xml.WriteStartElement("c", sheet);
                xml.WriteAttributeString("t", "inlineStr");
                xml.WriteStartElement("is", sheet);
                xml.WriteElementString("t", sheet, value);
                xml.WriteEndElement();
                xml.WriteEndElement();
            }
            xml.WriteEndElement();
        }
        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    static void Pdf(string path, List<string[]> rows)
    {
        using var doc = SKDocument.CreatePdf(path);
        using var paint = new SKPaint { Color = SKColors.DarkSlateGray, IsAntialias = true, TextSize = 11 };
        var page = doc.BeginPage(595, 842);
        int y = 40;
        foreach (var row in rows)
        {
            var line = string.Join("   ·   ", row);
            while (line.Length > 0)
            {
                if (y > 800) { doc.EndPage(); page = doc.BeginPage(595, 842); y = 40; }
                int length = Math.Max(1, (int)paint.BreakText(line, 520));
                page.DrawText(line[..length], 36, y, paint);
                line = line[length..];
                y += 17;
            }
        }
        doc.EndPage();
        doc.Close();
    }
}
