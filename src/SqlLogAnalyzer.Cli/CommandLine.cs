namespace SqlLogAnalyzer.Cli;

/// <summary>Minimal command-line parsing for the analyzer.</summary>
internal sealed class CommandLine
{
    public required string LogPath { get; init; }
    public required string SchemaPath { get; init; }
    public string? RecoverPath { get; init; }
    public bool DeletesOnly { get; init; }
    public int MaxColumns { get; init; } = 6;
    public DateTime? FromTime { get; init; }
    public DateTime? ToTime { get; init; }

    public static CommandLine? Parse(string[] args)
    {
        if (args.Length < 1) return null;

        string? log = null;
        string? schema = null;
        string? recover = null;
        bool deletesOnly = false;
        int maxColumns = 6;
        DateTime? fromTime = null;
        DateTime? toTime = null;

        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            switch (a)
            {
                case "-s":
                case "--schema":
                    schema = Next(args, ref i);
                    break;
                case "-r":
                case "--recover":
                    recover = Next(args, ref i);
                    break;
                case "--deletes-only":
                    deletesOnly = true;
                    break;
                case "--from":
                    fromTime = DateTime.Parse(Next(args, ref i), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--to":
                    toTime = DateTime.Parse(Next(args, ref i), System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case "--max-columns":
                    maxColumns = int.Parse(Next(args, ref i));
                    break;
                case "-h":
                case "--help":
                    return null;
                default:
                    if (a.StartsWith('-')) throw new ArgumentException($"Unknown option '{a}'.");
                    log ??= a;
                    break;
            }
        }

        if (log is null) throw new ArgumentException("A transaction log file (.ldf/.trn) path is required.");
        if (schema is null) throw new ArgumentException("A --schema <file.json|file.sql> is required so row images can be decoded.");

        return new CommandLine
        {
            LogPath = log,
            SchemaPath = schema,
            RecoverPath = recover,
            DeletesOnly = deletesOnly,
            MaxColumns = maxColumns,
            FromTime = fromTime,
            ToTime = toTime,
        };
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"Option '{args[i]}' needs a value.");
        return args[++i];
    }

    public static void PrintUsage()
    {
        Console.WriteLine(
"""
SqlLogAnalyzer - recover data from a SQL Server transaction log (.ldf / .trn)

USAGE:
  sqlloganalyzer <logfile> --schema <schema.json> [options]

OPTIONS:
  -s, --schema <file>     Table schema: a JSON descriptor or a CREATE TABLE
                          .sql script (required)
  -r, --recover <file>    Write an INSERT script that restores deleted rows
      --deletes-only      Only report DELETE operations
      --from <datetime>   Only changes whose transaction began at/after this time
      --to   <datetime>   Only changes whose transaction began at/before this time
      --max-columns <n>   Columns to show per row in the preview (default 6)
  -h, --help              Show this help

EXAMPLE:
  sqlloganalyzer RecoveryTest_log.ldf --schema tables.json --recover restore.sql
""");
    }
}
