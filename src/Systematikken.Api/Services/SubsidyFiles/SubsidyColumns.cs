using System.Text;

namespace Systematikken.Api.Services.SubsidyFiles;

public enum ColumnRole { None, FreePlace, SiblingDiscount, Price, Name, FirstName, LastName, BirthDate, Cpr }

/// <summary>
/// What column headings mean. This is the one place to change when a municipality names a column differently:
/// add the new word here. Headings are compared without case, spaces or punctuation, and a heading matches when
/// it contains one of the words, so "Øko. friplads", "ØKO.FRIPL" and "Friplads (kr.)" are all free place.
/// CPR columns are found from their values, not their heading, so they need no entry.
/// </summary>
public static class SubsidyColumns
{
    /// <summary>Checked in order; the first role whose word is in the heading wins.</summary>
    private static readonly (ColumnRole Role, string[] Words)[] Words =
    [
        (ColumnRole.SiblingDiscount, ["søsk", "sosk", "sibling"]),
        (ColumnRole.FreePlace, ["frip", "fripl", "økonomisktilskud", "okonomisktilskud"]),
        (ColumnRole.Price, ["takst", "pris", "fuldpris"]),
        (ColumnRole.BirthDate, ["fødsel", "fodsel", "født", "fodt"]),
        (ColumnRole.FirstName, ["fornavn"]),
        (ColumnRole.LastName, ["efternavn"]),
        (ColumnRole.Name, ["navn", "barn"]),
    ];

    /// <summary>Totals and the parents' own share are not the subsidy, even when the heading also says "søskende".</summary>
    private static readonly string[] NotThis = ["ialt", "total", "sum", "forældre", "foraeldre", "betaler", "egenbetaling", "pålignet", "palignet"];

    public static ColumnRole RoleOf(string heading)
    {
        var h = Normalize(heading);
        if (h.Length == 0) return ColumnRole.None;
        foreach (var (role, words) in Words)
        {
            if (!words.Any(h.Contains)) continue;
            // The child's name column must not be "barnets cpr" or a payer's name.
            if (role is ColumnRole.Name && (h.Contains("cpr") || h.Contains("betaler") || h.Contains("forælder") || h.Contains("forael"))) return ColumnRole.None;
            if (role is ColumnRole.FreePlace or ColumnRole.SiblingDiscount or ColumnRole.Price && NotThis.Any(h.Contains)) return ColumnRole.None;
            return role;
        }
        return ColumnRole.None;
    }

    /// <summary>Lower case, letters and digits only.</summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.ToLowerInvariant())
            if (char.IsLetterOrDigit(ch)) sb.Append(ch);
        return sb.ToString();
    }
}
