using System.Globalization;
using System.Text.RegularExpressions;

namespace Systematikken.Api.Services.SubsidyFiles;

/// <summary>One child's subsidy as the file gives it. Amounts are positive when they lower what the parents pay.</summary>
/// <param name="Line">The first line in the file this came from, so the manager can find it.</param>
/// <param name="Cpr">Only kept while the file is read, to find the birth date. Never stored or sent to the browser.</param>
/// <param name="Correction">
/// What earlier months' corrections add to the parents' next charge: positive means the parents pay more.
/// Municipalities send these as extra lines without a price, often marked with "*".
/// </param>
public sealed record FileChild(int Line, string? Cpr, DateOnly? BirthDate, string? Name, decimal FreePlace, decimal SiblingDiscount, decimal Correction);

/// <summary>
/// Reads any municipality's subsidy list without knowing its layout in advance:
/// <list type="number">
/// <item>finds the heading row (the first row naming a free-place or sibling column, see <see cref="SubsidyColumns"/>),</item>
/// <item>finds the CPR column from its values (if there are two, the child's is the one with the youngest people),</item>
/// <item>reads the amounts in Danish or English number format, with either sign,</item>
/// <item>adds up a child's lines, and keeps corrections for earlier months apart.</item>
/// </list>
/// A new layout usually needs nothing; a new heading word goes in <see cref="SubsidyColumns"/>.
/// </summary>
public static class SubsidyFileReader
{
    public static IReadOnlyList<FileChild> Read(string fileName, byte[] bytes) => Read(FileTable.Read(fileName, bytes));

    public static IReadOnlyList<FileChild> Read(FileTable table)
    {
        var rows = table.Rows;
        var headerIndex = -1;
        for (var i = 0; i < Math.Min(rows.Count, 60) && headerIndex < 0; i++)
            if (rows[i].Any(c => SubsidyColumns.RoleOf(c) is ColumnRole.FreePlace or ColumnRole.SiblingDiscount)) headerIndex = i;
        if (headerIndex < 0)
            throw new SubsidyFileException("Vi kunne ikke finde en kolonne med friplads eller søskendetilskud. " + HeadingsHint(rows));

        var header = rows[headerIndex];
        var data = rows.Skip(headerIndex + 1).Select((r, i) => (Line: headerIndex + 2 + i, Cells: r)).ToList();
        string Cell(IReadOnlyList<string> r, int c) => c >= 0 && c < r.Count ? r[c].Trim() : "";

        var roles = header.Select(SubsidyColumns.RoleOf).ToList();
        int First(ColumnRole role) => roles.IndexOf(role);
        var free = First(ColumnRole.FreePlace);
        var sibling = First(ColumnRole.SiblingDiscount);
        var price = First(ColumnRole.Price);
        var birth = First(ColumnRole.BirthDate);
        var firstName = First(ColumnRole.FirstName);
        var lastName = First(ColumnRole.LastName);

        // CPR columns are found by their values: at least half of the filled cells look like a CPR number.
        var width = data.Count == 0 ? 0 : data.Max(d => d.Cells.Count);
        var cprColumns = Enumerable.Range(0, Math.Max(width, header.Count))
            .Where(c => c != free && c != sibling && c != price)
            .Where(c =>
            {
                var filled = data.Select(d => Cell(d.Cells, c)).Where(v => v.Length > 0).ToList();
                return filled.Count > 0 && filled.Count(v => ToCpr(v) is not null) * 2 >= filled.Count;
            }).ToList();
        // Parent and child can both be there. The child is the youngest.
        var cpr = cprColumns.OrderByDescending(c => data.Select(d => CprBirthDate(ToCpr(Cell(d.Cells, c)))).Where(b => b is not null).DefaultIfEmpty(DateOnly.MinValue).Max()).FirstOrDefault(-1);

        var name = Enumerable.Range(0, roles.Count).FirstOrDefault(i => roles[i] == ColumnRole.Name && !cprColumns.Contains(i), -1);

        if (cpr < 0 && birth < 0 && name < 0 && firstName < 0)
            throw new SubsidyFileException("Vi kunne ikke se, hvilket barn hver linje handler om: filen har hverken CPR-nummer, fødselsdato eller navn. " + HeadingsHint(rows));

        var lines = new List<(int Line, string? Cpr, DateOnly? Birth, string? Name, decimal Free, decimal Sibling, bool Correction)>();
        foreach (var (line, r) in data)
        {
            var childCpr = cpr >= 0 ? ToCpr(Cell(r, cpr)) : null;
            var childBirth = CprBirthDate(childCpr) ?? (birth >= 0 ? ToDate(Cell(r, birth)) : null);
            string? childName = name >= 0 ? Cell(r, name) : string.Join(" ", new[] { Cell(r, firstName), Cell(r, lastName) }.Where(s => s.Length > 0));
            if (childName.Length == 0 || childName.Any(char.IsDigit)) childName = null;
            if (childCpr is null && childBirth is null && childName is null) continue; // headings again, totals, page footers

            // A totals row or a footer has no CPR number when the others do, and a line with no amounts at all is not a child's.
            if (cpr >= 0 && childCpr is null) continue;
            if (Cell(r, free).Length == 0 && Cell(r, sibling).Length == 0) continue;
            if (childName is not null && TotalWords.Any(w => SubsidyColumns.Normalize(childName) == w)) continue;

            var f = free >= 0 ? ToAmount(Cell(r, free)) : 0m;
            var s = sibling >= 0 ? ToAmount(Cell(r, sibling)) : 0m;
            if (f is null && s is null) continue;
            var marked = r.Any(c => c.Trim() == "*");
            var noPrice = price >= 0 && ToAmount(Cell(r, price)) == 0m;
            lines.Add((line, childCpr, childBirth, childName, f ?? 0, s ?? 0, marked || noPrice));
        }

        if (lines.Count == 0)
            throw new SubsidyFileException("Filen har ingen linjer med tilskud. " + HeadingsHint(rows));

        // Some municipalities write subsidies as minus amounts (they lower the price). Turn them positive.
        var sign = lines.Where(l => !l.Correction).Sum(l => l.Free + l.Sibling) < 0 ? -1 : 1;

        return lines
            .GroupBy(l => l.Cpr ?? $"{l.Birth}|{SubsidyColumns.Normalize(l.Name ?? "")}")
            .Select(g =>
            {
                var regular = g.Where(l => !l.Correction).ToList();
                var corrections = g.Where(l => l.Correction).ToList();
                return new FileChild(
                    g.Min(l => l.Line), g.First().Cpr, g.First().Birth, g.Select(l => l.Name).FirstOrDefault(n => n is not null),
                    sign * regular.Sum(l => l.Free), sign * regular.Sum(l => l.Sibling),
                    -sign * corrections.Sum(l => l.Free + l.Sibling));
            })
            .OrderBy(c => c.Line)
            .ToList();
    }

    /// <summary>The headings we saw, so a file in a new layout can be reported and added. Only text, never CPR numbers.</summary>
    private static string HeadingsHint(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        var words = rows.Take(15).SelectMany(r => r).Select(c => c.Trim())
            .Where(c => c.Length is > 1 and < 40 && c.Any(char.IsLetter) && !c.Any(char.IsDigit))
            .Distinct().Take(12).ToList();
        return words.Count == 0 ? "" : $"Overskrifter vi fandt: {string.Join(", ", words)}.";
    }

    private static readonly string[] TotalWords = ["ialt", "total", "sum", "subtotal"];

    private static readonly Regex CprPattern = new(@"^(\d{6})-?(\d{4})$");

    /// <summary>"120316-1234", "1203161234" or, from Excel, "203161234" (leading zero dropped).</summary>
    public static string? ToCpr(string v)
    {
        v = v.Trim().Replace(" ", "");
        if (v.Length == 9 && v.All(char.IsDigit)) v = "0" + v;
        var m = CprPattern.Match(v);
        if (!m.Success) return null;
        var cpr = m.Groups[1].Value + m.Groups[2].Value;
        return CprBirthDate(cpr) is null ? null : cpr;
    }

    /// <summary>The birth date in a CPR number. The 7th digit tells the century.</summary>
    public static DateOnly? CprBirthDate(string? cpr)
    {
        if (cpr is null || cpr.Length != 10) return null;
        var day = int.Parse(cpr[..2]);
        var month = int.Parse(cpr[2..4]);
        var yy = int.Parse(cpr[4..6]);
        var d7 = cpr[6] - '0';
        var century = d7 switch
        {
            <= 3 => 1900,
            4 or 9 => yy <= 36 ? 2000 : 1900,
            _ => yy <= 57 ? 2000 : 1800,
        };
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(century + yy, month)) return null;
        return new DateOnly(century + yy, month, day);
    }

    private static readonly string[] DateFormats = ["d-M-yyyy", "d.M.yyyy", "d/M/yyyy", "yyyy-MM-dd", "d-M-yy", "d.M.yy", "d/M/yy", "ddMMyyyy", "ddMMyy"];

    private static DateOnly? ToDate(string v)
    {
        v = v.Trim();
        if (v.Length == 0) return null;
        if (DateOnly.TryParseExact(v.Split(' ')[0], DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return d;
        // An Excel date cell arrives as a day number.
        if (double.TryParse(v.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var serial) && serial is > 20000 and < 80000)
            return DateOnly.FromDateTime(DateTime.FromOADate(serial));
        return null;
    }

    /// <summary>"1.234,50", "-868,50", "1234.5", "1 234,50 kr." or empty (0). Null when it is not an amount.</summary>
    public static decimal? ToAmount(string v)
    {
        v = v.Trim().Replace("kr.", "", StringComparison.OrdinalIgnoreCase).Replace("kr", "", StringComparison.OrdinalIgnoreCase)
            .Replace(" ", "").Replace(" ", "").Replace("−", "-");
        if (v.Length == 0 || v == "-") return 0m;
        var negative = v.EndsWith('-') || (v.StartsWith('(') && v.EndsWith(')'));
        v = v.Trim('(', ')').TrimEnd('-');

        var comma = v.LastIndexOf(',');
        var dot = v.LastIndexOf('.');
        // The separator furthest right is the decimal one, unless it is followed by exactly three digits and there is only one.
        string normalized;
        if (comma > dot) normalized = v.Replace(".", "").Replace(',', '.');
        else if (dot > comma && comma >= 0) normalized = v.Replace(",", "");
        else if (dot >= 0 && v.Count(c => c == '.') == 1 && v.Length - dot - 1 != 3) normalized = v;
        else normalized = v.Replace(".", "");

        if (!decimal.TryParse(normalized, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var a)) return null;
        return negative ? -a : a;
    }
}
