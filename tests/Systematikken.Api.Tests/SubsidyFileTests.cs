using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Security;
using System.Text;
using System.Text.Json;
using Systematikken.Api.Data;
using Systematikken.Api.Services.SubsidyFiles;
using Systematikken.Billing;

namespace Systematikken.Api.Tests;

/// <summary>
/// The municipality's subsidy list. The files here are made up in the layouts of real ones (Viborg's Excel sheet and
/// Faaborg-Midtfyn's PDF from the old system), then changed the ways municipalities change them: columns moved and
/// renamed, headings further down, other number formats, other file types. All must read the same.
/// </summary>
public class SubsidyFileTests : IDisposable
{
    private readonly ApiFactory _f = new();
    public void Dispose() => _f.Dispose();

    // Made-up CPR numbers. 7th digit 4 with year 16 means 2016.
    private const string Alma = "1203164012", Noah = "0105154013", Ida = "2909174014", Twin1 = "0302164015", Twin2 = "0302164016";

    // ---- Reading

    [Fact]
    public void ViborgLayout()
    {
        var file = Xlsx(
            ["Navn", "Personnummer", "Friplads", "Søskende", "Behandl. f."],
            ["Alma Holm", Num(Alma), Num(1000.55m), Num(1165.5m), Num(0)],
            ["Noah Berg", Num("105154013"), Num(862.475m), Num(0), Num(0)], // Excel dropped the leading zero; three decimals
            ["", "", "", "", ""],
            ["", Num(15520.97m), "", Num(1165.5m), Num(0)],                 // a totals row
            ["Underskrevet af", "Oktober", "", "", ""]);                    // a footer
        var kids = SubsidyFileReader.Read("tilskud.xlsx", file);

        Assert.Equal(2, kids.Count);
        Assert.Equal(new DateOnly(2016, 3, 12), kids[0].BirthDate);
        Assert.Equal("Alma Holm", kids[0].Name);
        Assert.Equal((1000.55m, 1165.5m), (kids[0].FreePlace, kids[0].SiblingDiscount));
        Assert.Equal(new DateOnly(2015, 5, 1), kids[1].BirthDate);
        Assert.Equal(862.475m, kids[1].FreePlace);
    }

    [Fact]
    public void MovedAndRenamedColumnsReadTheSame()
    {
        var file = Xlsx(
            ["Tilskudsliste for Børnehuset", "", "", "", ""],
            ["Udskrevet 9. november", "", "", "", ""],
            ["", "", "", "", ""],
            ["Søsk. tilskud", "Øko. friplads (kr.)", "Barnets navn", "Forældrebetaling i alt", "CPR-nr."],
            [Num(1165.5m), Num(1000.55m), "Alma Holm", Num(9999m), "120316-4012"]);
        var kid = Assert.Single(SubsidyFileReader.Read("ny.xlsx", file));

        Assert.Equal((1000.55m, 1165.5m), (kid.FreePlace, kid.SiblingDiscount));
        Assert.Equal(new DateOnly(2016, 3, 12), kid.BirthDate);
        Assert.Equal("Alma Holm", kid.Name);
    }

    [Fact]
    public void CsvWithBirthDatesAndDanishAmounts()
    {
        var csv = "Fornavn;Efternavn;Fødselsdato;Friplads;Søskenderabat\n" +
                  "Alma;Holm;12-03-2016;1.000,55;\"1.165,50\"\n" +
                  "Noah;Berg;01.05.2015;-;0,00\n";
        var kids = SubsidyFileReader.Read("liste.csv", Encoding.Latin1.GetBytes(csv));

        Assert.Equal(2, kids.Count);
        Assert.Equal(("Alma Holm", new DateOnly(2016, 3, 12)), (kids[0].Name, kids[0].BirthDate));
        Assert.Equal((1000.55m, 1165.50m), (kids[0].FreePlace, kids[0].SiblingDiscount));
        Assert.Equal((0m, 0m), (kids[1].FreePlace, kids[1].SiblingDiscount));
    }

    [Fact]
    public void FaaborgPdfWithParentCprMinusAmountsAndCorrections()
    {
        // Parent first, child second, as in the real file. Minus means a subsidy. "*" lines correct earlier months.
        var pdf = Pdf(
            ["JOURNALNR.", "INST.BRUGER.", "INSTITUTION", "TAKST", "FRIPL.TILSK", "SØSK.TILSK", "PÅLIGNET BELØB"],
            ["150380-1234", "120316-4012", "LILLELY", "2.531,00", "-1.265,50", "0,00", "1.265,50"],
            ["150380-1234", "120316-4012", "LILLELY", "545,00", "-517,75", "0,00", "27,25"],          // a second fee, same child
            ["150380-1234", "120316-4012", "LILLELY", "0,00", "312,66", "-156,33", "156,33", "*"],    // correction: parents pay 156,33 more
            ["011082-2345", "010515-4013", "LILLELY", "1.737,00", "0,00", "-868,50", "868,50"]);
        var kids = SubsidyFileReader.Read("faaborg.pdf", pdf);

        Assert.Equal(2, kids.Count);
        Assert.Equal(new DateOnly(2016, 3, 12), kids[0].BirthDate); // the child, not the parent born in 1980
        Assert.Equal(1783.25m, kids[0].FreePlace);
        Assert.Equal(0m, kids[0].SiblingDiscount);
        Assert.Equal(156.33m, kids[0].Correction);
        Assert.Equal((0m, 868.50m), (kids[1].FreePlace, kids[1].SiblingDiscount));
    }

    [Fact]
    public void PdfWithColumnsInAnotherOrder()
    {
        var pdf = Pdf(
            ["BARN", "SØSKENDE", "FRIPLADS", "BETALER"],
            ["120316-4012", "-100,00", "-1.000,55", "150380-1234"]);
        var kid = Assert.Single(SubsidyFileReader.Read("ny.pdf", pdf));
        Assert.Equal((1000.55m, 100m), (kid.FreePlace, kid.SiblingDiscount));
        Assert.Equal(new DateOnly(2016, 3, 12), kid.BirthDate);
    }

    [Fact]
    public void AFileWithoutSubsidyColumnsSaysWhatItFound()
    {
        var file = Xlsx(["Navn", "Personnummer", "Beløb"], ["Alma Holm", Alma, "100"]);
        var ex = Assert.Throws<SubsidyFileException>(() => SubsidyFileReader.Read("x.xlsx", file));
        Assert.Contains("Navn, Personnummer, Beløb", ex.Message);
        Assert.DoesNotContain(Alma, ex.Message);
    }

    [Fact]
    public void OldExcelFormatIsExplained()
    {
        var ex = Assert.Throws<SubsidyFileException>(() => SubsidyFileReader.Read("x.xls", [0xD0, 0xCF, 0x11, 0xE0, 0, 0]));
        Assert.Contains(".xlsx", ex.Message);
    }

    [Theory]
    [InlineData("1.234,50", 1234.50)]
    [InlineData("-868,50", -868.50)]
    [InlineData("868,50-", -868.50)]
    [InlineData("1234.5", 1234.5)]
    [InlineData("1,234.50", 1234.50)]
    [InlineData("1.737", 1737)]
    [InlineData("1 234,50 kr.", 1234.50)]
    [InlineData("", 0)]
    public void Amounts(string text, double expected) => Assert.Equal((decimal)expected, SubsidyFileReader.ToAmount(text));

    [Theory]
    [InlineData("1203164012", "2016-03-12")]
    [InlineData("120316-4012", "2016-03-12")]
    [InlineData("1503801234", "1980-03-15")]
    [InlineData("0101995012", "1899-01-01")]
    [InlineData("3102164012", null)] // 31 February
    public void BirthDateFromCpr(string cpr, string? expected) =>
        Assert.Equal(expected is null ? null : DateOnly.Parse(expected, CultureInfo.InvariantCulture), SubsidyFileReader.CprBirthDate(SubsidyFileReader.ToCpr(cpr) ?? cpr));

    // ---- Matching

    private static readonly BillingMonth Month = BillingMonth.Of(new DateOnly(2026, 12, 1));
    private static Child Kid(string first, string last, DateOnly born, DateOnly? end = null) =>
        new() { FirstName = first, LastName = last, DateOfBirth = born, StartDate = new DateOnly(2025, 1, 1), EndDate = end };

    [Fact]
    public void TwinsAreToldApartByName()
    {
        var born = new DateOnly(2016, 2, 3);
        List<Child> kids = [Kid("Ella", "Lund", born), Kid("Emil", "Lund", born)];
        var (found, _) = SubsidyImportService.Match(new FileChild(2, Twin2, born, "Emil Lund", 0, 500, 0), kids, Month);
        Assert.Equal("Emil", Assert.Single(found).FirstName);
    }

    [Fact]
    public void TwinsWithoutNamesAreLeftToTheManager()
    {
        var born = new DateOnly(2016, 2, 3);
        List<Child> kids = [Kid("Ella", "Lund", born), Kid("Emil", "Lund", born)];
        var (found, note) = SubsidyImportService.Match(new FileChild(2, Twin1, born, null, 0, 500, 0), kids, Month);
        Assert.Equal(2, found.Count);
        Assert.NotNull(note);
    }

    [Fact]
    public void ASharedBirthdayPrefersTheChildWhoAttends()
    {
        var born = new DateOnly(2016, 2, 3);
        List<Child> kids = [Kid("Ella", "Lund", born), Kid("Karl", "Ravn", born, end: new DateOnly(2025, 6, 30))];
        var (found, _) = SubsidyImportService.Match(new FileChild(2, Twin1, born, null, 0, 500, 0), kids, Month);
        Assert.Equal("Ella", Assert.Single(found).FirstName);
    }

    [Fact]
    public void AWrongBirthDateStillMatchesOnTheFullName()
    {
        List<Child> kids = [Kid("Alma", "Holm", new DateOnly(2016, 3, 13))];
        var (found, note) = SubsidyImportService.Match(new FileChild(2, Alma, new DateOnly(2016, 3, 12), "Alma Holm", 100, 0, 0), kids, Month);
        Assert.Single(found);
        Assert.Contains("Fødselsdatoen", note);
    }

    // ---- The whole way through the API

    [Fact]
    public async Task PreviewThenSaveSetsNextMonthsSubsidy()
    {
        var c = await _f.SignedIn("leder@a.dk", "Huset A");
        var settings = JsonSerializer.Deserialize<Dictionary<string, object?>>((await c.Get("/api/settings")).GetProperty("settings").GetRawText())!;
        settings["nurseryPrice"] = 4233.50m;
        settings["kindergartenPrice"] = 1233.25m;
        settings["cvr"] = "12345678";
        settings["pbsNumber"] = "87654321";
        settings["monthWithoutCharge"] = null;
        await c.Put("/api/settings", settings);
        var alma = (await c.Post("/api/children", new
        {
            firstName = "Alma", lastName = "Holm", dateOfBirth = "2016-03-12", startDate = DateTime.Today.AddYears(-1).ToString("yyyy-MM-01"), isPartTime = false,
            payer = new { name = "Mette Holm", address = "Vej 2", postCode = "8000", city = "Aarhus" },
        })).GetProperty("id").GetString()!;

        var pdf = Pdf(
            ["JOURNALNR.", "INST.BRUGER.", "TAKST", "FRIPL.TILSK", "SØSK.TILSK"],
            ["150380-1234", "120316-4012", "4.233,50", "-1.000,00", "-200,00"],
            ["150380-1234", "120316-4012", "0,00", "100,00", "0,00", "*"],
            ["011082-2345", "010515-4013", "1.737,00", "0,00", "-868,50"]);
        using var form = new MultipartFormDataContent { { new ByteArrayContent(pdf), "file", "tilskud.pdf" } };
        var response = await c.PostAsync("/api/billing/subsidy-file", form);
        var raw = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain("4012", raw); // no CPR numbers go back to the browser
        Assert.DoesNotContain("150380", raw);

        var preview = JsonDocument.Parse(raw).RootElement;
        var lines = preview.GetProperty("lines").EnumerateArray().ToList();
        var line = lines.Single(l => l.GetProperty("status").GetString() == "match");
        Assert.Equal(alma, line.GetProperty("childId").GetString());
        Assert.Equal(1000m, line.GetProperty("freePlace").GetDecimal());
        Assert.Equal(100m, line.GetProperty("correction").GetDecimal()); // 100 of an earlier subsidy taken back: the parents pay it
        Assert.True(line.GetProperty("selected").GetBoolean());
        Assert.Equal("unknown", lines.Single(l => l.GetProperty("status").GetString() != "match").GetProperty("status").GetString());

        // Saving twice replaces; it does not add.
        for (var i = 0; i < 2; i++)
            await c.Post("/api/billing/subsidy-file/apply", new { lines = new[] { new { childId = alma, freePlace = 1000m, siblingDiscount = 200m, correction = 100m } } });

        var draft = await c.Get("/api/billing");
        var charge = draft.GetProperty("charges").EnumerateArray().Single();
        var texts = charge.GetProperty("lines").EnumerateArray().Select(l => (l.GetProperty("text").GetString(), l.GetProperty("amount").GetDecimal())).ToList();
        Assert.Contains(("Friplads", -1000m), texts);
        Assert.Contains(("Søskenderabat", -200m), texts);
        Assert.Single(texts, t => t.Item1 == SubsidyImportService.CorrectionText);
    }

    [Fact]
    public async Task AnUnreadableFileGivesAFieldError()
    {
        var c = await _f.SignedIn("leder@b.dk", "Huset B");
        using var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("Navn;Beløb\nAlma;100\n")), "file", "x.csv" } };
        var r = await c.PostAsync("/api/billing/subsidy-file", form);
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        var errors = (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("errors");
        Assert.Contains("friplads", errors.GetProperty("file")[0].GetString());
    }

    // ---- Making test files

    private static string Num(decimal d) => "#" + d.ToString(CultureInfo.InvariantCulture);
    private static string Num(string digits) => "#" + digits;

    /// <summary>A one-sheet .xlsx. Cells starting with "#" are numbers, the rest text.</summary>
    private static byte[] Xlsx(params string[][] rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Add(string path, string xml)
            {
                using var w = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                w.Write(xml);
            }
            const string ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Add("[Content_Types].xml", "<?xml version=\"1.0\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
            Add("xl/workbook.xml", $"<workbook xmlns=\"{ns}\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Ark1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            Add("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Target=\"worksheets/ark.xml\"/></Relationships>");
            var sb = new StringBuilder($"<worksheet xmlns=\"{ns}\"><sheetData>");
            for (var r = 0; r < rows.Length; r++)
            {
                sb.Append($"<row r=\"{r + 1}\">");
                for (var c = 0; c < rows[r].Length; c++)
                {
                    var v = rows[r][c];
                    if (v.Length == 0) continue;
                    var cell = $"{(char)('A' + c)}{r + 1}";
                    sb.Append(v.StartsWith('#') ? $"<c r=\"{cell}\"><v>{v[1..]}</v></c>" : $"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape(v)}</t></is></c>");
                }
                sb.Append("</row>");
            }
            Add("xl/worksheets/ark.xml", sb.Append("</sheetData></worksheet>").ToString());
        }
        return ms.ToArray();
    }

    /// <summary>A one-page PDF laid out like a printed list: headings left-aligned, amounts right-aligned under them.</summary>
    private static byte[] Pdf(string[] header, params string[][] rows)
    {
        var x = new double[header.Length];
        var w = new double[header.Length];
        double at = 20;
        for (var i = 0; i < header.Length; i++) { x[i] = at; w[i] = Math.Max(header[i].Length, 11) * 5.2; at += w[i] + 18; }
        var content = new StringBuilder();
        void Text(double tx, double ty, string s) =>
            content.Append(CultureInfo.InvariantCulture, $"BT /F1 8 Tf {tx:0.##} {ty:0.##} Td ({s.Replace("(", "\\(").Replace(")", "\\)")}) Tj ET\n");

        Text(20, 800, "Faaborg-Midtfyn Kommune   OPKRÆVNINGSLISTE   DECEMBER");
        for (var i = 0; i < header.Length; i++) Text(x[i], 770, header[i]);
        for (var r = 0; r < rows.Length; r++)
        {
            var y = 755 - r * 12;
            for (var i = 0; i < rows[r].Length; i++)
            {
                var s = rows[r][i];
                if (i >= header.Length) { Text(at + 10, y, s); continue; } // the "*" after the last column
                var isAmount = s.Any(char.IsDigit) && (s.Contains(',') || s.EndsWith('-'));
                Text(isAmount ? x[i] + w[i] - s.Length * 4.4 : x[i], y, s);
            }
        }
        var enc = Encoding.Latin1;
        var stream = enc.GetBytes(content.ToString());
        var objects = new List<byte[]>
        {
            enc.GetBytes("<< /Type /Catalog /Pages 2 0 R >>"),
            enc.GetBytes("<< /Type /Pages /Kids [3 0 R] /Count 1 >>"),
            enc.GetBytes("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>"),
            enc.GetBytes($"<< /Length {stream.Length} >>\nstream\n").Concat(stream).Concat(enc.GetBytes("\nendstream")).ToArray(),
            enc.GetBytes("<< /Type /Font /Subtype /Type1 /BaseFont /Courier /Encoding /WinAnsiEncoding >>"),
        };
        using var ms = new MemoryStream();
        void Write(string s) => ms.Write(enc.GetBytes(s));
        Write("%PDF-1.4\n");
        var offsets = new List<long>();
        for (var i = 0; i < objects.Count; i++) { offsets.Add(ms.Position); Write($"{i + 1} 0 obj\n"); ms.Write(objects[i]); Write("\nendobj\n"); }
        var xref = ms.Position;
        Write($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }
}
