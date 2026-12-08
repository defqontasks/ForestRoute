using System.Net;
using System.Text;
using System.Text.Json;

namespace ForestRoute.Core.Exporting;

public static class ReportExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Write completely before replacing a destination. Cancellation/failure preserves an existing file.
    /// Call from a worker: PDF layout and disk flushing are synchronous.</summary>
    public static async Task SaveAsync(string path, ExportReport report, ExportFormat format, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (!Enum.IsDefined(format)) throw new ArgumentOutOfRangeException(nameof(format));
        token.ThrowIfCancellationRequested();
        string destination = Path.GetFullPath(path);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                if (format == ExportFormat.Json)
                    await JsonSerializer.SerializeAsync(stream, report, JsonOptions, token).ConfigureAwait(false);
                else if (format == ExportFormat.Pdf)
                    PdfReportWriter.Write(stream, report, token);
                else
                {
                    // UTF-8 BOM lets spreadsheet applications detect Unicode CSV paths reliably.
                    await using var writer = new StreamWriter(stream, new UTF8Encoding(format == ExportFormat.Csv), 65536, leaveOpen: true);
                    if (format == ExportFormat.Csv) await CsvAsync(writer, report, token).ConfigureAwait(false);
                    else await HtmlAsync(writer, report, token).ConfigureAwait(false);
                    await writer.FlushAsync(token).ConfigureAwait(false);
                }
                await stream.FlushAsync(token).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private static string Csv(object? value)
    {
        string text = value is null ? "" : ExportReports.Text(value);
        // Keep arbitrary names/paths as text when opened in a spreadsheet. Numeric deltas stay numeric.
        if (value is string && text.TrimStart() is { Length: > 0 } trimmed &&
            ("=+-@".Contains(trimmed[0]) || text[0] is '\t' or '\r' or '\n')) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    private static async Task CsvAsync(StreamWriter writer, ExportReport report, CancellationToken token)
    {
        // One rectangular table: repeat metadata so every data row is portable on its own.
        var fields = report.Metadata.ToArray();
        string header = string.Join(",", new[] { "Report", "Notes", "Has data row" }
            .Concat(fields.Select(f => "Metadata: " + f.Key)).Concat(report.Columns).Select(Csv));
        await writer.WriteAsync((header + "\r\n").AsMemory(), token).ConfigureAwait(false);
        string prefix = string.Join(",", new object?[] { report.Title, report.Notes }
            .Select(Csv)) + ",";
        string metadata = string.Join(",", fields.Select(f => Csv(f.Value)));
        // Empty filtered views still have their metadata, totals and column schema.
        for (int i = 0; i < Math.Max(1, report.Rows.Count); i++)
        {
            token.ThrowIfCancellationRequested();
            var values = report.Rows.Count == 0 ? new object?[report.Columns.Count] : report.Rows[i];
            string line = prefix + Csv(report.Rows.Count > 0) + "," + metadata + "," + string.Join(",", values.Select(Csv)) + "\r\n";
            await writer.WriteAsync(line.AsMemory(), token).ConfigureAwait(false);
        }
    }

    private static string Html(object? value) => WebUtility.HtmlEncode(ExportReports.Text(value));

    private static async Task HtmlAsync(StreamWriter writer, ExportReport report, CancellationToken token)
    {
        await writer.WriteAsync(("<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'\">" +
            "<title>ForestRoute - " + Html(report.Title) + "</title><style>" +
            "body{margin:0;background:#091c16;color:#e4f1e8;font:15px 'Segoe UI',sans-serif}main{max-width:1500px;margin:auto;padding:32px}" +
            "h1{color:#9dddac;font-size:32px}h2{font-size:22px}dl{display:grid;grid-template-columns:minmax(180px,1fr) 3fr;gap:8px 24px;background:#143427;padding:24px;border-radius:12px}" +
            "dt{color:#b2ccb9}dd{margin:0;overflow-wrap:anywhere}.notes{padding:16px;border-left:4px solid #78bf85;line-height:1.6}.table{overflow-x:auto}" +
            "table{width:100%;border-collapse:collapse}th,td{text-align:left;padding:10px;border-bottom:1px solid #365e43;vertical-align:top;overflow-wrap:anywhere;min-width:80px}" +
            "th{background:#234b33;color:#deefd9}tr:nth-child(even){background:#102a20}td:first-child{min-width:240px}caption{text-align:left;padding:16px 0}" +
            "@media print{body{background:white;color:#162c20}main{padding:0}h1,dt{color:#245336}dl,th,tr:nth-child(even){background:#eff5ee;color:#162c20}" +
            ".table{overflow:visible}table{font-size:9px;table-layout:fixed}td:first-child{min-width:0}th,td{min-width:0;padding:4px}thead{display:table-header-group}}" +
            "</style></head><body><main><h1>ForestRoute</h1><h2>" + Html(report.Title) + "</h2><dl>").AsMemory(), token).ConfigureAwait(false);
        foreach (var item in report.Metadata)
            await writer.WriteAsync(($"<dt>{Html(item.Key)}</dt><dd>{Html(item.Value)}</dd>").AsMemory(), token).ConfigureAwait(false);
        await writer.WriteAsync(($"</dl><p class=\"notes\">{Html(report.Notes)}</p><div class=\"table\"><table><caption>{report.Rows.Count} exported rows. Sizes are exact bytes.</caption><thead><tr>" +
            string.Join("", report.Columns.Select(c => $"<th scope=\"col\">{Html(c)}</th>")) + "</tr></thead><tbody>").AsMemory(), token).ConfigureAwait(false);
        foreach (var row in report.Rows)
        {
            token.ThrowIfCancellationRequested();
            await writer.WriteAsync(("<tr>" + string.Join("", row.Select(v => $"<td>{Html(v)}</td>")) + "</tr>").AsMemory(), token).ConfigureAwait(false);
        }
        await writer.WriteAsync(("</tbody></table></div>" + (report.Rows.Count == 0 ? "<p>No rows match this view.</p>" : "") +
            "</main></body></html>").AsMemory(), token).ConfigureAwait(false);
    }
}
