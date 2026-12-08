using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace ForestRoute.Core.Exporting;

internal static class PdfReportWriter
{
    static PdfReportWriter()
    {
        // Personal-project use. See README for the dependency's license selection guide.
        QuestPDF.Settings.License = LicenseType.Community;
    }

    public static void Write(Stream stream, ExportReport report, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Document.Create(document => document.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(32);
            page.DefaultTextStyle(style => style.FontSize(9).FontColor("#173523"));
            page.Header().PaddingBottom(14).BorderBottom(2).BorderColor("#3F784E").PaddingBottom(10)
                .Text($"ForestRoute | {report.Title}").FontSize(20).SemiBold().FontColor("#285C39");
            page.Content().Column(column =>
            {
                column.Spacing(12);
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns => { columns.RelativeColumn(2); columns.RelativeColumn(3); });
                    foreach (var item in report.Metadata)
                    {
                        token.ThrowIfCancellationRequested();
                        table.Cell().Background("#EFF5EE").Padding(5).Text(item.Key).SemiBold();
                        table.Cell().Padding(5).Text(Wrap(ExportReports.Text(item.Value)));
                    }
                });
                column.Item().Background("#EFF5EE").Padding(10).Text(report.Notes);
                column.Item().Text($"{report.Rows.Count} exported rows | All sizes are exact bytes").SemiBold();
                if (report.Rows.Count == 0) column.Item().Text("No rows match this view.");
                column.Item().Table(table =>
                {
                    table.ColumnsDefinition(columns => { columns.RelativeColumn(3); columns.RelativeColumn(2); });
                    table.Header(header =>
                    {
                        header.Cell().Background("#285C39").Padding(7).Text(report.Columns[0]).FontColor(Colors.White).SemiBold();
                        header.Cell().Background("#285C39").Padding(7).Text("Details").FontColor(Colors.White).SemiBold();
                    });
                    foreach (var row in report.Rows)
                    {
                        token.ThrowIfCancellationRequested();
                        // Keep a normal row's path and details together. Oversized paths can
                        // still flow across pages after starting on a fresh page.
                        table.Cell().ColumnSpan(2).PreventPageBreak().BorderBottom(0.5f).BorderColor("#C8DCC9").Row(cells =>
                        {
                            cells.RelativeItem(3).Padding(7).Text(Wrap(ExportReports.Text(row[0])));
                            cells.RelativeItem(2).Padding(7).Column(details =>
                            {
                                for (int i = 1; i < report.Columns.Count; i++)
                                    details.Item().Text(Wrap(report.Columns[i] + ": " + ExportReports.Text(row[i])));
                            });
                        });
                    }
                });
            });
            page.Footer().PaddingTop(10).AlignRight().Text(text =>
            {
                text.Span("ForestRoute | "); text.CurrentPageNumber(); text.Span(" / "); text.TotalPages();
            });
        })).WithMetadata(new DocumentMetadata { Title = $"ForestRoute - {report.Title}", Author = "ForestRoute" }).GeneratePdf(stream);
        token.ThrowIfCancellationRequested();
    }

    // Break opportunities avoid clipping unbroken filenames; exported CSV/JSON keep exact text.
    private static string Wrap(string text) => string.Join("\u200B",
        text.EnumerateRunes().Chunk(32).Select(chunk => string.Concat(chunk.Select(rune => rune.ToString()))));
}
