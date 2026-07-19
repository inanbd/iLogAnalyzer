using System.Globalization;
using System.Text;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Cli;

/// <summary>
/// Command-line front end for the transaction-log analyzer. Cross-platform; the same
/// engine backs the WPF desktop app.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            var options = CommandLine.Parse(args);
            if (options is null)
            {
                CommandLine.PrintUsage();
                return 1;
            }

            return Analyze(options);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private static int Analyze(CommandLine options)
    {
        IReadOnlyList<TableSchema> tables = SchemaJsonLoader.LoadFile(options.SchemaPath);
        Console.WriteLine($"Loaded {tables.Count} table schema(s) from {options.SchemaPath}");

        var analyzer = new LogAnalyzer().AddTables(tables);
        var scanOptions = new ScanOptions
        {
            IncludeInserts = !options.DeletesOnly,
            IncludeDeletes = true,
        };

        Console.WriteLine($"Scanning {options.LogPath} ...");
        AnalysisResult result = analyzer.AnalyzeFile(options.LogPath, scanOptions);

        Console.WriteLine();
        Console.WriteLine($"Found {result.Rows.Count} row change(s): {result.InsertCount} INSERT, {result.DeleteCount} DELETE");
        Console.WriteLine();

        PrintTable(result, options.MaxColumns);

        if (options.RecoverPath is not null)
        {
            string script = RecoveryScriptWriter.BuildRestoreDeletedScript(result.Rows);
            File.WriteAllText(options.RecoverPath, script);
            Console.WriteLine();
            Console.WriteLine($"Wrote recovery script for {result.DeleteCount} deleted row(s) to {options.RecoverPath}");
        }

        return 0;
    }

    private static void PrintTable(AnalysisResult result, int maxColumns)
    {
        foreach (RecoveredRow row in result.Rows)
        {
            string op = LogOperations.Name(row.Operation);
            string flag = row.SpansSectorBoundary ? "  [!] crosses sector boundary" : "";
            Console.WriteLine($"{row.Lsn}  {op,-16} {row.Table.QualifiedName}{flag}");

            var sb = new StringBuilder("    ");
            int shown = 0;
            foreach (DecodedColumn c in row.Row.Columns)
            {
                if (shown >= maxColumns) { sb.Append(", ..."); break; }
                if (shown > 0) sb.Append(", ");
                sb.Append(c.Name).Append('=').Append(Truncate(c.Value.Display, 32));
                shown++;
            }

            Console.WriteLine(sb.ToString());
        }
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s.Substring(0, max - 1) + "…";
}
