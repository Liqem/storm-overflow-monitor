using System.Globalization;
using System.Text;
using Sylvan.Data.Csv;
using Sylvan.Data.Excel;

namespace StormOverflow.Model.History;

public sealed record SpillRecord(string OverflowId, DateTimeOffset Start, DateTimeOffset End);

public sealed record SpillFile(IReadOnlyList<SpillRecord> Spills, int Rejected);

/// <summary>
/// Reads the Environment Agency's annual start and stop files. Companies send them as CSV or Excel,
/// sometimes with the wrong extension, with their own header spellings, date styles and sheet layouts.
/// So columns are found by name and the format by the file's first bytes.
/// </summary>
public static class SpillHistoryReader
{
    private sealed record Columns(int Id, int Start, int End);

    public static SpillFile Read(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using var stream = File.OpenRead(path);
        var excel = stream.ReadByte() == 'P' && stream.ReadByte() == 'K';
        stream.Position = 0;
        return excel ? ReadExcel(stream) : ReadCsv(stream);
    }

    /// <summary>
    /// Accepts year-first text and Excel's day numbers. Day-first or month-first dates are refused
    /// because they cannot be told apart.
    /// </summary>
    public static DateTimeOffset? ParseTime(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
        {
            // Between 2009 and 2064.
            if (serial is <= 40000 or >= 60000)
            {
                return null;
            }

            var seconds = Math.Round(DateTime.FromOADate(serial).Subtract(DateTime.UnixEpoch).TotalSeconds);
            return DateTimeOffset.FromUnixTimeSeconds((long)seconds);
        }

        return value.Length >= 4
            && value.Take(4).All(char.IsAsciiDigit)
            && DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed)
            ? parsed
            : null;
    }

    private static SpillFile ReadCsv(Stream stream)
    {
        using var text = new StreamReader(stream, Encoding.UTF8);
        using var csv = CsvDataReader.Create(text, new CsvDataReaderOptions { HasHeaders = false });
        var rows = new RowCollector();

        while (csv.Read())
        {
            var cells = new string[csv.RowFieldCount];
            for (var i = 0; i < cells.Length; i++)
            {
                cells[i] = csv.GetString(i);
            }

            rows.Add(cells);
        }

        return rows.Result();
    }

    private static SpillFile ReadExcel(Stream stream)
    {
        using var reader = ExcelDataReader.Create(
            stream, ExcelWorkbookType.ExcelXml, new ExcelDataReaderOptions { Schema = ExcelSchema.NoHeaders });
        var rows = new RowCollector();

        // Some companies put each month on its own sheet.
        do
        {
            rows.NewSheet();
            while (reader.Read())
            {
                var cells = new string[reader.RowFieldCount];
                for (var i = 0; i < cells.Length; i++)
                {
                    cells[i] = reader.GetExcelDataType(i) == ExcelDataType.Numeric
                        ? reader.GetDouble(i).ToString("R", CultureInfo.InvariantCulture)
                        : reader.GetString(i);
                }

                rows.Add(cells);
            }
        }
        while (reader.NextResult());

        return rows.Result();
    }

    /// <summary>Waits for a header row, then turns each row after it into a spill.</summary>
    private sealed class RowCollector
    {
        private readonly List<SpillRecord> _spills = [];
        private Columns? _columns;
        private int _rejected;

        public void NewSheet() => _columns = null;

        public void Add(string[] cells)
        {
            if (_columns is null)
            {
                _columns = FindColumns(cells);
                return;
            }

            if (cells.All(string.IsNullOrWhiteSpace))
            {
                return;
            }

            var id = Cell(cells, _columns.Id);
            if (id.Any(char.IsAsciiDigit)
                && ParseTime(Cell(cells, _columns.Start)) is { } start
                && ParseTime(Cell(cells, _columns.End)) is { } end
                && end >= start)
            {
                _spills.Add(new SpillRecord(id, start, end));
            }
            else
            {
                _rejected++;
            }
        }

        public SpillFile Result() => new(_spills, _rejected);

        private static string Cell(string[] cells, int index) => index < cells.Length ? cells[index].Trim() : "";

        private static Columns? FindColumns(string[] cells)
        {
            int Find(params string[] words) => Array.FindIndex(
                cells, c => words.Any(w => c.Contains(w, StringComparison.OrdinalIgnoreCase)));

            // "Unqiue" and "Strat" are real headings in the published files.
            var columns = new Columns(Find("unique", "unqiue"), Find("start", "strat"), Find("stop", "end", "finish"));
            return columns is { Id: >= 0, Start: >= 0, End: >= 0 } ? columns : null;
        }
    }
}
