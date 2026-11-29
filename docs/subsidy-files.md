# Subsidy files from the municipality

Each month the municipality sends a list of free-place subsidy (økonomisk friplads) and sibling discount (søskendetilskud) per child. The manager loads it on **Opkrævning → Indlæs tilskudsfil**, checks the list, and saves. The amounts apply from the next month to be billed.

## No CPR numbers are stored

The file is read in memory and thrown away. A CPR number in the file is used for one thing: the first six digits are the child's birth date (the 7th digit gives the century). The child is found by birth date, and by name when two children share a birthday. CPR numbers are never written to the database, the logs, or sent to the browser.

If two children still fit (twins in a file without names), the manager picks the right one. A line that fits no child is shown as "Ukendt barn".

Tested on the two real files from the old system: Viborg (Excel, 115 children, two share a birthday, told apart by name) and Faaborg-Midtfyn (PDF, 34 children, no names, no shared birthdays).

## How a file is read

Code: `src/Systematikken.Api/Services/SubsidyFiles/`.

1. **`FileTable`** turns the file into rows of cells. Excel (.xlsx) is read from the zip, CSV by its separator (`;`, tab or `,`), and PDF by placing each word under the heading it sits below. Old Excel (.xls) is refused with a message to save it as .xlsx.
2. **`SubsidyFileReader`** finds what the columns mean:
   - the heading row is the first row with a free-place or sibling column. Title lines above it are skipped;
   - headings are matched by the words in **`SubsidyColumns`**, without case, spaces or punctuation, so "Øko. friplads", "ØKO.FRIPL" and "Friplads (kr.)" all mean free place. Totals and parents' share ("i alt", "forældrebetaling") are left out;
   - CPR columns are found by their **values**, not their heading. If there are two (parent and child), the child's is the one with the youngest people;
   - amounts can be Danish (`1.234,50`) or English (`1234.5`), with a leading or trailing minus. If the subsidies are written as minus amounts, they are turned positive;
   - a child on several lines (say, a second fee) is added up. Lines with no price, or marked `*`, are **corrections for earlier months**. They become a one-off line on the next charge ("Regulering af tilskud fra kommunen"), not part of the monthly subsidy;
   - totals rows and footers (no CPR number where the other rows have one, or no amounts) are skipped.
3. **`SubsidyImportService`** matches each child and builds the preview. Saving adds a subsidy from the next month on (the latest-starting one wins in billing). Loading the same file twice replaces, it does not add.

## When a municipality changes its file

Most changes need nothing: moved columns, extra columns, headings further down, a different file type, other number formats.

If the import says it cannot find a free-place or sibling column, the message lists the headings it saw. Add the new word to `SubsidyColumns.Words` and a test in `tests/Systematikken.Api.Tests/SubsidyFileTests.cs` with a made-up file in the new layout. Never commit a real file: they contain CPR numbers.

Not handled yet: scanned PDFs without text, and files with several months for the same child in separate columns.
