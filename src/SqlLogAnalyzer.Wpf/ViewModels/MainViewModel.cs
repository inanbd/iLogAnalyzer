using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Microsoft.Win32;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Wpf.Mvvm;

namespace SqlLogAnalyzer.Wpf.ViewModels;

/// <summary>
/// Drives the main window: load a schema, open a .ldf/.trn, scan, filter, preview and
/// export. All heavy lifting is delegated to SqlLogAnalyzer.Core.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly ObservableCollection<RecoveredRowViewModel> _allRows = new();
    private readonly List<UpdateEvent> _updateEvents = new();

    /// <summary>A ready-to-adapt example so users can see the expected schema format.</summary>
    public const string ExampleSchema =
@"-- Paste your CREATE TABLE script here (SSMS ""Script Table as > CREATE To"" works),
-- or a JSON schema. Columns must be in the table's declared order.
CREATE TABLE [dbo].[Employees](
    [Id]        [int]            IDENTITY(1,1) NOT NULL,
    [IsActive]  [bit]            NOT NULL,
    [Salary]    [money]          NOT NULL,
    [Balance]   [decimal](18, 4) NOT NULL,
    [HireDate]  [date]           NOT NULL,
    [CreatedAt] [datetime]       NOT NULL,
    [FirstName] [varchar](50)    NOT NULL,
    [LastName]  [nvarchar](50)   NOT NULL,
    [Notes]     [varchar](200)   NULL,
    CONSTRAINT [PK_Employees] PRIMARY KEY CLUSTERED ([Id] ASC)
);";

    private string? _logPath;
    private string? _schemaPath;
    private string _schemaText = ExampleSchema;
    private string _schemaSummary = "No schema loaded.";
    private IReadOnlyList<TableSchema> _schemas = new List<TableSchema>();
    private RecoveredRowViewModel? _selectedRow;
    private string _statusText = "Load or paste a schema (CREATE TABLE or JSON), then open a transaction log.";
    private bool _showInserts = true;
    private bool _showDeletes = true;
    private string _tableFilter = "(all tables)";
    private bool _isBusy;
    private double _scanProgressPercent;
    private CancellationTokenSource? _cts;

    public MainViewModel()
    {
        Rows = new ObservableCollection<RecoveredRowViewModel>();
        Updates = new ObservableCollection<UpdateEventViewModel>();
        TableFilters = new ObservableCollection<string> { "(all tables)" };

        OpenSchemaCommand = new RelayCommand(OpenSchema, () => !IsBusy);
        ApplySchemaTextCommand = new RelayCommand(ApplySchemaText, () => !IsBusy);
        LoadExampleCommand = new RelayCommand(() => SchemaText = ExampleSchema, () => !IsBusy);
        OpenLogCommand = new RelayCommand(OpenLog, () => _schemas.Count > 0 && !IsBusy);
        ScanCommand = new RelayCommand(async () => await ScanAsync(), () => _logPath is not null && _schemas.Count > 0 && !IsBusy);
        CancelCommand = new RelayCommand(() => _cts?.Cancel(), () => IsBusy);
        ExportRecoveryCommand = new RelayCommand(ExportRecovery, () => DeleteCount > 0 && !IsBusy);
        ExportRevertUpdatesCommand = new RelayCommand(ExportRevertUpdates, () => _updateEvents.Count > 0 && !IsBusy);
        ExportCsvCommand = new RelayCommand(ExportCsv, () => _allRows.Count > 0 && !IsBusy);
    }

    public ObservableCollection<RecoveredRowViewModel> Rows { get; }
    public ObservableCollection<UpdateEventViewModel> Updates { get; }
    public ObservableCollection<string> TableFilters { get; }

    public ICommand OpenSchemaCommand { get; }
    public ICommand ApplySchemaTextCommand { get; }
    public ICommand LoadExampleCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand ExportRecoveryCommand { get; }
    public ICommand ExportRevertUpdatesCommand { get; }
    public ICommand ExportCsvCommand { get; }

    public string? LogPath { get => _logPath; set => SetProperty(ref _logPath, value); }
    public string? SchemaPath { get => _schemaPath; set => SetProperty(ref _schemaPath, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

    /// <summary>The CREATE TABLE / JSON schema text the user can paste or edit directly.</summary>
    public string SchemaText { get => _schemaText; set => SetProperty(ref _schemaText, value); }

    /// <summary>A short description of the currently loaded schema (table names + column counts).</summary>
    public string SchemaSummary { get => _schemaSummary; private set => SetProperty(ref _schemaSummary, value); }

    /// <summary>True while a scan is running — drives the busy overlay and disables actions.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>Scan progress, 0..100, for the progress bar.</summary>
    public double ScanProgressPercent { get => _scanProgressPercent; private set => SetProperty(ref _scanProgressPercent, value); }

    public RecoveredRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public bool ShowInserts { get => _showInserts; set { if (SetProperty(ref _showInserts, value)) ApplyFilter(); } }
    public bool ShowDeletes { get => _showDeletes; set { if (SetProperty(ref _showDeletes, value)) ApplyFilter(); } }
    public string TableFilter { get => _tableFilter; set { if (SetProperty(ref _tableFilter, value)) ApplyFilter(); } }

    public int InsertCount { get; private set; }
    public int DeleteCount { get; private set; }

    private void OpenSchema()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Schema (*.json;*.sql)|*.json;*.sql|Schema JSON (*.json)|*.json|CREATE TABLE script (*.sql)|*.sql|All files (*.*)|*.*",
            Title = "Open table schema (JSON or CREATE TABLE script)",
        };
        if (dialog.ShowDialog() != true) return;

        try
        {
            SchemaText = File.ReadAllText(dialog.FileName);
            SchemaPath = dialog.FileName;
            ApplySchemas(SchemaLoader.LoadFile(dialog.FileName), Path.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            SchemaFailed(ex, Path.GetFileName(dialog.FileName));
        }
    }

    private void ApplySchemaText()
    {
        if (string.IsNullOrWhiteSpace(SchemaText))
        {
            StatusText = "Paste a CREATE TABLE script or JSON schema first, or click Load Example.";
            return;
        }

        try
        {
            ApplySchemas(SchemaLoader.LoadText(SchemaText), "pasted text");
        }
        catch (Exception ex)
        {
            SchemaFailed(ex, "pasted text");
        }
    }

    private void ApplySchemas(IReadOnlyList<TableSchema> schemas, string source)
    {
        _schemas = schemas;
        if (schemas.Count == 0)
        {
            SchemaSummary = "No tables found.";
            StatusText = $"No CREATE TABLE (or JSON table) was found in {source}. " +
                         "Make sure the script contains a CREATE TABLE statement.";
            return;
        }

        // A table with a schema history contributes one entry per physical layout, so
        // report distinct tables and name the layout where there is more than one.
        SchemaSummary = "Loaded " + string.Join(", ", schemas.Select(t =>
            t.VersionLabel is null
                ? $"{t.QualifiedName} ({t.Columns.Count} cols)"
                : $"{t.QualifiedName} [{t.VersionLabel}] ({t.Columns.Count} cols)"));
        int tableCount = schemas.Select(t => t.QualifiedName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        string layouts = schemas.Count > tableCount ? $" ({schemas.Count} physical layouts)" : string.Empty;
        StatusText = $"Loaded {tableCount} table schema(s){layouts} from {source}. Now open a transaction log and Scan.";
    }

    private void SchemaFailed(Exception ex, string source)
    {
        _schemas = new List<TableSchema>();
        SchemaSummary = "Schema error.";
        StatusText = $"Could not read the schema from {source}: {ex.Message}";
    }

    private void OpenLog()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Transaction log (*.ldf;*.trn)|*.ldf;*.trn|All files (*.*)|*.*",
            Title = "Open transaction log file",
        };
        if (dialog.ShowDialog() != true) return;

        LogPath = dialog.FileName;
        StatusText = $"Opened {Path.GetFileName(dialog.FileName)}. Scanning…";
        _ = ScanAsync();
    }

    /// <summary>
    /// Runs the scan on a background thread so the UI stays responsive on a large log,
    /// reporting byte-accurate progress and honoring cancellation.
    /// </summary>
    private async Task ScanAsync()
    {
        if (_logPath is null || _schemas.Count == 0 || IsBusy) return;

        string path = _logPath;
        IReadOnlyList<TableSchema> schemas = _schemas;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        IsBusy = true;
        ScanProgressPercent = 0;

        var progress = new Progress<ScanProgress>(p =>
        {
            ScanProgressPercent = p.Fraction * 100.0;
            StatusText = $"Scanning… {Bytes(p.BytesScanned)} / {Bytes(p.TotalBytes)} ({p.Fraction:P1}) — " +
                         $"{p.RowImagesFound:N0} row image(s), {p.ModificationsFound:N0} change(s) so far. Click Cancel to stop.";
        });

        try
        {
            AnalysisResult result = await Task.Run(
                () => new LogAnalyzer().AddTables(schemas).AnalyzeFile(path, options: null, progress, cts.Token),
                cts.Token);

            PopulateResults(result);
            StatusText = $"Found {result.Rows.Count:N0} row image(s): {result.InsertCount:N0} INSERT, " +
                         $"{result.DeleteCount:N0} DELETE; {result.UpdateCount:N0} column update(s). " +
                         $"{result.DeleteCount:N0} deleted row(s) can be recovered.";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            ScanProgressPercent = 0;
            _cts = null;
        }
    }

    private void PopulateResults(AnalysisResult result)
    {
        _allRows.Clear();
        var tables = new SortedSet<string>();
        foreach (RecoveredRow r in result.Rows)
        {
            _allRows.Add(new RecoveredRowViewModel(r, result.TransactionFor(r.TransactionId)));
            tables.Add(r.Table.QualifiedName);
        }

        _updateEvents.Clear();
        Updates.Clear();
        foreach (UpdateEvent u in result.Updates)
        {
            _updateEvents.Add(u);
            Updates.Add(new UpdateEventViewModel(u, result.TransactionFor(u.TransactionId)));
        }

        InsertCount = result.InsertCount;
        DeleteCount = result.DeleteCount;
        OnPropertyChanged(nameof(InsertCount));
        OnPropertyChanged(nameof(DeleteCount));

        TableFilters.Clear();
        TableFilters.Add("(all tables)");
        foreach (string t in tables) TableFilters.Add(t);
        _tableFilter = "(all tables)";
        OnPropertyChanged(nameof(TableFilter));

        ApplyFilter();
    }

    private static string Bytes(long value)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double v = value;
        int u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return $"{v:0.#} {units[u]}";
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (RecoveredRowViewModel r in _allRows)
        {
            bool isDelete = r.Verb == "DELETE";
            if (isDelete && !_showDeletes) continue;
            if (!isDelete && r.Verb == "INSERT" && !_showInserts) continue;
            if (_tableFilter != "(all tables)" && r.QualifiedTable != _tableFilter) continue;
            Rows.Add(r);
        }
    }

    private void ExportRecovery()
    {
        var dialog = new SaveFileDialog { Filter = "SQL script (*.sql)|*.sql", FileName = "restore_deleted.sql" };
        if (dialog.ShowDialog() != true) return;

        var models = new List<RecoveredRow>();
        foreach (RecoveredRowViewModel r in _allRows) models.Add(r.Model);
        // Pass the schemas so a table with a layout history restores into its *current*
        // definition rather than into whichever layout each row happened to be written with.
        File.WriteAllText(dialog.FileName, RecoveryScriptWriter.BuildRestoreDeletedScript(models, _schemas));
        StatusText = $"Wrote recovery script to {dialog.FileName}";
    }

    private void ExportRevertUpdates()
    {
        var dialog = new SaveFileDialog { Filter = "SQL script (*.sql)|*.sql", FileName = "revert_updates.sql" };
        if (dialog.ShowDialog() != true) return;

        File.WriteAllText(dialog.FileName, RecoveryScriptWriter.BuildRevertUpdatesScript(_updateEvents));
        StatusText = $"Wrote UPDATE rollback script to {dialog.FileName}";
    }

    private void ExportCsv()
    {
        var dialog = new SaveFileDialog { Filter = "CSV (*.csv)|*.csv", FileName = "log_changes.csv" };
        if (dialog.ShowDialog() != true) return;

        using var writer = new StreamWriter(dialog.FileName);
        writer.WriteLine("LSN,Operation,Table,SpansSectorBoundary,LayoutUncertain,Preview");
        foreach (RecoveredRowViewModel r in Rows)
        {
            writer.WriteLine($"{Csv(r.Lsn)},{Csv(r.Operation)},{Csv(r.Table)},{r.SpansSectorBoundary},{r.LayoutUncertain},{Csv(r.Preview)}");
        }

        StatusText = $"Exported {Rows.Count} row(s) to {dialog.FileName}";
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
