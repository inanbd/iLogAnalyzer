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
            FromTime = options.FromTime,
            ToTime = options.ToTime,
        };

        Console.WriteLine($"Scanning {options.LogPath} ...");
        AnalysisResult result = analyzer.AnalyzeFile(options.LogPath, scanOptions);

        Console.WriteLine();
        Console.WriteLine($"Found {result.Rows.Count} row image(s): {result.InsertCount} INSERT, {result.DeleteCount} DELETE; " +
                          $"{result.UpdateCount} column update(s) reconstructed");
        Console.WriteLine();

        PrintTable(result, options.MaxColumns);
        PrintUpdates(result);

        if (options.RecoverPath is not null)
        {
            string script = RecoveryScriptWriter.BuildRestoreDeletedScript(result.Rows);
            File.WriteAllText(options.RecoverPath, script);
            Console.WriteLine();
            Console.WriteLine($"Wrote recovery script for {result.DeleteCount} deleted row(s) to {options.RecoverPath}");

            if (result.UpdateCount > 0)
            {
                string revertPath = Path.ChangeExtension(options.RecoverPath, ".revert-updates.sql");
                File.WriteAllText(revertPath, RecoveryScriptWriter.BuildRevertUpdatesScript(result.Updates));
                Console.WriteLine($"Wrote UPDATE rollback script ({result.UpdateCount} change(s)) to {revertPath}");
            }
        }

        return 0;
    }

    private static void PrintTable(AnalysisResult result, int maxColumns)
    {
        foreach (RecoveredRow row in result.Rows)
        {
            string op = LogOperations.Name(row.Operation);
            string flag = row.SpansSectorBoundary ? "  [!] crosses sector boundary" : "";
            string when = When(result.TransactionFor(row.TransactionId));
            Console.WriteLine($"{when}  {op,-16} {row.Table.QualifiedName}{flag}");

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

    private static void PrintUpdates(AnalysisResult result)
    {
        if (result.Updates.Count == 0) return;

        Console.WriteLine();
        Console.WriteLine("UPDATE changes (reconstructed old -> new):");
        foreach (UpdateEvent u in result.Updates)
        {
            string when = When(result.TransactionFor(u.TransactionId));
            Console.WriteLine($"    {when}  {u.Table.QualifiedName}.{u.Column.Name} ({u.KeyColumn.Name}={u.KeyValue.Display}): " +
                              $"{Truncate(u.OldValue.Display, 32)}  ->  {Truncate(u.NewValue.Display, 32)}");
        }
    }

    private static string When(SqlLogAnalyzer.Core.Logging.TransactionInfo? tx)
    {
        if (tx?.BeginTime is null) return new string(' ', 19) + "     ";
        return $"{tx.BeginTime:yyyy-MM-dd HH:mm:ss} spid{tx.Spid}";
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s.Substring(0, max - 1) + "…";
}
