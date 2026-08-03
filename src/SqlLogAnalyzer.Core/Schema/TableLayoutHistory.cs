using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Reconstructs every physical layout a table has had over its life by replaying its
    /// <c>ALTER TABLE</c> history on top of its <c>CREATE TABLE</c> definition.
    ///
    /// This matters because a transaction log outlives a schema. <c>ALTER TABLE ADD
    /// COLUMN</c> and <c>DROP COLUMN</c> are metadata-only in SQL Server: existing rows are
    /// never rewritten. So a log that spans a schema change holds row images in several
    /// different physical layouts for one table, and a row deleted today may well have been
    /// written under a layout that no longer matches the table's current definition. Decode
    /// it with today's definition and every column past the change is read from the wrong
    /// bytes — usually without any error, because the bytes still decode to *something*.
    ///
    /// The replay rules below are the storage engine's actual behaviour, verified against
    /// <c>sys.system_internals_partition_columns</c> on SQL Server 2022:
    ///
    ///   * DROP COLUMN keeps the column's storage. A fixed-length column keeps its byte
    ///     range, a variable-length column keeps its ordinal, and both keep their
    ///     NULL-bitmap bit and their place in the record's column count.
    ///   * ADD COLUMN appends. A fixed-length column goes after the current end of the
    ///     fixed region — never into the hole left by a dropped column — and a
    ///     variable-length column takes the next variable ordinal.
    ///
    /// Both facts hold until the table (or its clustered index) is rebuilt, which is what
    /// actually reclaims dropped space. A rebuild compacts the layout, and no layout
    /// derived from DDL alone can predict the result; see the note on <see cref="Versions"/>.
    /// </summary>
    public sealed class TableLayoutHistory
    {
        private readonly List<Step> _steps = new List<Step>();
        private readonly List<ColumnSchema> _current;
        private readonly string _name;
        private readonly string _schemaName;

        /// <summary>Starts a history from the table's original CREATE TABLE layout.</summary>
        public TableLayoutHistory(TableSchema created)
        {
            if (created == null) throw new ArgumentNullException(nameof(created));
            _name = created.Name;
            _schemaName = created.SchemaName;
            _current = new List<ColumnSchema>(created.Columns);
            _steps.Add(new Step(Snapshot(), "as created"));
        }

        /// <summary>The table this history describes.</summary>
        public string QualifiedName => _schemaName + "." + _name;

        /// <summary>Applies an <c>ALTER TABLE ... ADD</c>: the columns are appended to the layout.</summary>
        public void AddColumns(IEnumerable<ColumnSchema> columns)
        {
            if (columns == null) throw new ArgumentNullException(nameof(columns));
            var added = new List<string>();
            foreach (ColumnSchema c in columns)
            {
                _current.Add(Renumber(c, _current.Count, c.IsDropped));
                added.Add(c.Name);
            }

            if (added.Count == 0) return;
            _steps.Add(new Step(Snapshot(), "added " + string.Join(", ", added.ToArray())));
        }

        /// <summary>
        /// Applies an <c>ALTER TABLE ... DROP COLUMN</c>: the columns stay in the layout as
        /// reserved placeholders, because that is what the storage engine does.
        /// </summary>
        public void DropColumns(IEnumerable<string> columnNames)
        {
            if (columnNames == null) throw new ArgumentNullException(nameof(columnNames));
            var dropped = new List<string>();
            foreach (string name in columnNames)
            {
                for (int i = 0; i < _current.Count; i++)
                {
                    if (!_current[i].IsDropped &&
                        string.Equals(_current[i].Name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        _current[i] = Renumber(_current[i], i, dropped: true);
                        dropped.Add(name);
                        break;
                    }
                }
            }

            if (dropped.Count == 0) return;
            _steps.Add(new Step(Snapshot(), "dropped " + string.Join(", ", dropped.ToArray())));
        }

        /// <summary>
        /// Every physically distinct layout the table has had, oldest first, each labelled
        /// with the change that produced it.
        ///
        /// Layouts that are byte-for-byte indistinguishable from their predecessor are
        /// merged into it, because nothing in a row image could tell them apart: a DROP
        /// COLUMN on its own changes no offset, no ordinal and no column count. The merged
        /// layout keeps the earlier version's column names, so a row written before the
        /// drop still reports the dropped column's data under its real name. The cost of
        /// that choice is that a row written in the window *between* a drop and the next
        /// add — if any exist — will show the dropped column's stale bytes as though the
        /// column were still live. The log cannot distinguish those two cases.
        /// </summary>
        public IReadOnlyList<TableSchema> Versions
        {
            get
            {
                var result = new List<TableSchema>();
                var pendingSteps = new List<string>();
                string? keptSignature = null;
                int version = 0;

                foreach (Step step in _steps)
                {
                    string signature = PhysicalSignature(step.Columns);
                    if (signature == keptSignature)
                    {
                        // Indistinguishable from the layout already kept; remember the
                        // change so the *next* distinct layout can describe itself fully.
                        pendingSteps.Add(step.Description);
                        continue;
                    }

                    version++;
                    pendingSteps.Add(step.Description);
                    string label = "v" + version.ToString(System.Globalization.CultureInfo.InvariantCulture)
                                 + " " + string.Join("; ", pendingSteps.ToArray());
                    result.Add(new TableSchema(_name, step.Columns, _schemaName, label));
                    keptSignature = signature;
                    pendingSteps.Clear();
                }

                return new ReadOnlyCollection<TableSchema>(result);
            }
        }

        private ReadOnlyCollection<ColumnSchema> Snapshot() =>
            new ReadOnlyCollection<ColumnSchema>(new List<ColumnSchema>(_current));

        private static ColumnSchema Renumber(ColumnSchema c, int ordinal, bool dropped) => new ColumnSchema(
            c.Name, c.DataType, ordinal, c.IsNullable, c.MaxLength, c.Precision, c.Scale, c.IsIdentity, dropped);

        /// <summary>
        /// A layout's on-disk fingerprint: everything that affects how bytes are read, and
        /// nothing that does not. Column names and dropped-ness are deliberately excluded —
        /// they change what a value is *called*, not where it lives.
        /// </summary>
        private static string PhysicalSignature(IReadOnlyList<ColumnSchema> columns)
        {
            var sb = new StringBuilder();
            foreach (ColumnSchema c in columns)
            {
                sb.Append((int)c.DataType).Append(':')
                  .Append(c.IsVariableLength ? -1 : c.FixedLength).Append(':')
                  .Append(c.MaxLength).Append(':')
                  .Append(c.Precision).Append(':')
                  .Append(c.Scale).Append('|');
            }

            return sb.ToString();
        }

        private sealed class Step
        {
            public Step(ReadOnlyCollection<ColumnSchema> columns, string description)
            {
                Columns = columns;
                Description = description;
            }

            public ReadOnlyCollection<ColumnSchema> Columns { get; }
            public string Description { get; }
        }
    }
}
