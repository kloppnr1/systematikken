using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using UglyToad.PdfPig;

namespace Systematikken.Api.Services.SubsidyFiles;

/// <summary>
/// A file from the municipality turned into rows of cells, whatever it came as (Excel, CSV or PDF).
/// Nothing here knows what the columns mean; <see cref="SubsidyFileReader"/> works that out from the headings
/// and the values, so a municipality that moves or renames a column does not break the import.
/// </summary>
public sealed record FileTable(IReadOnlyList<IReadOnlyList<string>> Rows)
{
    public static FileTable Read(string fileName, byte[] bytes)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        if (ext == ".xlsx" || IsZip(bytes)) return Xlsx(bytes);
        if (ext == ".pdf" || IsPdf(bytes)) return Pdf(bytes);
        if (ext == ".xls") throw new SubsidyFileException("Filen er i det gamle Excel-format (.xls). Åbn den i Excel og gem den som .xlsx, så kan den læses.");
        return Csv(bytes);
    }

    private static bool IsZip(byte[] b) => b.Length > 4 && b[0] == 'P' && b[1] == 'K';
    private static bool IsPdf(byte[] b) => b.Length > 4 && Encoding.ASCII.GetString(b, 0, 4) == "%PDF";

    // ---- Excel (.xlsx): read the first sheet straight from the zip, so no Excel library is needed.

    private static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace Pr = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static FileTable Xlsx(byte[] bytes)
    {
        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            XDocument Load(string path) => XDocument.Load(zip.GetEntry(path)!.Open());

            var shared = zip.GetEntry("xl/sharedStrings.xml") is null ? [] :
                Load("xl/sharedStrings.xml").Root!.Elements(S + "si").Select(si => string.Concat(si.Descendants(S + "t").Select(t => t.Value))).ToList();

            var sheetPath = FirstSheetPath(zip, Load);
            var rows = new List<IReadOnlyList<string>>();
            foreach (var row in Load(sheetPath).Descendants(S + "row"))
            {
                var cells = new List<string>();
                foreach (var c in row.Elements(S + "c"))
                {
                    var index = ColumnIndex((string?)c.Attribute("r"), cells.Count);
                    while (cells.Count < index) cells.Add("");
                    var type = (string?)c.Attribute("t");
                    var v = c.Element(S + "v")?.Value ?? "";
                    cells.Add(type switch
                    {
                        "s" => int.TryParse(v, out var i) && i < shared.Count ? shared[i] : "",
                        "inlineStr" => string.Concat(c.Descendants(S + "t").Select(t => t.Value)),
                        "b" => v,
                        "str" => v,
                        _ => Number(v),
                    });
                }
                rows.Add(cells);
            }
            return new FileTable(rows);
        }
        catch (Exception ex) when (ex is not SubsidyFileException)
        {
            throw new SubsidyFileException("Excel-filen kunne ikke åbnes. Er den gemt som .xlsx?");
        }
    }

    private static string FirstSheetPath(ZipArchive zip, Func<string, XDocument> load)
    {
        var first = load("xl/workbook.xml").Root!.Element(S + "sheets")!.Elements(S + "sheet").First();
        var id = (string?)first.Attribute(R + "id");
        var target = load("xl/_rels/workbook.xml.rels").Root!.Elements(Pr + "Relationship")
            .FirstOrDefault(r => (string?)r.Attribute("Id") == id)?.Attribute("Target")?.Value;
        if (target is null) return "xl/worksheets/sheet1.xml";
        return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
    }

    /// <summary>"C7" → 2. Cells without a reference follow the one before.</summary>
    private static int ColumnIndex(string? reference, int next)
    {
        if (string.IsNullOrEmpty(reference)) return next;
        var n = 0;
        foreach (var ch in reference.TakeWhile(char.IsLetter)) n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        return n - 1;
    }

    /// <summary>
    /// Excel stores numbers like 1203161234 as "1203161234" or "1.203161234E9". Write them back plainly, with a decimal
    /// comma and no thousands separator, so 862.475 cannot be mistaken for 862,475 thousand when read as an amount.
    /// </summary>
    private static string Number(string v)
    {
        if (!decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return v;
        return d == decimal.Truncate(d)
            ? decimal.Truncate(d).ToString(CultureInfo.InvariantCulture)
            : Math.Round(d, 6).ToString("0.######", CultureInfo.InvariantCulture).Replace('.', ',');
    }

    // ---- CSV: semicolon, comma or tab, whichever the first lines use most.

    private static FileTable Csv(byte[] bytes)
    {
        var text = DecodeText(bytes);
        if (text.Contains('\0')) throw new SubsidyFileException("Filtypen kendes ikke. Brug Excel (.xlsx), CSV eller PDF.");
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var sample = lines.Take(20).ToList();
        var sep = new[] { ';', '\t', ',' }.OrderByDescending(c => sample.Sum(l => l.Count(x => x == c))).First();
        return new FileTable(lines.Select(l => (IReadOnlyList<string>)SplitCsv(l, sep)).ToList());
    }

    private static string DecodeText(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    private static List<string> SplitCsv(string line, char sep)
    {
        var cells = new List<string>();
        var sb = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else quoted = !quoted; }
            else if (ch == sep && !quoted) { cells.Add(sb.ToString()); sb.Clear(); }
            else sb.Append(ch);
        }
        cells.Add(sb.ToString());
        return cells;
    }

    // ---- PDF: words on the same line, placed under the heading they sit below.

    private sealed record Phrase(string Text, double Left, double Right);

    private static FileTable Pdf(byte[] bytes)
    {
        List<List<Phrase>> lines = [];
        try
        {
            using var doc = PdfDocument.Open(bytes);
            foreach (var page in doc.GetPages())
            {
                var words = page.GetWords().Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
                // Words whose baselines are within a third of a line of each other are on the same line.
                foreach (var line in words.OrderByDescending(w => w.BoundingBox.Bottom).Aggregate(new List<List<UglyToad.PdfPig.Content.Word>>(), (acc, w) =>
                {
                    var last = acc.LastOrDefault();
                    if (last is not null && Math.Abs(last[0].BoundingBox.Bottom - w.BoundingBox.Bottom) < Math.Max(2, w.BoundingBox.Height / 3)) last.Add(w);
                    else acc.Add([w]);
                    return acc;
                }))
                {
                    // Words close together are one phrase ("PÅLIGNET BELØB"); columns are further apart.
                    var phrases = new List<Phrase>();
                    foreach (var w in line.OrderBy(w => w.BoundingBox.Left))
                    {
                        var prev = phrases.LastOrDefault();
                        var gap = prev is null ? double.MaxValue : w.BoundingBox.Left - prev.Right;
                        if (prev is not null && gap < Math.Max(1.5, w.BoundingBox.Height * 0.6))
                            phrases[^1] = prev with { Text = prev.Text + " " + w.Text, Right = w.BoundingBox.Right };
                        else
                            phrases.Add(new Phrase(w.Text, w.BoundingBox.Left, w.BoundingBox.Right));
                    }
                    lines.Add(phrases);
                }
            }
        }
        catch (Exception)
        {
            throw new SubsidyFileException("PDF-filen kunne ikke læses.");
        }
        if (lines.Count == 0 || lines.All(l => l.Count == 0))
            throw new SubsidyFileException("PDF-filen indeholder ingen tekst. Er den scannet? Bed kommunen om filen som Excel eller som en PDF med tekst.");

        // The heading is the first line that names a subsidy column. Every later line is laid out under it.
        var headerIndex = lines.FindIndex(l => l.Any(p => SubsidyColumns.RoleOf(p.Text) is ColumnRole.FreePlace or ColumnRole.SiblingDiscount));
        if (headerIndex < 0) return new FileTable(lines.Select(l => (IReadOnlyList<string>)l.Select(p => p.Text).ToList()).ToList());

        var header = lines[headerIndex];
        var rows = new List<IReadOnlyList<string>> { header.Select(p => p.Text).ToList() };
        foreach (var line in lines.Skip(headerIndex + 1))
        {
            var cells = new string[header.Count + 1]; // the extra cell takes what sits under no heading, like a "*"
            foreach (var p in line)
            {
                var col = ColumnUnder(header, p);
                cells[col] = cells[col] is null ? p.Text : cells[col] + " " + p.Text;
            }
            rows.Add(cells.Select(c => c ?? "").ToList());
        }
        return new FileTable(rows);
    }

    /// <summary>The heading a phrase sits under: the one it overlaps most, else the nearest. Far to the right of all: the extra cell.</summary>
    private static int ColumnUnder(List<Phrase> header, Phrase p)
    {
        var best = -1;
        var bestOverlap = 0.0;
        for (var i = 0; i < header.Count; i++)
        {
            var overlap = Math.Min(header[i].Right, p.Right) - Math.Max(header[i].Left, p.Left);
            if (overlap > bestOverlap) { bestOverlap = overlap; best = i; }
        }
        if (best >= 0) return best;
        if (p.Left > header[^1].Right + 20 && p.Text.Length <= 2) return header.Count;
        var nearest = 0;
        var distance = double.MaxValue;
        for (var i = 0; i < header.Count; i++)
        {
            var d = p.Right < header[i].Left ? header[i].Left - p.Right : p.Left - header[i].Right;
            if (d < distance) { distance = d; nearest = i; }
        }
        return nearest;
    }
}

/// <summary>A file the import cannot use. The message is for the manager, in Danish.</summary>
public sealed class SubsidyFileException(string message) : Exception(message);
