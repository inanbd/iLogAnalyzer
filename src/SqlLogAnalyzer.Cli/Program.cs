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
        IReadOnlyList<TableSchema> tables = SchemaLoader.LoadFile(options.SchemaPath);
        PrintSchemas(tables, options.SchemaPath);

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
            string script = RecoveryScriptWriter.BuildRestoreDeletedScript(result.Rows, tables);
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

    /// <summary>
    /// Reports the layouts loaded, grouping a table's successive versions together so a
    /// schema history reads as one table with several shapes rather than several tables.
    /// </summary>
    private static void PrintSchemas(IReadOnlyList<TableSchema> tables, string path)
    {
        var byTable = new Dictionary<string, List<TableSchema>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (TableSchema t in tables)
        {
            if (!byTable.TryGetValue(t.QualifiedName, out List<TableSchema>? versions))
            {
                byTable[t.QualifiedName] = versions = new List<TableSchema>();
                order.Add(t.QualifiedName);
            }

            versions.Add(t);
        }

        Console.WriteLine($"Loaded {order.Count} table schema(s) from {path}");
        foreach (string name in order)
        {
            List<TableSchema> versions = byTable[name];
            if (versions.Count == 1 && versions[0].VersionLabel is null)
            {
                Console.WriteLine($"  {name}: {versions[0].Columns.Count} columns");
                continue;
            }

            Console.WriteLine($"  {name}: {versions.Count} physical layout(s) over its history");
            foreach (TableSchema v in versions)
            {
                int droppedCount = 0;
                foreach (ColumnSchema c in v.Columns)
                {
                    if (c.IsDropped) droppedCount++;
                }

                string dropNote = droppedCount > 0 ? $", incl. {droppedCount} dropped placeholder(s)" : string.Empty;
                Console.WriteLine($"    {v.VersionLabel}: {v.Columns.Count} columns{dropNote}");
            }
        }
    }

    private static void PrintTable(AnalysisResult result, int maxColumns)
    {
        foreach (RecoveredRow row in result.Rows)
        {
            string op = LogOperations.Name(row.Operation);
            var flags = new StringBuilder();
            if (row.SpansSectorBoundary) flags.Append("  [!] crosses sector boundary");
            if (row.LayoutUncertain) flags.Append("  [!] no layout matched this row's column count");
            string when = When(result.TransactionFor(row.TransactionId));
            Console.WriteLine($"{when}  {op,-16} {row.Table.DisplayName}{flags}");

            var sb = new StringBuilder("    ");
            int shown = 0;
            foreach (DecodedColumn c in row.Row.Columns)
            {
                if (shown >= maxColumns) { sb.Append(", ..."); break; }
                if (shown > 0) sb.Append(", ");
                if (c.Column.IsDropped) sb.Append("(dropped) ");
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
