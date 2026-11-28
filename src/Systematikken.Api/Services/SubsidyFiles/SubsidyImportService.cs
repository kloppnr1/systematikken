using Microsoft.EntityFrameworkCore;
using Systematikken.Api.Data;
using Systematikken.Billing;

namespace Systematikken.Api.Services.SubsidyFiles;

public sealed record Candidate(Guid Id, string Name);

/// <summary>One child from the file, as the manager sees it before anything is saved. Never holds a CPR number.</summary>
/// <param name="Status">match, choose (several children fit), unknown, notStarted or left.</param>
public sealed record PreviewLine(
    int Line, string Label, Guid? ChildId, IReadOnlyList<Candidate> Candidates, string Status, string? Note,
    decimal FreePlace, decimal SiblingDiscount, decimal? CurrentFreePlace, decimal? CurrentSiblingDiscount, bool Changed,
    decimal Correction, bool Selected);

public sealed record SubsidyPreview(string Month, string MonthName, IReadOnlyList<PreviewLine> Lines, IReadOnlyList<string> NotInFile);

public sealed record ApplyLine(Guid ChildId, decimal FreePlace, decimal SiblingDiscount, decimal Correction);

/// <summary>
/// Matches the municipality's subsidy list to the children, without CPR numbers: the birth date in the CPR number
/// (or a birth date column) finds the child, and the name decides when two children share a birthday.
/// Nothing from the file is stored; the manager approves the lines, and only the amounts are saved.
/// </summary>
public sealed class SubsidyImportService(AppDb db, BillingService billing)
{
    public const string CorrectionText = "Regulering af tilskud fra kommunen";

    public async Task<SubsidyPreview> PreviewAsync(string fileName, byte[] bytes)
    {
        var fileChildren = SubsidyFileReader.Read(fileName, bytes);
        var month = await billing.NextMonthAsync(await billing.InstitutionAsync());
        var children = await db.Children.ToListAsync();
        var current = await CurrentSubsidiesAsync(month);

        var lines = new List<PreviewLine>();
        var byChild = new Dictionary<Guid, int>();
        foreach (var fc in fileChildren)
        {
            var (candidates, note) = Match(fc, children, month);
            var label = fc.Name ?? (fc.BirthDate is { } b ? $"Barn født {Fmt.Date(b)}" : $"Linje {fc.Line}");

            if (candidates.Count != 1)
            {
                lines.Add(new(fc.Line, label, null, candidates.Select(c => new Candidate(c.Id, c.FullName)).ToList(),
                    candidates.Count == 0 ? "unknown" : "choose", note, fc.FreePlace, fc.SiblingDiscount, null, null, true, fc.Correction, false));
                continue;
            }

            var child = candidates[0];
            // The same child on two lines (say, once by name and once by CPR): add them up.
            if (byChild.TryGetValue(child.Id, out var at))
            {
                var prev = lines[at];
                var free = prev.FreePlace + fc.FreePlace;
                var sib = prev.SiblingDiscount + fc.SiblingDiscount;
                lines[at] = prev with
                {
                    FreePlace = free, SiblingDiscount = sib, Correction = prev.Correction + fc.Correction,
                    Changed = free != (prev.CurrentFreePlace ?? 0) || sib != (prev.CurrentSiblingDiscount ?? 0),
                    Note = "Står på flere linjer i filen. Beløbene er lagt sammen.",
                };
                continue;
            }

            current.TryGetValue(child.Id, out var now);
            var status = child.StartDate is { } s && s > month.LastDay ? "notStarted"
                : child.EndDate is { } e && e < month.FirstDay ? "left"
                : "match";
            var changed = fc.FreePlace != (now?.FreePlace ?? 0) || fc.SiblingDiscount != (now?.SiblingDiscount ?? 0);
            byChild[child.Id] = lines.Count;
            lines.Add(new(fc.Line, child.FullName, child.Id, [new(child.Id, child.FullName)], status, note,
                fc.FreePlace, fc.SiblingDiscount, now?.FreePlace, now?.SiblingDiscount, changed, fc.Correction,
                status == "match" && (changed || fc.Correction != 0)));
        }

        // Children with a subsidy today who are not in the file. Shown, not changed: the manager decides.
        var notInFile = children
            .Where(c => current.TryGetValue(c.Id, out var s) && (s.FreePlace != 0 || s.SiblingDiscount != 0))
            .Where(c => !byChild.ContainsKey(c.Id) && Active(c, month))
            .Select(c => c.FullName).OrderBy(n => n).ToList();

        return new SubsidyPreview(month.ToString(), Fmt.Month(month), lines, notInFile);
    }

    /// <summary>Saves the approved lines as subsidies from the next month on, and corrections as one-off lines on it.</summary>
    public async Task<int> ApplyAsync(IReadOnlyList<ApplyLine> lines)
    {
        var month = await billing.NextMonthAsync(await billing.InstitutionAsync());
        var ids = lines.Select(l => l.ChildId).ToHashSet();
        var known = await db.Children.Where(c => ids.Contains(c.Id)).Select(c => c.Id).ToListAsync();
        if (known.Count != ids.Count) throw new KeyNotFoundException();

        foreach (var l in lines)
        {
            // Loading the same file twice replaces, it does not add.
            var existing = await db.Subsidies.FirstOrDefaultAsync(s => s.ChildId == l.ChildId && s.FromMonth == month.FirstDay);
            if (existing is null)
                db.Subsidies.Add(new Subsidy { ChildId = l.ChildId, FromMonth = month.FirstDay, FreePlace = Money.Round(l.FreePlace), SiblingDiscount = Money.Round(l.SiblingDiscount) });
            else
            {
                existing.FreePlace = Money.Round(l.FreePlace);
                existing.SiblingDiscount = Money.Round(l.SiblingDiscount);
                existing.ToMonth = null;
            }

            await db.ManualCharges.Where(m => m.ChildId == l.ChildId && m.Month == month.FirstDay && m.Text == CorrectionText).ExecuteDeleteAsync();
            if (l.Correction != 0)
                db.ManualCharges.Add(new ManualCharge { ChildId = l.ChildId, Month = month.FirstDay, Text = CorrectionText, Amount = Money.Round(l.Correction) });
        }
        await db.SaveChangesAsync();
        return lines.Count;
    }

    /// <summary>Which children a line from the file can be, and anything the manager should know about the match.</summary>
    public static (List<Child> Candidates, string? Note) Match(FileChild fc, IReadOnlyList<Child> children, BillingMonth month)
    {
        List<Child> found;
        string? note = null;
        var byBirth = fc.BirthDate is { } b ? children.Where(c => c.DateOfBirth == b).ToList() : [];

        if (byBirth.Count > 0)
        {
            found = byBirth;
            if (fc.Name is not null)
            {
                var best = byBirth.Max(c => NameScore(fc.Name, c));
                if (best > 0) found = byBirth.Where(c => NameScore(fc.Name, c) == best).ToList();
                else if (byBirth.Count == 1) note = $"Navnet i filen er {fc.Name}.";
            }
        }
        else if (fc.Name is not null)
        {
            // Without a birth date that fits, the name must fit well: first and last name.
            found = children.Where(c => NameScore(fc.Name, c) >= 2).ToList();
            var top = found.Count == 0 ? 0 : found.Max(c => NameScore(fc.Name, c));
            found = found.Where(c => NameScore(fc.Name, c) == top).ToList();
            if (found.Count > 0 && fc.BirthDate is { } fb) note = $"Fødselsdatoen i filen er {Fmt.Date(fb)}, ikke den samme som barnets.";
        }
        else found = [];

        // Twins or a shared birthday: a child who has left or not started is less likely.
        if (found.Count > 1 && found.Count(c => Active(c, month)) is var active && active >= 1 && active < found.Count)
            found = found.Where(c => Active(c, month)).ToList();
        if (found.Count > 1) note = "Flere børn passer. Vælg det rigtige.";
        return (found, note);
    }

    private static bool Active(Child c, BillingMonth month) =>
        !(c.StartDate is { } s && s > month.LastDay) && !(c.EndDate is { } e && e < month.FirstDay);

    /// <summary>3: the whole name. 2: first and last name. 1: first name. 0: no.</summary>
    private static int NameScore(string fileName, Child c)
    {
        var file = Words(fileName);
        var child = Words(c.FullName);
        if (file.Count == 0 || child.Count == 0) return 0;
        if (file.SequenceEqual(child)) return 3;
        if (file[0] == child[0] && file[^1] == child[^1]) return 2;
        if (file[0] == child[0]) return 1;
        return 0;
    }

    private static List<string> Words(string name) =>
        name.ToLowerInvariant().Replace('-', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(SubsidyColumns.Normalize).Where(w => w.Length > 0).ToList();

    private sealed record Current(decimal FreePlace, decimal SiblingDiscount);

    /// <summary>The subsidy each child has in the month, the latest-starting period winning, as in billing.</summary>
    private async Task<Dictionary<Guid, Current>> CurrentSubsidiesAsync(BillingMonth month) =>
        (await db.Subsidies.Where(s => s.FromMonth <= month.FirstDay && (s.ToMonth == null || s.ToMonth >= month.FirstDay)).ToListAsync())
            .GroupBy(s => s.ChildId)
            .ToDictionary(g => g.Key, g =>
            {
                var s = g.OrderBy(s => s.FromMonth).ThenBy(s => s.Id).Last();
                return new Current(s.FreePlace, s.SiblingDiscount);
            });
}
