using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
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

    private string? _logPath;
    private string? _schemaPath;
    private IReadOnlyList<TableSchema> _schemas = new List<TableSchema>();
    private RecoveredRowViewModel? _selectedRow;
    private string _statusText = "Load a schema (JSON) and open a transaction log to begin.";
    private bool _showInserts = true;
    private bool _showDeletes = true;
    private string _tableFilter = "(all tables)";

    public MainViewModel()
    {
        Rows = new ObservableCollection<RecoveredRowViewModel>();
        Updates = new ObservableCollection<UpdateEventViewModel>();
        TableFilters = new ObservableCollection<string> { "(all tables)" };

        OpenSchemaCommand = new RelayCommand(OpenSchema);
        OpenLogCommand = new RelayCommand(OpenLog, () => _schemas.Count > 0);
        ScanCommand = new RelayCommand(Scan, () => _logPath is not null && _schemas.Count > 0);
        ExportRecoveryCommand = new RelayCommand(ExportRecovery, () => DeleteCount > 0);
        ExportRevertUpdatesCommand = new RelayCommand(ExportRevertUpdates, () => _updateEvents.Count > 0);
        ExportCsvCommand = new RelayCommand(ExportCsv, () => _allRows.Count > 0);
    }

    public ObservableCollection<RecoveredRowViewModel> Rows { get; }
    public ObservableCollection<UpdateEventViewModel> Updates { get; }
    public ObservableCollection<string> TableFilters { get; }

    public ICommand OpenSchemaCommand { get; }
    public ICommand OpenLogCommand { get; }
    public ICommand ScanCommand { get; }
    public ICommand ExportRecoveryCommand { get; }
    public ICommand ExportRevertUpdatesCommand { get; }
    public ICommand ExportCsvCommand { get; }

    public string? LogPath { get => _logPath; set => SetProperty(ref _logPath, value); }
    public string? SchemaPath { get => _schemaPath; set => SetProperty(ref _schemaPath, value); }
    public string StatusText { get => _statusText; set => SetProperty(ref _statusText, value); }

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
            _schemas = SchemaLoader.LoadFile(dialog.FileName);
            SchemaPath = dialog.FileName;
            StatusText = $"Loaded {_schemas.Count} table schema(s). Now open a transaction log.";
        }
        catch (Exception ex)
        {
            StatusText = $"Failed to load schema: {ex.Message}";
        }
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
        StatusText = $"Opened {Path.GetFileName(dialog.FileName)}. Click Scan to analyze.";
        Scan();
    }

    private void Scan()
    {
        if (_logPath is null || _schemas.Count == 0) return;

        try
        {
            StatusText = "Scanning…";
            var analyzer = new LogAnalyzer().AddTables(_schemas);
            AnalysisResult result = analyzer.AnalyzeFile(_logPath);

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
            StatusText = $"Found {result.Rows.Count} row image(s): {InsertCount} INSERT, {DeleteCount} DELETE; " +
                         $"{result.UpdateCount} column update(s). {DeleteCount} deleted row(s) can be recovered.";
        }
        catch (Exception ex)
        {
            StatusText = $"Scan failed: {ex.Message}";
        }
    }

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (RecoveredRowViewModel r in _allRows)
        {
            bool isDelete = r.Verb == "DELETE";
            if (isDelete && !_showDeletes) continue;
            if (!isDelete && r.Verb == "INSERT" && !_showInserts) continue;
            if (_tableFilter != "(all tables)" && r.Table != _tableFilter) continue;
            Rows.Add(r);
        }
    }

    private void ExportRecovery()
    {
        var dialog = new SaveFileDialog { Filter = "SQL script (*.sql)|*.sql", FileName = "restore_deleted.sql" };
        if (dialog.ShowDialog() != true) return;

        var models = new List<RecoveredRow>();
        foreach (RecoveredRowViewModel r in _allRows) models.Add(r.Model);
        File.WriteAllText(dialog.FileName, RecoveryScriptWriter.BuildRestoreDeletedScript(models));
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
        writer.WriteLine("LSN,Operation,Table,SpansSectorBoundary,Preview");
        foreach (RecoveredRowViewModel r in Rows)
        {
            writer.WriteLine($"{Csv(r.Lsn)},{Csv(r.Operation)},{Csv(r.Table)},{r.SpansSectorBoundary},{Csv(r.Preview)}");
        }

        StatusText = $"Exported {Rows.Count} row(s) to {dialog.FileName}";
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
