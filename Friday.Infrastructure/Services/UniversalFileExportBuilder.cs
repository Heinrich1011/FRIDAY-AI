using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using A = DocumentFormat.OpenXml.Drawing;
using Colors = QuestPDF.Helpers.Colors;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace Friday.Infrastructure.Services;

public sealed record BuiltExportArtifact(
    string Format,
    string FileName,
    string ContentType,
    long SizeBytes);

public sealed record ExportContentPayload(
    string Format,
    string FileName,
    string Title,
    string Summary,
    string? Content,
    List<(string Label, string Value)> Kpis,
    List<string> Columns,
    List<List<string>> Rows,
    List<IcsCalendarItem> CalendarItems,
    DateTime GeneratedLocal,
    DateTime GeneratedUtc);

public sealed record IcsCalendarItem(
    string Title,
    string? Description,
    string? Location,
    DateTime StartUtc,
    DateTime? EndUtc,
    bool IsAllDay);

public static partial class UniversalFileExportBuilder
{
    private static readonly HashSet<string> BlockedBinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "exe", "dll", "so", "dylib", "msi", "com", "scr", "apk", "ipa", "jar", "class", "bin", "sys", "drv"
    };

    private static readonly Dictionary<string, string> FormatAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["excel"] = "xlsx",
        ["spreadsheet"] = "xlsx",
        ["xls"] = "xlsx",
        ["word"] = "docx",
        ["doc"] = "docx",
        ["powerpoint"] = "pptx",
        ["ppt"] = "pptx",
        ["slide"] = "pptx",
        ["slides"] = "pptx",
        ["presentation"] = "pptx",
        ["markdown"] = "md",
        ["text"] = "txt",
        ["plain"] = "txt",
        ["plaintext"] = "txt",
        ["webpage"] = "html",
        ["htm"] = "html",
        ["calendar"] = "ics",
        ["ical"] = "ics",
        ["icalendar"] = "ics",
        ["yml"] = "yaml",
        ["python"] = "py",
        ["csharp"] = "cs",
        ["javascript"] = "js",
        ["typescript"] = "ts",
        ["powershell"] = "ps1",
        ["shell"] = "sh",
        ["bash"] = "sh",
        ["archive"] = "zip"
    };

    private static readonly Dictionary<string, string> MimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["pdf"] = "application/pdf",
        ["docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ["xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ["pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        ["csv"] = "text/csv; charset=utf-8",
        ["tsv"] = "text/tab-separated-values; charset=utf-8",
        ["json"] = "application/json; charset=utf-8",
        ["xml"] = "application/xml; charset=utf-8",
        ["yaml"] = "application/x-yaml; charset=utf-8",
        ["md"] = "text/markdown; charset=utf-8",
        ["txt"] = "text/plain; charset=utf-8",
        ["html"] = "text/html; charset=utf-8",
        ["rtf"] = "application/rtf",
        ["ics"] = "text/calendar; charset=utf-8",
        ["svg"] = "image/svg+xml; charset=utf-8",
        ["sql"] = "application/sql; charset=utf-8",
        ["zip"] = "application/zip",
        ["py"] = "text/x-python; charset=utf-8",
        ["cs"] = "text/x-csharp; charset=utf-8",
        ["js"] = "application/javascript; charset=utf-8",
        ["ts"] = "application/typescript; charset=utf-8",
        ["css"] = "text/css; charset=utf-8",
        ["sh"] = "application/x-sh; charset=utf-8",
        ["ps1"] = "text/plain; charset=utf-8"
    };

    static UniversalFileExportBuilder()
    {
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static string NormalizeFormat(string? rawFormat, string? fileName = null)
    {
        var candidate = (rawFormat ?? string.Empty).Trim().TrimStart('.');
        if (string.IsNullOrWhiteSpace(candidate) && !string.IsNullOrWhiteSpace(fileName))
        {
            var ext = Path.GetExtension(fileName.Trim()).TrimStart('.');
            candidate = ext;
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            candidate = "txt";
        }

        if (FormatAliases.TryGetValue(candidate, out var mapped))
        {
            candidate = mapped;
        }

        candidate = candidate.ToLowerInvariant();
        if (!FormatSlugRegex().IsMatch(candidate))
        {
            throw new ArgumentException($"Unsupported or invalid file format '{rawFormat}'. Specify an alphanumeric extension like pdf, docx, xlsx, pptx, csv, json, md, txt, html, etc.");
        }

        if (BlockedBinaryExtensions.Contains(candidate))
        {
            throw new ArgumentException($"Executable binary format '.{candidate}' is blocked for safety. Use a safe document, data, archive, or source code extension instead.");
        }

        return candidate;
    }

    public static string ResolveContentType(string format)
    {
        if (MimeTypes.TryGetValue(format, out var mime))
            return mime;
        return "text/plain; charset=utf-8";
    }

    public static string SanitizeFileName(string? desiredFileName, string? title, string format)
    {
        var baseName = Path.GetFileNameWithoutExtension((desiredFileName ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = (title ?? string.Empty).Trim();
        }
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "Friday-Export";
        }

        baseName = InvalidFileCharsRegex().Replace(baseName, "-");
        baseName = Regex.Replace(baseName, @"-{2,}", "-").Trim('-', '_', '.', ' ');
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "Friday-Export";
        }

        if (baseName.Length > 80)
        {
            baseName = baseName[..80].Trim('-', '_', '.', ' ');
        }

        return $"{baseName}.{format}";
    }

    public static void TryHydrateTableFromContentIfNeeded(
        string? content,
        List<string> columns,
        List<List<string>> rows)
    {
        if (columns.Count > 0 || rows.Count > 0 || string.IsNullOrWhiteSpace(content))
            return;

        var lines = content.Replace("\r\n", "\n").Split('\n');
        bool inCodeFence = false;

        for (int i = 0; i < lines.Length - 1; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCodeFence = !inCodeFence;
                continue;
            }
            if (inCodeFence) continue;

            if (trimmed.Contains('|') && SeparatorLineRegex().IsMatch(lines[i + 1].Trim()))
            {
                var hdrs = SplitPipeLine(trimmed);
                if (hdrs.Count >= 2)
                {
                    columns.AddRange(hdrs);
                    int j = i + 2;
                    while (j < lines.Length && lines[j].Trim().Contains('|'))
                    {
                        var cells = SplitPipeLine(lines[j]);
                        while (cells.Count < hdrs.Count) cells.Add(string.Empty);
                        if (cells.Count > hdrs.Count) cells = cells.Take(hdrs.Count).ToList();
                        rows.Add(cells);
                        j++;
                    }
                    return;
                }
            }
        }
    }

    public static BuiltExportArtifact BuildToDirectory(string exportDirectory, ExportContentPayload payload)
    {
        Directory.CreateDirectory(exportDirectory);
        var fullPath = Path.Combine(exportDirectory, payload.FileName);

        switch (payload.Format)
        {
            case "pdf":
                BuildPdf(fullPath, payload);
                break;
            case "docx":
                BuildDocx(fullPath, payload);
                break;
            case "xlsx":
                BuildXlsx(fullPath, payload);
                break;
            case "pptx":
                BuildPptx(fullPath, payload);
                break;
            case "csv":
                File.WriteAllText(fullPath, BuildDelimited(payload, ","), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                break;
            case "tsv":
                File.WriteAllText(fullPath, BuildDelimited(payload, "\t"), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                break;
            case "json":
                File.WriteAllText(fullPath, BuildJson(payload), new UTF8Encoding(false));
                break;
            case "xml":
                File.WriteAllText(fullPath, BuildXml(payload), new UTF8Encoding(false));
                break;
            case "yaml":
                File.WriteAllText(fullPath, BuildYaml(payload), new UTF8Encoding(false));
                break;
            case "html":
                File.WriteAllText(fullPath, BuildHtml(payload), new UTF8Encoding(false));
                break;
            case "md":
                File.WriteAllText(fullPath, BuildMarkdown(payload), new UTF8Encoding(false));
                break;
            case "rtf":
                File.WriteAllText(fullPath, BuildRtf(payload), Encoding.ASCII);
                break;
            case "ics":
                File.WriteAllText(fullPath, BuildIcs(payload), new UTF8Encoding(false));
                break;
            case "svg":
                File.WriteAllText(fullPath, BuildSvg(payload), new UTF8Encoding(false));
                break;
            case "zip":
                BuildZip(fullPath, payload);
                break;
            default:
                File.WriteAllText(fullPath, BuildPlainOrCodeText(payload), new UTF8Encoding(false));
                break;
        }

        var size = new FileInfo(fullPath).Length;
        return new BuiltExportArtifact(
            payload.Format,
            payload.FileName,
            ResolveContentType(payload.Format),
            size);
    }

    private static void BuildPdf(string filePath, ExportContentPayload payload)
    {
        var title = StripInvalidXmlChars(payload.Title);
        var summary = StripInvalidXmlChars(payload.Summary);

        QuestPDF.Fluent.Document.Create(container =>
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(x => x.FontSize(10).FontColor(Colors.Grey.Darken4));

                page.Header().Column(col =>
                {
                    col.Item().Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("FRIDAY — Personal AI Life Assistant").FontSize(9).SemiBold().FontColor(Colors.Indigo.Medium);
                            c.Item().Text(title).FontSize(18).Bold().FontColor(Colors.Grey.Darken4);
                        });
                        row.ConstantItem(140).AlignRight().Text($"Generated: {payload.GeneratedLocal:yyyy-MM-dd HH:mm}").FontSize(8).FontColor(Colors.Grey.Darken1);
                    });
                    col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                });

                page.Content().PaddingVertical(14).Column(col =>
                {
                    col.Spacing(10);

                    if (!string.IsNullOrWhiteSpace(summary))
                    {
                        col.Item().Background(Colors.Grey.Lighten4).Padding(10).Text(summary).FontSize(10);
                    }

                    if (payload.Kpis.Count > 0)
                    {
                        col.Item().Row(row =>
                        {
                            row.Spacing(8);
                            foreach (var kpi in payload.Kpis)
                            {
                                row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(8).Column(kc =>
                                {
                                    kc.Item().Text(StripInvalidXmlChars(kpi.Label)).FontSize(8).FontColor(Colors.Grey.Darken1);
                                    kc.Item().Text(StripInvalidXmlChars(kpi.Value)).FontSize(13).Bold().FontColor(Colors.Indigo.Darken2);
                                });
                            }
                        });
                    }

                    if (!string.IsNullOrWhiteSpace(payload.Content))
                    {
                        foreach (var block in ParseTextBlocks(payload.Content))
                        {
                            if (block.IsHeading)
                                col.Item().PaddingTop(4).Text(StripInvalidXmlChars(block.Text)).FontSize(12).Bold().FontColor(Colors.Indigo.Darken2);
                            else if (block.IsBullet)
                                col.Item().PaddingLeft(10).Text($"• {StripInvalidXmlChars(block.Text)}").FontSize(10);
                            else
                                col.Item().Text(StripInvalidXmlChars(block.Text)).FontSize(10);
                        }
                    }

                    if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
                    {
                        col.Item().PaddingTop(4).Table(table =>
                        {
                            table.ColumnsDefinition(cols =>
                            {
                                for (int i = 0; i < payload.Columns.Count; i++)
                                    cols.RelativeColumn();
                            });

                            table.Header(header =>
                            {
                                foreach (var h in payload.Columns)
                                {
                                    header.Cell().Background(Colors.Indigo.Darken2).Padding(6).Text(StripInvalidXmlChars(h)).FontSize(9).SemiBold().FontColor(Colors.White);
                                }
                            });

                            for (int r = 0; r < payload.Rows.Count; r++)
                            {
                                var bg = r % 2 == 0 ? Colors.White : Colors.Grey.Lighten5;
                                for (int c = 0; c < payload.Columns.Count; c++)
                                {
                                    var val = c < payload.Rows[r].Count ? payload.Rows[r][c] : "-";
                                    table.Cell().Background(bg).BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten3).Padding(5).Text(StripInvalidXmlChars(val ?? "-")).FontSize(9);
                                }
                            }
                        });
                    }
                });

                page.Footer().AlignCenter().Text(x =>
                {
                    x.Span("FRIDAY AI Export | Page ").FontSize(8).FontColor(Colors.Grey.Darken1);
                    x.CurrentPageNumber().FontSize(8);
                    x.Span(" of ").FontSize(8);
                    x.TotalPages().FontSize(8);
                });
            });
        }).GeneratePdf(filePath);
    }

    private static void BuildDocx(string filePath, ExportContentPayload payload)
    {
        using var wordDoc = WordprocessingDocument.Create(filePath, WordprocessingDocumentType.Document);
        var mainPart = wordDoc.AddMainDocumentPart();
        mainPart.Document = new W.Document();
        var body = mainPart.Document.AppendChild(new W.Body());

        AddWordParagraph(body, "FRIDAY — Personal AI Life Assistant", bold: true, fontSizeHalfPts: "20", hexColor: "4F46E5");
        AddWordParagraph(body, StripInvalidXmlChars(payload.Title), bold: true, fontSizeHalfPts: "32", hexColor: "111827");
        AddWordParagraph(body, $"Generated on {payload.GeneratedLocal:yyyy-MM-dd HH:mm}", bold: false, fontSizeHalfPts: "18", hexColor: "6B7280");

        if (!string.IsNullOrWhiteSpace(payload.Summary))
            AddWordParagraph(body, StripInvalidXmlChars(payload.Summary), bold: false, fontSizeHalfPts: "22", hexColor: "1F2937");

        if (payload.Kpis.Count > 0)
        {
            var kpiLine = string.Join("   |   ", payload.Kpis.Select(k => $"{StripInvalidXmlChars(k.Label)}: {StripInvalidXmlChars(k.Value)}"));
            AddWordParagraph(body, kpiLine, bold: true, fontSizeHalfPts: "20", hexColor: "312E81");
        }

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            foreach (var block in ParseTextBlocks(payload.Content))
            {
                if (block.IsHeading)
                    AddWordParagraph(body, StripInvalidXmlChars(block.Text), bold: true, fontSizeHalfPts: "26", hexColor: "1E3A8A");
                else if (block.IsBullet)
                    AddWordParagraph(body, $"• {StripInvalidXmlChars(block.Text)}", bold: false, fontSizeHalfPts: "21", hexColor: "1F2937");
                else
                    AddWordParagraph(body, StripInvalidXmlChars(block.Text), bold: false, fontSizeHalfPts: "21", hexColor: "1F2937");
            }
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            var table = new W.Table();
            var tblProps = new W.TableProperties(
                new W.TableBorders(
                    new W.TopBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "D1D5DB" },
                    new W.BottomBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "D1D5DB" },
                    new W.LeftBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "D1D5DB" },
                    new W.RightBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "D1D5DB" },
                    new W.InsideHorizontalBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "E5E7EB" },
                    new W.InsideVerticalBorder { Val = new EnumValue<W.BorderValues>(W.BorderValues.Single), Size = 4, Color = "E5E7EB" }
                ));
            table.AppendChild(tblProps);

            var headerRow = new W.TableRow();
            foreach (var h in payload.Columns)
            {
                headerRow.Append(CreateWordCell(StripInvalidXmlChars(h), bold: true));
            }
            table.Append(headerRow);

            foreach (var r in payload.Rows)
            {
                var tr = new W.TableRow();
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var val = c < r.Count ? r[c] : "-";
                    tr.Append(CreateWordCell(StripInvalidXmlChars(val ?? "-"), bold: false));
                }
                table.Append(tr);
            }

            body.Append(table);
        }

        mainPart.Document.Save();
    }

    private static void AddWordParagraph(W.Body body, string text, bool bold, string fontSizeHalfPts, string hexColor)
    {
        var runProps = new W.RunProperties(
            new W.FontSize { Val = fontSizeHalfPts },
            new W.Color { Val = hexColor });
        if (bold) runProps.Append(new W.Bold());

        var run = new W.Run(runProps, new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        body.AppendChild(new W.Paragraph(run));
    }

    private static W.TableCell CreateWordCell(string text, bool bold)
    {
        var runProps = new W.RunProperties(new W.FontSize { Val = "18" });
        if (bold) runProps.Append(new W.Bold());
        var run = new W.Run(runProps, new W.Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return new W.TableCell(new W.Paragraph(run));
    }

    private static void BuildXlsx(string filePath, ExportContentPayload payload)
    {
        using var document = SpreadsheetDocument.Create(filePath, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook();

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData();
        worksheetPart.Worksheet = new Worksheet(sheetData);

        var sheets = workbookPart.Workbook.AppendChild(new Sheets());
        var sheetName = Regex.Replace(StripInvalidXmlChars(payload.Title), @"[\[\]\*:/\\?]", " ").Trim();
        if (string.IsNullOrWhiteSpace(sheetName)) sheetName = "Export";
        if (sheetName.Length > 31) sheetName = sheetName[..31].Trim();

        sheets.Append(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1U,
            Name = sheetName
        });

        uint rowIndex = 1;
        if (payload.Columns.Count > 0)
        {
            var headerRow = new Row { RowIndex = rowIndex };
            for (int c = 0; c < payload.Columns.Count; c++)
            {
                headerRow.Append(CreateExcelCell(c, rowIndex, payload.Columns[c], preferNumeric: false));
            }
            sheetData.Append(headerRow);
            rowIndex++;

            foreach (var dataRow in payload.Rows)
            {
                var xlRow = new Row { RowIndex = rowIndex };
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var val = c < dataRow.Count ? dataRow[c] : string.Empty;
                    xlRow.Append(CreateExcelCell(c, rowIndex, val, preferNumeric: true));
                }
                sheetData.Append(xlRow);
                rowIndex++;
            }
        }
        else
        {
            var titleRow = new Row { RowIndex = rowIndex++ };
            titleRow.Append(CreateExcelCell(0, titleRow.RowIndex.Value, payload.Title, preferNumeric: false));
            sheetData.Append(titleRow);

            if (!string.IsNullOrWhiteSpace(payload.Summary))
            {
                var summaryRow = new Row { RowIndex = rowIndex++ };
                summaryRow.Append(CreateExcelCell(0, summaryRow.RowIndex.Value, payload.Summary, preferNumeric: false));
                sheetData.Append(summaryRow);
            }

            if (!string.IsNullOrWhiteSpace(payload.Content))
            {
                foreach (var line in payload.Content.Replace("\r\n", "\n").Split('\n'))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var lineRow = new Row { RowIndex = rowIndex++ };
                    lineRow.Append(CreateExcelCell(0, lineRow.RowIndex.Value, line.Trim(), preferNumeric: false));
                    sheetData.Append(lineRow);
                }
            }
        }

        workbookPart.Workbook.Save();
    }

    private static Cell CreateExcelCell(int colIdx, uint rowIdx, string? rawVal, bool preferNumeric)
    {
        var clean = StripInvalidXmlChars(rawVal ?? string.Empty);
        var cellRef = $"{ColumnIndexToLetter(colIdx)}{rowIdx}";

        if (preferNumeric && IsCleanSpreadsheetNumber(clean))
        {
            return new Cell
            {
                CellReference = cellRef,
                DataType = CellValues.Number,
                CellValue = new CellValue(clean)
            };
        }

        return new Cell
        {
            CellReference = cellRef,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(clean) { Space = SpaceProcessingModeValues.Preserve })
        };
    }

    private static bool IsCleanSpreadsheetNumber(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Length > 15)
            return false;
        if (s.StartsWith('0') && s.Length > 1 && char.IsDigit(s[1]))
            return false;
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out _);
    }

    private static string ColumnIndexToLetter(int index)
    {
        var sb = new StringBuilder();
        int n = index + 1;
        while (n > 0)
        {
            int rem = (n - 1) % 26;
            sb.Insert(0, (char)('A' + rem));
            n = (n - 1) / 26;
        }
        return sb.ToString();
    }

    private static void BuildPptx(string filePath, ExportContentPayload payload)
    {
        using var presentationDoc = PresentationDocument.Create(filePath, PresentationDocumentType.Presentation);
        var presentationPart = presentationDoc.AddPresentationPart();
        presentationPart.Presentation = new P.Presentation
        {
            SlideSize = new P.SlideSize { Cx = 12192000, Cy = 6858000, Type = P.SlideSizeValues.Screen16x9 },
            NotesSize = new P.NotesSize { Cx = 6858000, Cy = 9144000 }
        };

        var slideMasterPart = presentationPart.AddNewPart<SlideMasterPart>();
        var slideLayoutPart = slideMasterPart.AddNewPart<SlideLayoutPart>();
        var themePart = slideMasterPart.AddNewPart<ThemePart>();

        themePart.Theme = BuildMinimalPptxTheme();
        slideLayoutPart.SlideLayout = new P.SlideLayout(
            new P.CommonSlideData(BuildEmptyShapeTree()),
            new P.ColorMapOverride(new A.MasterColorMapping()))
        { Type = P.SlideLayoutValues.Blank };

        slideMasterPart.SlideMaster = new P.SlideMaster(
            new P.CommonSlideData(BuildEmptyShapeTree()),
            new P.ColorMap
            {
                Background1 = A.ColorSchemeIndexValues.Light1,
                Text1 = A.ColorSchemeIndexValues.Dark1,
                Background2 = A.ColorSchemeIndexValues.Light2,
                Text2 = A.ColorSchemeIndexValues.Dark2,
                Accent1 = A.ColorSchemeIndexValues.Accent1,
                Accent2 = A.ColorSchemeIndexValues.Accent2,
                Accent3 = A.ColorSchemeIndexValues.Accent3,
                Accent4 = A.ColorSchemeIndexValues.Accent4,
                Accent5 = A.ColorSchemeIndexValues.Accent5,
                Accent6 = A.ColorSchemeIndexValues.Accent6,
                Hyperlink = A.ColorSchemeIndexValues.Hyperlink,
                FollowedHyperlink = A.ColorSchemeIndexValues.FollowedHyperlink
            },
            new P.SlideLayoutIdList(new P.SlideLayoutId { Id = 2147483649U, RelationshipId = slideMasterPart.GetIdOfPart(slideLayoutPart) }));

        var slideMasterIdList = presentationPart.Presentation.AppendChild(new P.SlideMasterIdList());
        slideMasterIdList.Append(new P.SlideMasterId { Id = 2147483648U, RelationshipId = presentationPart.GetIdOfPart(slideMasterPart) });
        var slideIdList = presentationPart.Presentation.AppendChild(new P.SlideIdList());

        var slidesContent = BuildPptxSlides(payload);
        uint nextSlideId = 256U;
        foreach (var (slideHeading, bullets) in slidesContent)
        {
            var slidePart = presentationPart.AddNewPart<SlidePart>();
            slidePart.AddPart(slideLayoutPart);

            var shapeTree = BuildEmptyShapeTree();
            shapeTree.Append(CreatePptxTextBox(2U, "SlideTitle", 685800L, 457200L, 10820400L, 1100000L, slideHeading, fontSizePt: 28, bold: true, hexColor: "1E3A8A"));

            var bodyLines = bullets.Count > 0 ? bullets : new List<string> { "Generated by FRIDAY Personal AI Assistant" };
            shapeTree.Append(CreatePptxBulletsBox(3U, "SlideBody", 685800L, 1750000L, 10820400L, 4500000L, bodyLines, fontSizePt: 18, hexColor: "1F2937"));

            slidePart.Slide = new P.Slide(new P.CommonSlideData(shapeTree));
            slideIdList.Append(new P.SlideId { Id = nextSlideId++, RelationshipId = presentationPart.GetIdOfPart(slidePart) });
        }

        presentationPart.Presentation.Save();
    }

    private static List<(string Heading, List<string> Bullets)> BuildPptxSlides(ExportContentPayload payload)
    {
        var slides = new List<(string Heading, List<string> Bullets)>();
        var introBullets = new List<string>();
        if (!string.IsNullOrWhiteSpace(payload.Summary))
            introBullets.Add(StripInvalidXmlChars(payload.Summary));
        foreach (var kpi in payload.Kpis)
            introBullets.Add($"{StripInvalidXmlChars(kpi.Label)}: {StripInvalidXmlChars(kpi.Value)}");
        introBullets.Add($"Generated {payload.GeneratedLocal:yyyy-MM-dd HH:mm}");
        slides.Add((StripInvalidXmlChars(payload.Title), introBullets));

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            string currentHeading = $"{StripInvalidXmlChars(payload.Title)} — Highlights";
            var currentBullets = new List<string>();

            foreach (var block in ParseTextBlocks(payload.Content))
            {
                if (block.IsHeading)
                {
                    if (currentBullets.Count > 0)
                    {
                        slides.Add((currentHeading, new List<string>(currentBullets)));
                        currentBullets.Clear();
                    }
                    currentHeading = StripInvalidXmlChars(block.Text);
                }
                else
                {
                    currentBullets.Add(StripInvalidXmlChars(block.Text));
                    if (currentBullets.Count >= 6)
                    {
                        slides.Add((currentHeading, new List<string>(currentBullets)));
                        currentBullets.Clear();
                    }
                }
            }

            if (currentBullets.Count > 0)
                slides.Add((currentHeading, currentBullets));
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            const int rowsPerSlide = 7;
            for (int offset = 0; offset < payload.Rows.Count; offset += rowsPerSlide)
            {
                var pageNum = (offset / rowsPerSlide) + 1;
                var totalPages = (int)Math.Ceiling(payload.Rows.Count / (double)rowsPerSlide);
                var slideHeading = totalPages > 1
                    ? $"{StripInvalidXmlChars(payload.Title)} — Data ({pageNum}/{totalPages})"
                    : $"{StripInvalidXmlChars(payload.Title)} — Data";

                var slideLines = new List<string>
                {
                    string.Join("  |  ", payload.Columns.Select(StripInvalidXmlChars))
                };

                foreach (var row in payload.Rows.Skip(offset).Take(rowsPerSlide))
                {
                    var formattedCells = payload.Columns.Select((_, c) => StripInvalidXmlChars(c < row.Count ? row[c] : "-"));
                    slideLines.Add(string.Join("  |  ", formattedCells));
                }

                slides.Add((slideHeading, slideLines));
            }
        }

        return slides;
    }

    private static P.ShapeTree BuildEmptyShapeTree() => new(
        new P.NonVisualGroupShapeProperties(
            new P.NonVisualDrawingProperties { Id = 1U, Name = "" },
            new P.NonVisualGroupShapeDrawingProperties(),
            new P.ApplicationNonVisualDrawingProperties()),
        new P.GroupShapeProperties(new A.TransformGroup()));

    private static P.Shape CreatePptxTextBox(uint id, string name, long x, long y, long cx, long cy, string text, int fontSizePt, bool bold, string hexColor)
    {
        return CreatePptxBulletsBox(id, name, x, y, cx, cy, new List<string> { text }, fontSizePt, hexColor, bold);
    }

    private static P.Shape CreatePptxBulletsBox(uint id, string name, long x, long y, long cx, long cy, List<string> lines, int fontSizePt, string hexColor, bool bold = false)
    {
        var textBody = new P.TextBody(new A.BodyProperties { Wrap = A.TextWrappingValues.Square }, new A.ListStyle());
        foreach (var line in lines)
        {
            var runProps = new A.RunProperties(
                new A.SolidFill(new A.RgbColorModelHex { Val = hexColor }))
            {
                Language = "en-US",
                FontSize = fontSizePt * 100,
                Bold = bold
            };
            textBody.Append(new A.Paragraph(new A.Run(runProps, new A.Text(StripInvalidXmlChars(line)))));
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(
                new P.NonVisualDrawingProperties { Id = id, Name = name },
                new P.NonVisualShapeDrawingProperties(new A.ShapeLocks { NoGrouping = true }),
                new P.ApplicationNonVisualDrawingProperties()),
            new P.ShapeProperties(
                new A.Transform2D(
                    new A.Offset { X = x, Y = y },
                    new A.Extents { Cx = cx, Cy = cy }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle }),
            textBody);
    }

    private static A.Theme BuildMinimalPptxTheme()
    {
        return new A.Theme(
            new A.ThemeElements(
                new A.ColorScheme(
                    new A.Dark1Color(new A.SystemColor { Val = A.SystemColorValues.WindowText, LastColor = "000000" }),
                    new A.Light1Color(new A.SystemColor { Val = A.SystemColorValues.Window, LastColor = "FFFFFF" }),
                    new A.Dark2Color(new A.RgbColorModelHex { Val = "1E293B" }),
                    new A.Light2Color(new A.RgbColorModelHex { Val = "F1F5F9" }),
                    new A.Accent1Color(new A.RgbColorModelHex { Val = "4F46E5" }),
                    new A.Accent2Color(new A.RgbColorModelHex { Val = "0891B2" }),
                    new A.Accent3Color(new A.RgbColorModelHex { Val = "10B981" }),
                    new A.Accent4Color(new A.RgbColorModelHex { Val = "F59E0B" }),
                    new A.Accent5Color(new A.RgbColorModelHex { Val = "6366F1" }),
                    new A.Accent6Color(new A.RgbColorModelHex { Val = "EC4899" }),
                    new A.Hyperlink(new A.RgbColorModelHex { Val = "0284C7" }),
                    new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = "7C3AED" }))
                { Name = "FRIDAY" },
                new A.FontScheme(
                    new A.MajorFont(new A.LatinFont { Typeface = "Calibri" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }),
                    new A.MinorFont(new A.LatinFont { Typeface = "Calibri" }, new A.EastAsianFont { Typeface = "" }, new A.ComplexScriptFont { Typeface = "" }))
                { Name = "FRIDAY" },
                new A.FormatScheme(
                    new A.FillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })),
                    new A.LineStyleList(new A.Outline(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })) { Width = 9525 }),
                    new A.EffectStyleList(new A.EffectStyle(new A.EffectList())),
                    new A.BackgroundFillStyleList(new A.SolidFill(new A.SchemeColor { Val = A.SchemeColorValues.PhColor })))
                { Name = "FRIDAY" }))
        { Name = "FRIDAY" };
    }

    private static string BuildDelimited(ExportContentPayload payload, string separator)
    {
        var sb = new StringBuilder();
        if (payload.Columns.Count > 0)
        {
            sb.AppendLine(string.Join(separator, payload.Columns.Select(c => EscapeDelimitedCell(c, separator))));
            foreach (var row in payload.Rows)
            {
                var padded = payload.Columns.Select((_, i) => EscapeDelimitedCell(i < row.Count ? row[i] : string.Empty, separator));
                sb.AppendLine(string.Join(separator, padded));
            }
            return sb.ToString();
        }

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            return payload.Content.TrimEnd() + Environment.NewLine;
        }

        sb.AppendLine(EscapeDelimitedCell("Section", separator) + separator + EscapeDelimitedCell("Details", separator));
        sb.AppendLine(EscapeDelimitedCell("Title", separator) + separator + EscapeDelimitedCell(payload.Title, separator));
        if (!string.IsNullOrWhiteSpace(payload.Summary))
            sb.AppendLine(EscapeDelimitedCell("Summary", separator) + separator + EscapeDelimitedCell(payload.Summary, separator));
        return sb.ToString();
    }

    private static string EscapeDelimitedCell(string? value, string separator)
    {
        var s = value ?? string.Empty;
        if (separator == "\t")
        {
            return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        if (s.Contains('"') || s.Contains(',') || s.Contains('\n') || s.Contains('\r'))
        {
            return $"\"{s.Replace("\"", "\"\"")}\"";
        }
        return s;
    }

    private static string BuildJson(ExportContentPayload payload)
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            var records = new List<Dictionary<string, string>>(payload.Rows.Count);
            foreach (var row in payload.Rows)
            {
                var obj = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var key = string.IsNullOrWhiteSpace(payload.Columns[c]) ? $"column_{c + 1}" : payload.Columns[c].Trim();
                    obj[key] = c < row.Count ? row[c] : string.Empty;
                }
                records.Add(obj);
            }

            return JsonSerializer.Serialize(new
            {
                title = payload.Title,
                summary = payload.Summary,
                generatedAtUtc = payload.GeneratedUtc,
                records
            }, opts);
        }

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            var trimmed = payload.Content.Trim();
            if ((trimmed.StartsWith('{') && trimmed.EndsWith('}')) || (trimmed.StartsWith('[') && trimmed.EndsWith(']')))
            {
                try
                {
                    using var doc = JsonDocument.Parse(trimmed);
                    return JsonSerializer.Serialize(doc.RootElement, opts);
                }
                catch
                {
                    // Fall through to structured envelope when content isn't strict JSON
                }
            }
        }

        return JsonSerializer.Serialize(new
        {
            title = payload.Title,
            summary = payload.Summary,
            content = payload.Content ?? string.Empty,
            generatedAtUtc = payload.GeneratedUtc
        }, opts);
    }

    private static string BuildXml(ExportContentPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            var trimmed = payload.Content.Trim();
            if (trimmed.StartsWith('<'))
            {
                try
                {
                    var parsed = XDocument.Parse(trimmed);
                    return parsed.ToString();
                }
                catch
                {
                    // Fall through to structured XML document
                }
            }
        }

        var root = new XElement("FridayExport",
            new XAttribute("title", StripInvalidXmlChars(payload.Title)),
            new XAttribute("generatedAtUtc", payload.GeneratedUtc.ToString("O")),
            new XElement("Summary", StripInvalidXmlChars(payload.Summary)));

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            root.Add(new XElement("Content", StripInvalidXmlChars(payload.Content)));
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            var recordsEl = new XElement("Records");
            foreach (var row in payload.Rows)
            {
                var recordEl = new XElement("Record");
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var elemName = SanitizeXmlElementName(payload.Columns[c], c + 1);
                    var val = c < row.Count ? row[c] : string.Empty;
                    recordEl.Add(new XElement(elemName, StripInvalidXmlChars(val)));
                }
                recordsEl.Add(recordEl);
            }
            root.Add(recordsEl);
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", "yes"), root).ToString();
    }

    private static string BuildYaml(ExportContentPayload payload)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"title: {EscapeYaml(payload.Title)}");
        sb.AppendLine($"generatedAtUtc: \"{payload.GeneratedUtc:O}\"");
        if (!string.IsNullOrWhiteSpace(payload.Summary))
            sb.AppendLine($"summary: {EscapeYaml(payload.Summary)}");

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            sb.AppendLine("records:");
            foreach (var row in payload.Rows)
            {
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var prefix = c == 0 ? "  - " : "    ";
                    var key = string.IsNullOrWhiteSpace(payload.Columns[c]) ? $"column_{c + 1}" : payload.Columns[c].Trim();
                    var val = c < row.Count ? row[c] : string.Empty;
                    sb.AppendLine($"{prefix}{key}: {EscapeYaml(val)}");
                }
            }
        }
        else if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            sb.AppendLine("content: |");
            foreach (var line in payload.Content.Replace("\r\n", "\n").Split('\n'))
            {
                sb.AppendLine($"  {line}");
            }
        }

        return sb.ToString();
    }

    private static string EscapeYaml(string? value)
    {
        var escaped = (value ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");
        return $"\"{escaped}\"";
    }

    private static string BuildHtml(ExportContentPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            var trimmed = payload.Content.Trim();
            if (trimmed.Contains("<html", StringComparison.OrdinalIgnoreCase)
                || trimmed.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"en\">");
        sb.AppendLine("<head>");
        sb.AppendLine("  <meta charset=\"utf-8\" />");
        sb.AppendLine("  <meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\" />");
        sb.AppendLine($"  <title>{HtmlEncode(payload.Title)}</title>");
        sb.AppendLine("  <style>");
        sb.AppendLine("    body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif; margin: 2rem auto; max-width: 960px; padding: 0 1.25rem; color: #0f172a; background: #f8fafc; line-height: 1.6; }");
        sb.AppendLine("    header { border-bottom: 2px solid #e2e8f0; padding-bottom: 1rem; margin-bottom: 1.5rem; }");
        sb.AppendLine("    .brand { color: #0891b2; font-size: 0.85rem; font-weight: 700; letter-spacing: 0.06em; text-transform: uppercase; }");
        sb.AppendLine("    h1 { margin: 0.25rem 0 0.35rem; font-size: 1.75rem; }");
        sb.AppendLine("    .meta { color: #475569; font-size: 0.85rem; }");
        sb.AppendLine("    .summary { background: #ffffff; border: 1px solid #cbd5e1; border-radius: 10px; padding: 0.9rem 1.1rem; margin-bottom: 1.25rem; }");
        sb.AppendLine("    table { width: 100%; border-collapse: collapse; background: #ffffff; border-radius: 10px; overflow: hidden; border: 1px solid #cbd5e1; margin-top: 1rem; }");
        sb.AppendLine("    th { background: #1e3a8a; color: #ffffff; text-align: left; padding: 0.65rem 0.85rem; font-size: 0.85rem; }");
        sb.AppendLine("    td { padding: 0.6rem 0.85rem; border-top: 1px solid #e2e8f0; font-size: 0.9rem; }");
        sb.AppendLine("    tr:nth-child(even) td { background: #f8fafc; }");
        sb.AppendLine("  </style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("  <header>");
        sb.AppendLine("    <div class=\"brand\">FRIDAY AI Export</div>");
        sb.AppendLine($"    <h1>{HtmlEncode(payload.Title)}</h1>");
        sb.AppendLine($"    <div class=\"meta\">Generated on {payload.GeneratedLocal:yyyy-MM-dd HH:mm}</div>");
        sb.AppendLine("  </header>");

        if (!string.IsNullOrWhiteSpace(payload.Summary))
            sb.AppendLine($"  <div class=\"summary\">{HtmlEncode(payload.Summary)}</div>");

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            foreach (var block in ParseTextBlocks(payload.Content))
            {
                if (block.IsHeading)
                    sb.AppendLine($"  <h2>{HtmlEncode(block.Text)}</h2>");
                else if (block.IsBullet)
                    sb.AppendLine($"  <p>&bull; {HtmlEncode(block.Text)}</p>");
                else
                    sb.AppendLine($"  <p>{HtmlEncode(block.Text)}</p>");
            }
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            sb.AppendLine("  <table><thead><tr>");
            foreach (var col in payload.Columns)
                sb.AppendLine($"    <th>{HtmlEncode(col)}</th>");
            sb.AppendLine("  </tr></thead><tbody>");
            foreach (var row in payload.Rows)
            {
                sb.AppendLine("  <tr>");
                for (int c = 0; c < payload.Columns.Count; c++)
                {
                    var val = c < row.Count ? row[c] : string.Empty;
                    sb.AppendLine($"    <td>{HtmlEncode(val)}</td>");
                }
                sb.AppendLine("  </tr>");
            }
            sb.AppendLine("  </tbody></table>");
        }

        sb.AppendLine("</body>");
        sb.AppendLine("</html>");
        return sb.ToString();
    }

    private static string BuildMarkdown(ExportContentPayload payload)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {payload.Title}");
        sb.AppendLine();
        sb.AppendLine($"_Generated on {payload.GeneratedLocal:yyyy-MM-dd HH:mm} by FRIDAY AI_");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(payload.Summary))
        {
            sb.AppendLine($"> {payload.Summary}");
            sb.AppendLine();
        }

        if (payload.Kpis.Count > 0)
        {
            sb.AppendLine(string.Join(" | ", payload.Kpis.Select(k => $"**{k.Label}:** {k.Value}")));
            sb.AppendLine();
        }

        bool contentAlreadyHasPipeTable = false;
        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            sb.AppendLine(payload.Content.Trim());
            sb.AppendLine();
            contentAlreadyHasPipeTable = payload.Content.Contains('|') && SeparatorLineRegex().IsMatch(payload.Content);
        }

        if (!contentAlreadyHasPipeTable && payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            sb.AppendLine("| " + string.Join(" | ", payload.Columns.Select(c => c.Replace("|", "\\|"))) + " |");
            sb.AppendLine("| " + string.Join(" | ", payload.Columns.Select(_ => "---")) + " |");
            foreach (var row in payload.Rows)
            {
                var cells = payload.Columns.Select((_, c) => (c < row.Count ? row[c] : string.Empty).Replace("|", "\\|").Replace("\n", " "));
                sb.AppendLine("| " + string.Join(" | ", cells) + " |");
            }
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    private static string BuildRtf(ExportContentPayload payload)
    {
        var sb = new StringBuilder();
        sb.AppendLine(@"{\rtf1\ansi\deff0");
        sb.AppendLine(@"{\b\fs32 " + EscapeRtf(payload.Title) + @"}\par");
        sb.AppendLine(@"{\fs18 Generated " + EscapeRtf(payload.GeneratedLocal.ToString("yyyy-MM-dd HH:mm")) + @"}\par\par");

        if (!string.IsNullOrWhiteSpace(payload.Summary))
            sb.AppendLine(EscapeRtf(payload.Summary) + @"\par\par");

        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            foreach (var line in payload.Content.Replace("\r\n", "\n").Split('\n'))
            {
                sb.AppendLine(EscapeRtf(line) + @"\par");
            }
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            sb.AppendLine(@"\par{\b " + EscapeRtf(string.Join(" | ", payload.Columns)) + @"}\par");
            foreach (var row in payload.Rows)
            {
                var line = string.Join(" | ", payload.Columns.Select((_, c) => c < row.Count ? row[c] : string.Empty));
                sb.AppendLine(EscapeRtf(line) + @"\par");
            }
        }

        sb.Append('}');
        return sb.ToString();
    }

    private static string EscapeRtf(string? input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var sb = new StringBuilder(input.Length);
        foreach (char ch in input)
        {
            if (ch == '\\' || ch == '{' || ch == '}')
            {
                sb.Append('\\').Append(ch);
            }
            else if (ch >= 32 && ch <= 126)
            {
                sb.Append(ch);
            }
            else if (ch > 127)
            {
                sb.Append(@"\u").Append((short)ch).Append('?');
            }
        }
        return sb.ToString();
    }

    private static string BuildIcs(ExportContentPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Content)
            && payload.Content.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
        {
            return payload.Content.Trim();
        }

        var sb = new StringBuilder();
        sb.AppendLine("BEGIN:VCALENDAR");
        sb.AppendLine("VERSION:2.0");
        sb.AppendLine("PRODID:-//FRIDAY AI//Calendar Export//EN");
        sb.AppendLine("CALSCALE:GREGORIAN");

        if (payload.CalendarItems.Count > 0)
        {
            foreach (var ev in payload.CalendarItems)
            {
                AppendIcsEvent(sb, ev);
            }
        }
        else
        {
            var fallbackEnd = payload.GeneratedUtc.AddHours(1);
            AppendIcsEvent(sb, new IcsCalendarItem(
                payload.Title,
                string.IsNullOrWhiteSpace(payload.Content) ? payload.Summary : payload.Content,
                null,
                payload.GeneratedUtc,
                fallbackEnd,
                IsAllDay: false));
        }

        sb.AppendLine("END:VCALENDAR");
        return sb.ToString();
    }

    private static void AppendIcsEvent(StringBuilder sb, IcsCalendarItem ev)
    {
        sb.AppendLine("BEGIN:VEVENT");
        sb.AppendLine($"UID:{Guid.NewGuid():N}@friday.ai");
        sb.AppendLine($"DTSTAMP:{DateTime.UtcNow:yyyyMMdd'T'HHmmss'Z'}");
        if (ev.IsAllDay)
        {
            sb.AppendLine($"DTSTART;VALUE=DATE:{ev.StartUtc:yyyyMMdd}");
            sb.AppendLine($"DTEND;VALUE=DATE:{(ev.EndUtc ?? ev.StartUtc.AddDays(1)):yyyyMMdd}");
        }
        else
        {
            sb.AppendLine($"DTSTART:{ev.StartUtc:yyyyMMdd'T'HHmmss'Z'}");
            sb.AppendLine($"DTEND:{(ev.EndUtc ?? ev.StartUtc.AddHours(1)):yyyyMMdd'T'HHmmss'Z'}");
        }
        sb.AppendLine($"SUMMARY:{EscapeIcsText(ev.Title)}");
        if (!string.IsNullOrWhiteSpace(ev.Description))
            sb.AppendLine($"DESCRIPTION:{EscapeIcsText(ev.Description)}");
        if (!string.IsNullOrWhiteSpace(ev.Location))
            sb.AppendLine($"LOCATION:{EscapeIcsText(ev.Location)}");
        sb.AppendLine("END:VEVENT");
    }

    private static string EscapeIcsText(string? s)
        => (s ?? string.Empty)
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n");

    private static string BuildSvg(ExportContentPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Content)
            && payload.Content.Contains("<svg", StringComparison.OrdinalIgnoreCase))
        {
            return payload.Content.Trim();
        }

        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(payload.Summary))
            lines.Add(payload.Summary);
        foreach (var kpi in payload.Kpis)
            lines.Add($"{kpi.Label}: {kpi.Value}");
        if (!string.IsNullOrWhiteSpace(payload.Content))
            lines.AddRange(payload.Content.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).Take(8));

        var height = Math.Max(220, 120 + lines.Count * 28);
        var sb = new StringBuilder();
        sb.AppendLine($"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"820\" height=\"{height}\" viewBox=\"0 0 820 {height}\">");
        sb.AppendLine($"  <rect width=\"820\" height=\"{height}\" rx=\"16\" fill=\"#0b1120\" />");
        sb.AppendLine("  <text x=\"32\" y=\"42\" fill=\"#22d3ee\" font-family=\"Segoe UI, sans-serif\" font-size=\"13\" font-weight=\"bold\">FRIDAY AI EXPORT</text>");
        sb.AppendLine($"  <text x=\"32\" y=\"76\" fill=\"#f1f5f9\" font-family=\"Segoe UI, sans-serif\" font-size=\"22\" font-weight=\"bold\">{HtmlEncode(payload.Title)}</text>");
        int y = 114;
        foreach (var l in lines)
        {
            var clipped = l.Length > 92 ? l[..89] + "..." : l;
            sb.AppendLine($"  <text x=\"32\" y=\"{y}\" fill=\"#cbd5e1\" font-family=\"Segoe UI, sans-serif\" font-size=\"14\">{HtmlEncode(clipped)}</text>");
            y += 26;
        }
        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    private static void BuildZip(string filePath, ExportContentPayload payload)
    {
        var baseName = Path.GetFileNameWithoutExtension(payload.FileName);
        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);

        var mdEntry = archive.CreateEntry($"{baseName}.md", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(mdEntry.Open(), new UTF8Encoding(false)))
        {
            writer.Write(BuildMarkdown(payload));
        }

        var jsonEntry = archive.CreateEntry($"{baseName}.json", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(jsonEntry.Open(), new UTF8Encoding(false)))
        {
            writer.Write(BuildJson(payload));
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            var csvEntry = archive.CreateEntry($"{baseName}.csv", CompressionLevel.Optimal);
            using var writer = new StreamWriter(csvEntry.Open(), new UTF8Encoding(true));
            writer.Write(BuildDelimited(payload, ","));
        }
    }

    private static string BuildPlainOrCodeText(ExportContentPayload payload)
    {
        if (!string.IsNullOrWhiteSpace(payload.Content))
        {
            return payload.Content.TrimEnd() + Environment.NewLine;
        }

        var sb = new StringBuilder();
        sb.AppendLine(payload.Title);
        sb.AppendLine(new string('=', Math.Min(60, Math.Max(10, payload.Title.Length))));
        sb.AppendLine($"Generated: {payload.GeneratedLocal:yyyy-MM-dd HH:mm}");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(payload.Summary))
        {
            sb.AppendLine(payload.Summary);
            sb.AppendLine();
        }

        if (payload.Columns.Count > 0 && payload.Rows.Count > 0)
        {
            sb.AppendLine(string.Join(" | ", payload.Columns));
            sb.AppendLine(new string('-', 60));
            foreach (var row in payload.Rows)
            {
                sb.AppendLine(string.Join(" | ", payload.Columns.Select((_, c) => c < row.Count ? row[c] : "-")));
            }
        }

        return sb.ToString();
    }

    private static List<(bool IsHeading, bool IsBullet, string Text)> ParseTextBlocks(string raw)
    {
        var blocks = new List<(bool IsHeading, bool IsBullet, string Text)>();
        var lines = raw.Replace("\r\n", "\n").Split('\n');
        bool inCode = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed)) continue;

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inCode = !inCode;
                continue;
            }

            if (!inCode && trimmed.Contains('|') && i + 1 < lines.Length && SeparatorLineRegex().IsMatch(lines[i + 1].Trim()))
            {
                // Skip inline markdown table when rendered separately via structured table
                i += 2;
                while (i < lines.Length && lines[i].Trim().Contains('|')) i++;
                i--;
                continue;
            }

            if (!inCode && HeadingRegex().Match(trimmed) is { Success: true } hm)
            {
                blocks.Add((true, false, hm.Groups[1].Value.Trim()));
            }
            else if (!inCode && (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal)))
            {
                blocks.Add((false, true, CleanMarkdownMarkers(trimmed[2..])));
            }
            else
            {
                blocks.Add((false, false, inCode ? line : CleanMarkdownMarkers(trimmed)));
            }
        }

        return blocks;
    }

    private static string CleanMarkdownMarkers(string input)
        => input.Replace("**", "").Replace("__", "").Replace("`", "");

    private static List<string> SplitPipeLine(string line)
    {
        var t = line.Trim();
        if (t.StartsWith('|')) t = t[1..];
        if (t.EndsWith('|')) t = t[..^1];
        return t.Split('|').Select(c => CleanMarkdownMarkers(c.Trim())).ToList();
    }

    private static string StripInvalidXmlChars(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return InvalidXmlCharsRegex().Replace(text, string.Empty);
    }

    private static string SanitizeXmlElementName(string? colName, int fallbackIndex)
    {
        var clean = Regex.Replace((colName ?? string.Empty).Trim(), @"[^A-Za-z0-9_]", "_");
        if (string.IsNullOrWhiteSpace(clean) || char.IsDigit(clean[0]))
            clean = $"Field_{clean}".TrimEnd('_');
        return string.IsNullOrWhiteSpace(clean) ? $"Field_{fallbackIndex}" : clean;
    }

    private static string HtmlEncode(string? s)
        => System.Net.WebUtility.HtmlEncode(s ?? string.Empty);

    [GeneratedRegex(@"^[a-z0-9]{1,12}$", RegexOptions.CultureInvariant)]
    private static partial Regex FormatSlugRegex();

    [GeneratedRegex(@"[<>:""/\\|?*\x00-\x1F]", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidFileCharsRegex();

    [GeneratedRegex(@"[\x00-\x08\x0B\x0C\x0E-\x1F\uFFFE\uFFFF]", RegexOptions.CultureInvariant)]
    private static partial Regex InvalidXmlCharsRegex();

    [GeneratedRegex(@"^\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)+\|?$", RegexOptions.CultureInvariant)]
    private static partial Regex SeparatorLineRegex();

    [GeneratedRegex(@"^#{1,6}\s+(.+?)\s*#*$", RegexOptions.CultureInvariant)]
    private static partial Regex HeadingRegex();
}
