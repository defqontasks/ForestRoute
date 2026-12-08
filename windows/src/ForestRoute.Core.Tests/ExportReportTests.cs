using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using ForestRoute.Core.Comparison;
using ForestRoute.Core.Exploration;
using ForestRoute.Core.Exporting;
using ForestRoute.Core.Scanning;
using Microsoft.VisualBasic.FileIO;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class ExportReportTests
{
    private static readonly string ExpectedVersion = typeof(AppIdentity).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    private static readonly DateTimeOffset Started = new(2026, 11, 30, 1, 0, 0, TimeSpan.Zero);
    private static readonly ScanOptions Options = new() { Exclusions = ["cache"] };
    private static readonly ScanSnapshot Totals = new(4, 3, 1, 150, 250, 4096, 1, 0, 1, 0, ScanState.Completed);

    private static ScanNode Node(long id, string name, long size = 100, long? allocated = 4096) =>
        new(id, 1, @"C:\fixture\" + name, name, NodeFlags.None, 0, null, null,
            size, size, allocated, null, SkipReason.None, null) { LastModifiedUtc = Started };

    private static ExplorerTree SampleTree()
    {
        var tree = new ExplorerTree();
        tree.Reset(@"C:\fixture");
        void Add(ScanNode node) => tree.Apply(new(node.Id, ScanUpdateKind.Node, Totals, node));
        Add(Node(1, "fixture", 0, 0) with { ParentId = null, Path = @"C:\fixture", Flags = NodeFlags.Directory });
        Add(Node(2, "résumé, one.txt") with { Identity = new(1, 2, 3), Flags = NodeFlags.HardLink });
        Add(Node(3, "alias.txt", 100, 0) with { Identity = new(1, 2, 3), HardLinkToNodeId = 2,
            Flags = NodeFlags.HardLink | NodeFlags.DuplicateHardLink, CountedLogicalSize = 0 });
        Add(Node(4, "unknown.bin", 50, null) with { Flags = NodeFlags.SizeUnknown });
        tree.Apply(new(5, ScanUpdateKind.Completed, Totals));
        return tree;
    }

    private static ExportReport ScanReport(ExportView view = ExportView.DiskUsage, ExplorerTree? tree = null) =>
        ExportReports.Scan((tree ?? SampleTree()).ReportSource(view)!, view, Started, Started.AddSeconds(2), Options);

    private static async Task<ExportReport> ComparisonReport()
    {
        var before = await ScanSnapshotStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Compare", "before.frscan"));
        var after = await ScanSnapshotStore.LoadAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Compare", "after.frscan"));
        return ExportReports.Compare(before, after, ScanComparison.Compare(before, after));
    }

    // Retained smoke outputs are project evidence, outside application source/builds.
    private static string EvidencePath(string name)
    {
        DirectoryInfo? source = new(AppContext.BaseDirectory);
        while (source is not null && !File.Exists(Path.Combine(source.FullName, "ForestRoute.sln"))) source = source.Parent;
        if (source?.Parent is null) throw new InvalidOperationException("Cannot locate the project workspace.");
        string directory = Path.Combine(source.Parent.FullName, "ai_workspace", "P5.5", "exports");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, name);
    }

    public static IEnumerable<object[]> ReportFormats() =>
        from view in Enumerable.Range(0, 4) from format in Enum.GetValues<ExportFormat>() select new object[] { view, format };

    [Theory]
    [MemberData(nameof(ReportFormats))]
    public async Task EveryViewWritesNonEmptyCsvJsonHtmlAndPdf(int view, ExportFormat format)
    {
        var report = view == 3 ? await ComparisonReport() : ScanReport((ExportView)view);
        string path = EvidencePath(report.Title.Replace(' ', '-') + "." + format.ToString().ToLowerInvariant());
        await ReportExporter.SaveAsync(path, report, format);
        byte[] bytes = await File.ReadAllBytesAsync(path);
        Assert.True(bytes.Length > 100, $"Empty or incomplete export: {path}");
        switch (format)
        {
            case ExportFormat.Csv:
                Assert.Equal(new byte[] { 0xef, 0xbb, 0xbf }, bytes[..3]);
                var records = ReadCsv(path);
                Assert.Equal(report.Rows.Count + 1, records.Count);
                Assert.All(records, row => Assert.Equal(records[0].Length, row.Length));
                Assert.Equal(ExpectedVersion, records[1][Array.IndexOf(records[0], "Metadata: Version")]);
                Assert.Equal("ForestRoute", records[1][Array.IndexOf(records[0], "Metadata: Application")]);
                Assert.Equal(report.Metadata["Scan root"], records[1][Array.IndexOf(records[0], "Metadata: Scan root")]);
                break;
            case ExportFormat.Json:
                using (var json = JsonDocument.Parse(bytes))
                {
                    Assert.Equal(1, json.RootElement.GetProperty("SchemaVersion").GetInt32());
                    Assert.Equal(report.Rows.Count, json.RootElement.GetProperty("Rows").GetArrayLength());
                    Assert.Equal(ExpectedVersion, json.RootElement.GetProperty("Metadata").GetProperty("Version").GetString());
                    Assert.Equal("ForestRoute", json.RootElement.GetProperty("Metadata").GetProperty("Application").GetString());
                }
                break;
            case ExportFormat.Html:
                string html = Encoding.UTF8.GetString(bytes);
                Assert.StartsWith("<!doctype html>", html);
                Assert.EndsWith("</html>", html);
                Assert.Contains(ExpectedVersion, html);
                Assert.Contains("ForestRoute", html);
                Assert.Contains("Scan root", html);
                Assert.Contains("Captured at UTC", html);
                Assert.Contains("#091c16", html); // Forest theme.
                break;
            case ExportFormat.Pdf:
                Assert.StartsWith("%PDF-", Encoding.ASCII.GetString(bytes[..8]));
                Assert.Contains("%%EOF", Encoding.ASCII.GetString(bytes[^32..]));
                break;
        }
    }

    [Fact]
    public void ScanReportKeepsExactTotalsHardLinksUnknownsAndFrozenRows()
    {
        var tree = SampleTree();
        var source = tree.ReportSource(ExportView.DiskUsage)!;
        tree.Reset(@"C:\different");
        var report = ExportReports.Scan(source, ExportView.DiskUsage, Started, Started.AddSeconds(2), Options);
        Assert.Equal(ExpectedVersion, report.Metadata["Version"]);
        Assert.Equal(@"C:\fixture", report.Metadata["Scan root"]);
        Assert.Equal(Started, report.Metadata["Scan started UTC"]);
        Assert.Equal(Started.AddSeconds(2), report.Metadata["Scan ended UTC"]);
        Assert.Equal(150L, report.Metadata["Logical bytes"]);
        Assert.Equal(250L, report.Metadata["Named logical bytes"]);
        Assert.Equal(4096L, report.Metadata["Known allocated bytes"]);
        Assert.Equal(3L, report.Metadata["Files"]);
        Assert.Equal("cache", report.Metadata["Exclusions"]);
        Assert.Equal("Partial / incomplete totals", report.Metadata["Coverage"]);
        Assert.Equal(4, report.Rows.Count);
        Assert.Equal(150L, report.Rows[0][2]);
        Assert.Equal(0L, report.Rows[2][2]);
        Assert.Equal(100L, report.Rows[2][5]);
        Assert.Null(report.Rows[3][3]);
        Assert.Equal(1L, report.Rows[3][4]);
    }

    [Fact]
    public void DiskUsageExportsWholeScanAcrossSearchNavigationAndPaging()
    {
        var tree = SampleTree();
        for (int i = 5; i < 610; i++) tree.Apply(new(i, ScanUpdateKind.Node, Totals, Node(i, $"file{i}.txt")));
        tree.Search("missing");
        tree.Page(1);
        Assert.Empty(tree.Frame().Rows);
        var report = ScanReport(tree: tree);
        Assert.Equal(609, report.Rows.Count);
        Assert.Contains(report.Rows, row => Equals(row[0], @"C:\fixture\file609.txt"));
    }

    [Fact]
    public void LargestAndTypesHonorTheirOwnLimitFilterAndSort()
    {
        var tree = SampleTree();
        tree.Search("missing");
        tree.SetLargestFilesLimit(1);
        tree.SetFileTypesView("text", FileTypeSort.Extension, false);
        var largest = ScanReport(ExportView.LargestFiles, tree);
        Assert.Equal(@"C:\fixture\résumé, one.txt", Assert.Single(largest.Rows)[0]);
        var types = ScanReport(ExportView.FileTypes, tree);
        Assert.Equal(".txt", Assert.Single(types.Rows)[0]);
        Assert.Equal(2L, types.Rows[0][2]);
        Assert.Equal(100L, types.Rows[0][3]);
        Assert.Equal("text", types.Metadata["Type filter"]);
        Assert.Equal(2, types.Metadata["Total types (unfiltered)"]);
        tree.SetFileTypesView("", FileTypeSort.Extension, false);
        Assert.Equal(new[] { ".bin", ".txt" }, ScanReport(ExportView.FileTypes, tree).Rows.Select(row => row[0]));
    }

    [Fact]
    public void ComparisonExportsEveryMatchingPageAndPreservesSignedDeltas()
    {
        var before = new SavedScanSnapshot(1, @"C:\fixture", Started, true, [], [new("", true, 0, true), new("removed.txt", false, 80, true)]);
        var after = before with { CapturedAtUtc = Started.AddHours(1), Entries =
            [new("", true, 0, true), .. Enumerable.Range(0, 450).Select(i => new SavedScanEntry($"added{i}.txt", false, 10, true))] };
        var result = ScanComparison.Compare(before, after);
        var all = ExportReports.Compare(before, after, result);
        Assert.Equal(result.Changes.Count, all.Rows.Count);
        Assert.Equal(450, ExportReports.Compare(before, after, result, ScanChangeKind.Added).Rows.Count);
        Assert.Equal(-80L, Assert.Single(ExportReports.Compare(before, after, result, ScanChangeKind.Removed).Rows)[5]);
        Assert.Equal(80L, all.Metadata["Before logical bytes (all names)"]);
        Assert.Equal(4500L, all.Metadata["After logical bytes (all names)"]);
        var reversed = ExportReports.Compare(after, before, ScanComparison.Compare(after, before), ScanChangeKind.Removed);
        Assert.Equal(450, reversed.Rows.Count);
        Assert.All(reversed.Rows, row => Assert.Equal(-10L, row[5]));
    }

    [Fact]
    public async Task CsvEscapesUnicodeQuotesNewlinesAndFormulaTextWhileJsonKeepsTypesAndHtmlEscapesMarkup()
    {
        var report = ScanReport() with { Columns = ["Text", "Bytes", "Unknown"], Rows =
            [new object?[] { "résumé, \"quoted\"\r\n<script>&", -12345678901L, null },
             new object?[] { "  =1+1", 0L, null }, new object?[] { "\t@SUM(1)", 1L, null }] };
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            string csv = EvidencePath("escaping.csv");
            await ReportExporter.SaveAsync(csv, report, ExportFormat.Csv);
            var rows = ReadCsv(csv);
            Assert.Equal(report.Rows[0][0], rows[1][^3]);
            Assert.Equal("-12345678901", rows[1][^2]);
            Assert.Equal("", rows[1][^1]);
            Assert.Equal("'  =1+1", rows[2][^3]);
            Assert.Equal("'\t@SUM(1)", rows[3][^3]);
            string jsonPath = EvidencePath("escaping.json");
            await ReportExporter.SaveAsync(jsonPath, report, ExportFormat.Json);
            using var json = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath));
            var data = json.RootElement.GetProperty("Rows");
            Assert.Equal(report.Rows[0][0], data[0][0].GetString());
            Assert.Equal(-12345678901L, data[0][1].GetInt64());
            Assert.Equal(JsonValueKind.Null, data[0][2].ValueKind);
            Assert.Equal("  =1+1", data[1][0].GetString());
            string htmlPath = EvidencePath("escaping.html");
            await ReportExporter.SaveAsync(htmlPath, report, ExportFormat.Html);
            string html = await File.ReadAllTextAsync(htmlPath);
            Assert.DoesNotContain("<script>", html);
            Assert.Contains("&lt;script&gt;&amp;", html);
            Assert.Contains("Unknown", html);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData(ExportFormat.Csv)]
    [InlineData(ExportFormat.Json)]
    [InlineData(ExportFormat.Html)]
    [InlineData(ExportFormat.Pdf)]
    public async Task EmptyFilteredViewsStillProduceReportsWithMetadata(ExportFormat format)
    {
        var tree = SampleTree();
        tree.SetFileTypesView("absent", FileTypeSort.Extension, false);
        var report = ScanReport(ExportView.FileTypes, tree);
        Assert.Empty(report.Rows);
        string path = EvidencePath("empty." + format.ToString().ToLowerInvariant());
        await ReportExporter.SaveAsync(path, report, format);
        Assert.True(new FileInfo(path).Length > 100);
        if (format == ExportFormat.Csv)
        {
            var rows = ReadCsv(path);
            Assert.Equal(2, rows.Count);
            Assert.Equal(rows[0].Length, rows[1].Length);
            Assert.Equal("False", rows[1][2]);
        }
    }

    [Theory]
    [InlineData(ExportFormat.Csv)]
    [InlineData(ExportFormat.Json)]
    [InlineData(ExportFormat.Html)]
    [InlineData(ExportFormat.Pdf)]
    public async Task CancellationAndFailedReplacementPreserveExistingFileAndRemoveTemporaryFiles(ExportFormat format)
    {
        using var fixture = new ScanFixture();
        string path = Path.Combine(fixture.Root, "existing." + format);
        await File.WriteAllTextAsync(path, "keep original");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportExporter.SaveAsync(path, ScanReport(), format, cancelled.Token));
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Record.ExceptionAsync(() => ReportExporter.SaveAsync(path, ScanReport(), format));
            Assert.True(error is IOException or UnauthorizedAccessException, $"Expected a sharing/access failure, got {error}");
        }
        Assert.Equal("keep original", await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(fixture.Root));
        await ReportExporter.SaveAsync(path, ScanReport(), format);
        Assert.True(new FileInfo(path).Length > 100);
    }

    [WindowsFact]
    public async Task NativeScanExportsAllFormatsAndRejectsNoScanStaleAndDisposedCaptures()
    {
        using var fixture = new ScanFixture();
        fixture.File(@"nested\résumé.txt", 1234);
        fixture.File("zero.bin", 0);
        await using var controller = new ExplorerController(_ => Task.CompletedTask);
        Assert.Null(await controller.GetExportReportAsync(controller.Generation, ExportView.DiskUsage));
        await controller.StartAsync(fixture.Root);
        long generation = controller.Generation;
        var report = await controller.GetExportReportAsync(generation, ExportView.DiskUsage);
        Assert.NotNull(report);
        Assert.Equal(1234L, report.Metadata["Logical bytes"]);
        Assert.Equal(2L, report.Metadata["Files"]);
        Assert.Equal(4, report.Rows.Count);
        Assert.Equal("Completed", report.Metadata["Scan state"]);
        foreach (var format in Enum.GetValues<ExportFormat>())
        {
            string path = EvidencePath("native-scan." + format.ToString().ToLowerInvariant());
            await ReportExporter.SaveAsync(path, report, format);
            Assert.True(new FileInfo(path).Length > 100);
        }
        await controller.StartAsync(fixture.DirectoryPath("empty"));
        Assert.Null(await controller.GetExportReportAsync(generation, ExportView.DiskUsage));
        Assert.Single((await controller.GetExportReportAsync(controller.Generation, ExportView.DiskUsage))!.Rows);
        Assert.Equal(4, report.Rows.Count);
        await controller.DisposeAsync();
        Assert.Null(await controller.GetExportReportAsync(controller.Generation, ExportView.DiskUsage));
    }

    [WindowsFact]
    public async Task RunningAndCancelledReportsAreExplicitlyPartialAndFrozen()
    {
        IEnumerable<FileEntry> Entries(CancellationToken token)
        {
            yield return SyntheticFileSystem.File("partial.bin", 123);
            token.WaitHandle.WaitOne(TimeSpan.FromSeconds(15));
            token.ThrowIfCancellationRequested();
        }
        var fs = new SyntheticFileSystem { EnumerateOverride = (_, token) => Entries(token) };
        var frames = Channel.CreateUnbounded<ExplorerFrame>();
        await using var controller = new ExplorerController(frame => { frames.Writer.TryWrite(frame); return Task.CompletedTask; }, new DirectoryScanner(fs));
        Task scan = controller.StartAsync(SyntheticFileSystem.Root);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await foreach (var frame in frames.Reader.ReadAllAsync(timeout.Token))
            if (frame.Totals?.Files == 1) break;
        var running = await controller.GetExportReportAsync(controller.Generation, ExportView.DiskUsage);
        Assert.NotNull(running);
        Assert.Equal("Scanning", running.Metadata["Scan state"]);
        Assert.Null(running.Metadata["Scan ended UTC"]);
        Assert.Equal("Partial / incomplete totals", running.Metadata["Coverage"]);
        controller.Cancel();
        await scan.WaitAsync(TimeSpan.FromSeconds(3));
        var cancelled = await controller.GetExportReportAsync(controller.Generation, ExportView.DiskUsage);
        Assert.NotNull(cancelled);
        Assert.Equal("Cancelled", cancelled.Metadata["Scan state"]);
        Assert.Equal("Partial / incomplete totals", cancelled.Metadata["Coverage"]);
        Assert.Equal(123L, cancelled.Metadata["Logical bytes"]);
        Assert.Equal("Scanning", running.Metadata["Scan state"]);
    }

    [Fact]
    public async Task PdfPaginatesLongPathsAndManyRows()
    {
        var report = ScanReport() with { Rows = Enumerable.Range(0, 80).Select(i => new object?[]
            { @"C:\fixture\" + new string('a', i == 0 ? 8000 : 1200) + $"résumé-{i}.txt", "File", 123L, null, 1L, 123L, Started, "SizeUnknown", "None", null }).ToArray() };
        string path = EvidencePath("long-paths.pdf");
        await ReportExporter.SaveAsync(path, report, ExportFormat.Pdf);
        Assert.True(new FileInfo(path).Length > 1000);
    }

    private static List<string[]> ReadCsv(string path)
    {
        using var parser = new TextFieldParser(path, Encoding.UTF8) { HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false };
        parser.SetDelimiters(",");
        List<string[]> records = [];
        while (!parser.EndOfData) records.Add(parser.ReadFields()!);
        return records;
    }
}
