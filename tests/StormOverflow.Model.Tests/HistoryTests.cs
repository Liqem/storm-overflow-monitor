using System.IO.Compression;
using System.Security;
using StormOverflow.Model.History;

namespace StormOverflow.Model.Tests;

/// <summary>All data here is made up, shaped like the published files and their quirks.</summary>
public sealed class HistoryReaderTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("history").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void ReadsCsvByHeadingAndCountsRowsItCannotUse()
    {
        var path = Path.Combine(_folder, "a.csv");
        File.WriteAllText(path, "﻿Unique ID,\"Site Name\n[optional]\",Discharge Start (GMT),Discharge Stop (GMT)\n"
            + "ABC001,ONE,2024-03-05T21:30:00.000Z,2024-03-05T21:45:00.000Z\n"
            + "ABC002,TWO,2024/01/01T20:14:32.000Z,2024/01/02T02:43:31.000Z\n"
            + "TBC,NO ID,2024-01-01T00:00:00Z,2024-01-01T01:00:00Z\n"
            + "ABC003,BACKWARDS,2024-01-02T00:00:00Z,2024-01-01T00:00:00Z\n"
            + "ABC004,DAY FIRST,05/03/2024 10:00,05/03/2024 11:00\n"
            + "ABC005\n"
            + ",,,\n");

        var file = SpillHistoryReader.Read(path);

        Assert.Equal(["ABC001", "ABC002"], file.Spills.Select(s => s.OverflowId));
        Assert.Equal(new DateTimeOffset(2024, 1, 1, 20, 14, 32, TimeSpan.Zero), file.Spills[1].Start);
        Assert.Equal(4, file.Rejected);
    }

    [Fact]
    public void ReadsEverySheetOfAWorkbookEvenWhenNamedCsv()
    {
        var path = Path.Combine(_folder, "really-excel.csv");
        WriteWorkbook(
            path,
            [["Unqiue ID", "SiteName", "Discharge Strat (GMT)", "Discharge Finish (GMT)"], ["ABC001", "ONE", 45386.1875, 45386.208333333336]],
            [["Unique ID", "Site Name", "Start", "Stop"], ["ABC002", "TWO", "2026-05-08T19:13:59Z", "2026-05-08T19:25:59Z"]]);

        var file = SpillHistoryReader.Read(path);

        Assert.Equal(2, file.Spills.Count);
        Assert.Equal(new DateTimeOffset(2024, 4, 4, 4, 30, 0, TimeSpan.Zero), file.Spills[0].Start);
        Assert.Equal(new DateTimeOffset(2024, 4, 4, 5, 0, 0, TimeSpan.Zero), file.Spills[0].End);
        Assert.Equal(0, file.Rejected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("12")]
    [InlineData("99999")]
    [InlineData("soon")]
    [InlineData("2024-99-99")]
    public void RefusesTimesItCannotBeSureOf(string value) => Assert.Null(SpillHistoryReader.ParseTime(value));

    /// <summary>The smallest workbook Excel readers accept, with one sheet per table.</summary>
    private static void WriteWorkbook(string path, params object[][][] sheets)
    {
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        const string Relations = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        const string Package = "http://schemas.openxmlformats.org/package/2006";
        const string SheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml";

        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        void Add(string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(content);
        }

        var numbers = Enumerable.Range(1, sheets.Length).ToList();
        Add("[Content_Types].xml",
            $"<Types xmlns=\"{Package}/content-types\">"
            + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + $"<Override PartName=\"/xl/workbook.xml\" ContentType=\"{SheetType}.sheet.main+xml\"/>"
            + string.Concat(numbers.Select(n =>
                $"<Override PartName=\"/xl/worksheets/sheet{n}.xml\" ContentType=\"{SheetType}.worksheet+xml\"/>"))
            + "</Types>");
        Add("_rels/.rels",
            $"<Relationships xmlns=\"{Package}/relationships\"><Relationship Id=\"rId1\" "
            + $"Type=\"{Relations}/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        Add("xl/workbook.xml",
            $"<workbook xmlns=\"{Main}\" xmlns:r=\"{Relations}\"><sheets>"
            + string.Concat(numbers.Select(n => $"<sheet name=\"S{n}\" sheetId=\"{n}\" r:id=\"rId{n}\"/>"))
            + "</sheets></workbook>");
        Add("xl/_rels/workbook.xml.rels",
            $"<Relationships xmlns=\"{Package}/relationships\">"
            + string.Concat(numbers.Select(n =>
                $"<Relationship Id=\"rId{n}\" Type=\"{Relations}/worksheet\" Target=\"worksheets/sheet{n}.xml\"/>"))
            + "</Relationships>");

        foreach (var n in numbers)
        {
            var rows = sheets[n - 1].Select((row, r) =>
            {
                var cells = row.Select((value, c) =>
                {
                    var reference = $"{(char)('A' + c)}{r + 1}";
                    return value is double number
                        ? FormattableString.Invariant($"<c r=\"{reference}\"><v>{number}</v></c>")
                        : $"<c r=\"{reference}\" t=\"inlineStr\"><is><t>{SecurityElement.Escape((string)value)}</t></is></c>";
                });
                return $"<row r=\"{r + 1}\">{string.Concat(cells)}</row>";
            });
            Add($"xl/worksheets/sheet{n}.xml", $"<worksheet xmlns=\"{Main}\"><sheetData>{string.Concat(rows)}</sheetData></worksheet>");
        }
    }
}

public class SpillTimelineTests
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 10, 12, 0, 0, TimeSpan.Zero);

    private static SpillRecord Spill(double from, double to) => new("A", Noon.AddHours(from), Noon.AddHours(to));

    [Fact]
    public void MergesOverlapsAndAnswersAboutAMoment()
    {
        var timeline = new SpillTimeline([Spill(5, 6), Spill(0, 2), Spill(1, 3)]);

        Assert.True(timeline.IsSpillingAt(Noon.AddHours(2.5)));
        Assert.False(timeline.IsSpillingAt(Noon.AddHours(3)));
        Assert.False(timeline.IsSpillingAt(Noon.AddHours(-1)));
        Assert.Equal(1, timeline.HoursSinceLastSpill(Noon.AddHours(4)));
        Assert.Equal(0, timeline.HoursSinceLastSpill(Noon.AddHours(1.5)));
        Assert.Null(timeline.HoursSinceLastSpill(Noon.AddHours(-1)));
    }

    [Theory]
    [InlineData(-2, -1, false)]
    [InlineData(-2, 1, true)]
    [InlineData(1, 2, true)]
    [InlineData(3, 4, false)]
    [InlineData(4, 8, true)]
    public void KnowsWhetherThereWasASpillInAPeriod(double from, double to, bool expected) =>
        Assert.Equal(expected, new SpillTimeline([Spill(0, 3), Spill(5, 6)]).SpillsWithin(Noon.AddHours(from), Noon.AddHours(to)));

    [Fact]
    public void CountsASpillWithNoLengthOnItsFirstMoment() =>
        Assert.True(new SpillTimeline([Spill(0, 0)]).SpillsWithin(Noon, Noon.AddHours(1)));
}
