using System.Text;
using System.Text.RegularExpressions;
using FridayAI.Mobile.Models;

namespace FridayAI.Mobile.Services;

public sealed record ParsedChatMessageContent(string CleanText, List<TableResultDto> Tables);

public static partial class MobileMarkdownTableParser
{
    private static readonly Regex SeparatorCellRegex = MySeparatorCellRegex();
    private static readonly Regex BoldRegex = MyBoldRegex();
    private static readonly Regex InlineCodeRegex = MyInlineCodeRegex();
    private static readonly Regex MarkdownLinkRegex = MyMarkdownLinkRegex();
    private static readonly Regex HeadingRegex = MyHeadingRegex();
    private static readonly Regex MultiBlankLinesRegex = MyMultiBlankLinesRegex();

    [GeneratedRegex(@"^:?-{2,}:?$", RegexOptions.CultureInvariant)]
    private static partial Regex MySeparatorCellRegex();

    [GeneratedRegex(@"\*\*([^\*\r\n]+?)\*\*|__([^_\r\n]+?)__", RegexOptions.CultureInvariant)]
    private static partial Regex MyBoldRegex();

    [GeneratedRegex(@"`([^`\r\n]+)`", RegexOptions.CultureInvariant)]
    private static partial Regex MyInlineCodeRegex();

    [GeneratedRegex(@"\[([^\]]+)\]\((https?://[^\)]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MyMarkdownLinkRegex();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.+?)\s*#*$", RegexOptions.CultureInvariant)]
    private static partial Regex MyHeadingRegex();

    [GeneratedRegex(@"\n{3,}", RegexOptions.CultureInvariant)]
    private static partial Regex MyMultiBlankLinesRegex();

    public static ParsedChatMessageContent Parse(string? rawContent, TableResultDto? structuredTable)
    {
        var tables = new List<TableResultDto>();
        if (structuredTable is { Columns.Count: > 0 } && structuredTable.Rows is not null)
        {
            tables.Add(NormalizeTable(structuredTable));
        }

        var normalized = (rawContent ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return new ParsedChatMessageContent(string.Empty, tables);
        }

        var lines = normalized.Split('\n');
        var proseBuilder = new StringBuilder();
        var inCodeFence = false;
        var tableCounter = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                proseBuilder.AppendLine(line);
                continue;
            }

            if (!inCodeFence
                && i + 1 < lines.Length
                && LooksLikeTableRow(line)
                && IsSeparatorRow(lines[i + 1], out var expectedCols))
            {
                var headerCells = SplitTableRow(line);
                if (headerCells.Count >= 2 && (expectedCols == headerCells.Count || Math.Abs(expectedCols - headerCells.Count) <= 1))
                {
                    var colCount = headerCells.Count;
                    var rows = new List<List<string>>();
                    int j = i + 2;

                    while (j < lines.Length && LooksLikeTableRow(lines[j]))
                    {
                        var cells = SplitTableRow(lines[j]);
                        if (cells.Count == 0)
                            break;

                        while (cells.Count < colCount)
                            cells.Add(string.Empty);
                        if (cells.Count > colCount)
                            cells = cells.Take(colCount).ToList();

                        rows.Add(cells.Select(CleanInlineMarkdown).ToList());
                        j++;
                    }

                    if (rows.Count > 0 || colCount >= 2)
                    {
                        tableCounter++;
                        var extracted = new TableResultDto
                        {
                            Title = InferTableTitle(proseBuilder, tableCounter),
                            Columns = headerCells.Select(CleanInlineMarkdown).ToList(),
                            Rows = rows,
                            FooterSummary = rows.Count == 1 ? "1 row" : $"{rows.Count} rows"
                        };

                        if (!IsDuplicateOfExisting(tables, extracted))
                        {
                            tables.Add(extracted);
                        }

                        i = j - 1;
                        continue;
                    }
                }
            }

            proseBuilder.AppendLine(CleanLineMarkdown(line, inCodeFence));
        }

        var cleanText = MultiBlankLinesRegex.Replace(proseBuilder.ToString().Trim(), "\n\n");
        return new ParsedChatMessageContent(cleanText, tables);
    }

    private static TableResultDto NormalizeTable(TableResultDto source)
    {
        int colCount = source.Columns.Count;
        var cleanCols = source.Columns.Select(CleanInlineMarkdown).ToList();
        var cleanRows = new List<List<string>>(source.Rows.Count);

        foreach (var row in source.Rows)
        {
            var cells = (row ?? new List<string>()).Select(CleanInlineMarkdown).ToList();
            while (cells.Count < colCount)
                cells.Add(string.Empty);
            if (cells.Count > colCount)
                cells = cells.Take(colCount).ToList();
            cleanRows.Add(cells);
        }

        return new TableResultDto
        {
            Title = CleanInlineMarkdown(source.Title),
            Columns = cleanCols,
            Rows = cleanRows,
            FooterSummary = string.IsNullOrWhiteSpace(source.FooterSummary) ? null : CleanInlineMarkdown(source.FooterSummary),
            SourceDescription = string.IsNullOrWhiteSpace(source.SourceDescription) ? null : CleanInlineMarkdown(source.SourceDescription)
        };
    }

    private static bool IsDuplicateOfExisting(List<TableResultDto> existing, TableResultDto candidate)
    {
        foreach (var item in existing)
        {
            if (item.Columns.Count != candidate.Columns.Count)
                continue;

            bool colsMatch = true;
            for (int c = 0; c < item.Columns.Count; c++)
            {
                if (!string.Equals(item.Columns[c].Trim(), candidate.Columns[c].Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    colsMatch = false;
                    break;
                }
            }

            if (colsMatch && item.Rows.Count == candidate.Rows.Count)
                return true;
        }
        return false;
    }

    private static string InferTableTitle(StringBuilder proseSoFar, int index)
    {
        var current = proseSoFar.ToString().TrimEnd();
        if (!string.IsNullOrEmpty(current))
        {
            var prevLines = current.Split('\n');
            var last = prevLines[^1].Trim();
            if (last.EndsWith(':') && last.Length <= 64 && !last.Contains('\n'))
            {
                return last.TrimEnd(':').Trim();
            }
        }

        return index == 1 ? "Data Table" : $"Data Table {index}";
    }

    private static bool LooksLikeTableRow(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return false;

        var trimmed = line.Trim();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
            return false;

        // Require at least one unescaped pipe separating cells
        int pipeCount = 0;
        for (int i = 0; i < trimmed.Length; i++)
        {
            if (trimmed[i] == '|' && (i == 0 || trimmed[i - 1] != '\\'))
                pipeCount++;
        }
        return pipeCount >= 1 && (trimmed.Contains('|'));
    }

    private static bool IsSeparatorRow(string line, out int columnCount)
    {
        columnCount = 0;
        if (!LooksLikeTableRow(line))
            return false;

        var cells = SplitTableRow(line);
        if (cells.Count < 2)
            return false;

        foreach (var cell in cells)
        {
            var c = cell.Trim();
            if (!SeparatorCellRegex.IsMatch(c))
                return false;
        }

        columnCount = cells.Count;
        return true;
    }

    private static List<string> SplitTableRow(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.StartsWith('|'))
            trimmed = trimmed[1..];
        if (trimmed.EndsWith('|') && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            trimmed = trimmed[..^1];

        var cells = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (ch == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (ch == '|')
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static string CleanLineMarkdown(string line, bool inCodeFence)
    {
        if (inCodeFence)
            return line;

        var trimmed = line.TrimStart();
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
            return line;

        var headingMatch = HeadingRegex.Match(line);
        if (headingMatch.Success)
        {
            return CleanInlineMarkdown(headingMatch.Groups[1].Value);
        }

        if (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
        {
            var indentLen = line.Length - trimmed.Length;
            var indent = indentLen > 0 ? line[..indentLen] : string.Empty;
            return $"{indent}• {CleanInlineMarkdown(trimmed[2..])}";
        }

        return CleanInlineMarkdown(line);
    }

    private static string CleanInlineMarkdown(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        var s = text.Trim();
        s = MarkdownLinkRegex.Replace(s, "$1 ($2)");
        s = BoldRegex.Replace(s, m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        s = InlineCodeRegex.Replace(s, "$1");
        s = s.Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("<br/>", "\n", StringComparison.OrdinalIgnoreCase)
             .Replace("<br />", "\n", StringComparison.OrdinalIgnoreCase);
        return s;
    }
}

