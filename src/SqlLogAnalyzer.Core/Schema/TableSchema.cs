using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// An ordered set of columns describing one table (or index) whose records the
    /// decoder should interpret. Columns must be supplied in physical order because
    /// the NULL bitmap and the fixed/variable region layout both depend on it.
    /// </summary>
    public sealed class TableSchema
    {
        private readonly ReadOnlyCollection<ColumnSchema> _columns;

        public TableSchema(string name, IEnumerable<ColumnSchema> columns, string? schemaName = null)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            SchemaName = schemaName ?? "dbo";
            var list = (columns ?? throw new ArgumentNullException(nameof(columns))).ToList();
            if (list.Count == 0)
            {
                throw new ArgumentException("A table schema must contain at least one column.", nameof(columns));
            }

            _columns = new ReadOnlyCollection<ColumnSchema>(list);
        }

        /// <summary>Table name.</summary>
        public string Name { get; }

        /// <summary>Owning schema (defaults to <c>dbo</c>).</summary>
        public string SchemaName { get; }

        /// <summary><c>schema.table</c> qualified name.</summary>
        public string QualifiedName => $"{SchemaName}.{Name}";

        /// <summary>Columns in physical order.</summary>
        public IReadOnlyList<ColumnSchema> Columns => _columns;

        /// <summary>True when any column is an IDENTITY column.</summary>
        public bool HasIdentityColumn
        {
            get
            {
                foreach (ColumnSchema c in _columns)
                {
                    if (c.IsIdentity) return true;
                }

                return false;
            }
        }

        /// <summary>Starts a fluent builder for constructing a schema by hand or from a catalog.</summary>
        public static Builder Create(string name, string? schemaName = null) => new Builder(name, schemaName);

        /// <summary>Fluent helper that assigns column ordinals automatically in declaration order.</summary>
        public sealed class Builder
        {
            private readonly string _name;
            private readonly string? _schemaName;
            private readonly List<ColumnSchema> _columns = new List<ColumnSchema>();

            internal Builder(string name, string? schemaName)
            {
                _name = name;
                _schemaName = schemaName;
            }

            private Builder Add(string name, SqlDataType type, bool nullable, int maxLength = 0, byte precision = 0, byte scale = 0, bool identity = false)
            {
                _columns.Add(new ColumnSchema(name, type, _columns.Count, nullable, maxLength, precision, scale, identity));
                return this;
            }

            public Builder Bit(string name, bool nullable = true) => Add(name, SqlDataType.Bit, nullable);
            public Builder TinyInt(string name, bool nullable = true, bool identity = false) => Add(name, SqlDataType.TinyInt, nullable, identity: identity);
            public Builder SmallInt(string name, bool nullable = true, bool identity = false) => Add(name, SqlDataType.SmallInt, nullable, identity: identity);
            public Builder Int(string name, bool nullable = true, bool identity = false) => Add(name, SqlDataType.Int, nullable, identity: identity);
            public Builder BigInt(string name, bool nullable = true, bool identity = false) => Add(name, SqlDataType.BigInt, nullable, identity: identity);
            public Builder Real(string name, bool nullable = true) => Add(name, SqlDataType.Real, nullable);
            public Builder Float(string name, bool nullable = true) => Add(name, SqlDataType.Float, nullable);
            public Builder Money(string name, bool nullable = true) => Add(name, SqlDataType.Money, nullable);
            public Builder SmallMoney(string name, bool nullable = true) => Add(name, SqlDataType.SmallMoney, nullable);
            public Builder Decimal(string name, byte precision, byte scale, bool nullable = true, bool identity = false)
                => Add(name, SqlDataType.Decimal, nullable, precision: precision, scale: scale, identity: identity);

            public Builder Date(string name, bool nullable = true) => Add(name, SqlDataType.Date, nullable);
            public Builder Time(string name, byte scale = 7, bool nullable = true) => Add(name, SqlDataType.Time, nullable, scale: scale);
            public Builder SmallDateTime(string name, bool nullable = true) => Add(name, SqlDataType.SmallDateTime, nullable);
            public Builder DateTime(string name, bool nullable = true) => Add(name, SqlDataType.DateTime, nullable);
            public Builder DateTime2(string name, byte scale = 7, bool nullable = true) => Add(name, SqlDataType.DateTime2, nullable, scale: scale);
            public Builder DateTimeOffset(string name, byte scale = 7, bool nullable = true) => Add(name, SqlDataType.DateTimeOffset, nullable, scale: scale);

            public Builder Char(string name, int length, bool nullable = true) => Add(name, SqlDataType.Char, nullable, maxLength: length);
            public Builder VarChar(string name, int length, bool nullable = true) => Add(name, SqlDataType.VarChar, nullable, maxLength: length);
            /// <param name="length">Character count; storage bytes are twice this.</param>
            public Builder NChar(string name, int length, bool nullable = true) => Add(name, SqlDataType.NChar, nullable, maxLength: length * 2);
            /// <param name="length">Character count; storage bytes are twice this.</param>
            public Builder NVarChar(string name, int length, bool nullable = true) => Add(name, SqlDataType.NVarChar, nullable, maxLength: length * 2);
            public Builder Binary(string name, int length, bool nullable = true) => Add(name, SqlDataType.Binary, nullable, maxLength: length);
            public Builder VarBinary(string name, int length, bool nullable = true) => Add(name, SqlDataType.VarBinary, nullable, maxLength: length);
            public Builder UniqueIdentifier(string name, bool nullable = true) => Add(name, SqlDataType.UniqueIdentifier, nullable);

            /// <summary>Adds a fully specified column (escape hatch for types the typed helpers do not cover).</summary>
            public Builder Column(string name, SqlDataType type, bool nullable = true, int maxLength = 0, byte precision = 0, byte scale = 0, bool identity = false)
                => Add(name, type, nullable, maxLength, precision, scale, identity);

            public TableSchema Build() => new TableSchema(_name, _columns, _schemaName);
        }
    }
}
