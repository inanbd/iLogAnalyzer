using System.Collections.Generic;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Records;

namespace SqlLogAnalyzer.Wpf.ViewModels;

/// <summary>One decoded column shown in the row-detail grid.</summary>
public sealed class ColumnValueViewModel
{
    public ColumnValueViewModel(DecodedColumn column)
    {
        Name = column.Name;
        Type = column.Column.DataType.ToString();
        Value = column.Value.Display;
        IsNull = column.Value.IsNull;
    }

    public string Name { get; }
    public string Type { get; }
    public string Value { get; }
    public bool IsNull { get; }
}

/// <summary>One reconstructed column UPDATE (old -> new) shown in the Updates grid.</summary>
public sealed class UpdateEventViewModel
{
    private readonly UpdateEvent _event;

    public UpdateEventViewModel(UpdateEvent ev, TransactionInfo? tx)
    {
        _event = ev;
        When = tx?.BeginTime?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "";
        Spid = tx is null ? "" : "spid" + tx.Spid;
    }

    public string When { get; }
    public string Spid { get; }
    public string Table => _event.Table.QualifiedName;
    public string Row => $"{_event.KeyColumn.Name}={_event.KeyValue.Display}";
    public string Column => _event.Column.Name;
    public string OldValue => _event.OldValue.Display;
    public string NewValue => _event.NewValue.Display;
    public string Location => _event.Location.ToString();
}

/// <summary>A reconstructed DML row change shown in the main transactions grid.</summary>
public sealed class RecoveredRowViewModel
{
    private readonly RecoveredRow _row;

    public RecoveredRowViewModel(RecoveredRow row, TransactionInfo? tx = null)
    {
        _row = row;
        When = tx?.BeginTime?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "";
        Spid = tx is null ? "" : "spid" + tx.Spid;
        var columns = new List<ColumnValueViewModel>(row.Row.Columns.Count);
        foreach (DecodedColumn c in row.Row.Columns)
        {
            columns.Add(new ColumnValueViewModel(c));
        }

        Columns = columns;
    }

    public string When { get; }
    public string Spid { get; }
    public string Operation => LogOperations.Name(_row.Operation);
    public string Verb => _row.Verb;
    /// <summary>Table plus the layout version, for display.</summary>
    public string Table => _row.Table.DisplayName;

    /// <summary>Table alone, for filtering — a table's layout versions must filter as one.</summary>
    public string QualifiedTable => _row.Table.QualifiedName;
    public string Lsn => _row.Lsn.ToString();
    public bool SpansSectorBoundary => _row.SpansSectorBoundary;

    /// <summary>True when no supplied layout matched this row's column count exactly.</summary>
    public bool LayoutUncertain => _row.LayoutUncertain;

    /// <summary>True when the row needs checking before use, for either reason.</summary>
    public bool NeedsVerification => _row.SpansSectorBoundary || _row.LayoutUncertain;
    public int ColumnCount => Columns.Count;

    /// <summary>A compact one-line summary of the row's values for the grid.</summary>
    public string Preview
    {
        get
        {
            var parts = new List<string>();
            int shown = 0;
            foreach (ColumnValueViewModel c in Columns)
            {
                if (shown >= 6) { parts.Add("…"); break; }
                parts.Add($"{c.Name}={c.Value}");
                shown++;
            }

            return string.Join(", ", parts);
        }
    }

    public IReadOnlyList<ColumnValueViewModel> Columns { get; }

    public RecoveredRow Model => _row;
}
