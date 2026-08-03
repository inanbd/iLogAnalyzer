using System;
using System.Collections.Generic;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Core.TypeSystem;

namespace SqlLogAnalyzer.Core.Records
{
    /// <summary>Raised when a byte buffer does not match the expected physical record layout.</summary>
    public sealed class RecordParseException : Exception
    {
        public RecordParseException(string message) : base(message) { }
    }

    /// <summary>
    /// Decodes a SQL Server physical (FixedVar) data record into typed column values.
    ///
    /// This is the format of an in-row data record on a data page AND the format of the
    /// row image carried by <c>LOP_INSERT_ROWS</c> / <c>LOP_DELETE_ROWS</c> log records,
    /// which is what makes deleted-row recovery possible.
    ///
    /// Record layout (uncompressed / non-sparse):
    ///   [0]      Status Bits A
    ///   [1]      Status Bits B
    ///   [2..4)   ushort: offset to the column-count field (= end of fixed data)
    ///   [4..F)   fixed-length column data
    ///   [F..F+2) ushort: total column count (N)
    ///   [F+2..]  NULL bitmap, ceil(N/8) bytes
    ///   (if variable columns present)
    ///   [..]     ushort: variable column count (M)
    ///   [..]     M x ushort: variable column end offsets
    ///   [..]     variable-length column data
    /// </summary>
    public static class DataRecordParser
    {
        private const byte StatusA_HasNullBitmap = 0x10;
        private const byte StatusA_HasVariableColumns = 0x20;
        private const ushort ComplexColumnFlag = 0x8000; // high bit of a variable offset => off-row / row-overflow pointer

        /// <summary>Parses only the record's header status, without decoding any column.</summary>
        public static RecordType PeekRecordType(ReadOnlySpan<byte> record)
        {
            if (record.Length < 4) throw new RecordParseException("Record buffer too small to contain a header.");
            return (RecordType)((record[0] >> 1) & 0x07);
        }

        /// <summary>Decodes a physical record against the supplied table schema.</summary>
        public static DataRecord Parse(ReadOnlySpan<byte> record, TableSchema schema)
        {
            if (schema == null) throw new ArgumentNullException(nameof(schema));
            if (record.Length < 4) throw new RecordParseException("Record buffer too small to contain a header.");

            byte statusA = record[0];
            var recordType = (RecordType)((statusA >> 1) & 0x07);
            bool hasNullBitmap = (statusA & StatusA_HasNullBitmap) != 0;
            bool hasVariable = (statusA & StatusA_HasVariableColumns) != 0;

            int columnCountOffset = new SpanReader(record).PeekAndReadUInt16(2);
            if (columnCountOffset < 4 || columnCountOffset + 2 > record.Length)
            {
                throw new RecordParseException(
                    $"Column-count offset {columnCountOffset} is outside the {record.Length}-byte record.");
            }

            ushort embeddedColumnCount = new SpanReader(record).PeekAndReadUInt16(columnCountOffset);

            // The record's own column count sized the NULL bitmap when the row was written,
            // so it — not the schema — decides how many bytes the bitmap occupies and hence
            // where the variable-length section begins. Trusting the schema here would
            // misplace the entire variable section for any row whose layout differs from
            // the schema's, which is exactly what happens after an ALTER TABLE: a row
            // written before an ADD COLUMN has fewer columns than the schema, and a schema
            // that omits a dropped column's still-reserved slot has fewer than the row.
            int layoutColumnCount = embeddedColumnCount;
            int nullBitmapStart = columnCountOffset + 2;
            if (layoutColumnCount <= 0 ||
                nullBitmapStart + (layoutColumnCount + 7) / 8 > record.Length)
            {
                // Implausible count (truncated or not actually a record of this shape):
                // fall back to the schema so a best-effort decode is still attempted.
                layoutColumnCount = schema.Columns.Count;
            }

            ushort declaredColumnCount = (ushort)layoutColumnCount;

            // NULL bitmap
            int nullBitmapBytes = hasNullBitmap ? (layoutColumnCount + 7) / 8 : 0;
            ReadOnlySpan<byte> nullBitmap = hasNullBitmap
                ? Slice(record, nullBitmapStart, nullBitmapBytes)
                : ReadOnlySpan<byte>.Empty;

            // Variable-length section
            int variableCount = 0;
            int offsetArrayStart = 0;
            int variableDataStart = 0;
            int afterNullBitmap = nullBitmapStart + nullBitmapBytes;
            if (hasVariable && afterNullBitmap + 2 <= record.Length)
            {
                variableCount = new SpanReader(record).PeekAndReadUInt16(afterNullBitmap);
                offsetArrayStart = afterNullBitmap + 2;
                variableDataStart = offsetArrayStart + variableCount * 2;
            }

            var decoded = new List<DecodedColumn>(schema.Columns.Count);
            int fixedOffset = 4;
            int variableSlot = 0;
            int bitByteOffset = -1;
            int bitPosition = 8; // >= 8 forces a fresh packed byte on the next bit column

            foreach (ColumnSchema column in schema.Columns)
            {
                // A column beyond the record's own column count did not exist when this row
                // was written — an ALTER TABLE ADD COLUMN created it later. It has no slot
                // here at all, so it must not consume one, and it is "not stored" rather
                // than NULL: SQL Server would have served its default from metadata.
                if (column.Ordinal >= declaredColumnCount)
                {
                    decoded.Add(new DecodedColumn(column, SqlValue.NotStored));
                    continue;
                }

                bool isNull = hasNullBitmap && IsNullBit(nullBitmap, column.Ordinal);

                SqlValue value;

                if (column.DataType == SqlDataType.Bit)
                {
                    // Consume a packed bit slot regardless of NULL so following columns stay aligned.
                    if (bitPosition >= 8)
                    {
                        bitByteOffset = fixedOffset;
                        fixedOffset += 1;
                        bitPosition = 0;
                    }

                    bool bitValue = bitByteOffset < record.Length && ((record[bitByteOffset] >> bitPosition) & 1) != 0;
                    bitPosition++;
                    value = isNull ? SqlValue.Null : SqlTypeReader.DecodeBit(bitValue);
                }
                else if (column.IsFixedLength)
                {
                    bitPosition = 8; // a non-bit column ends any bit run
                    int len = column.FixedLength;
                    ReadOnlySpan<byte> slice = fixedOffset + len <= record.Length
                        ? record.Slice(fixedOffset, len)
                        : ReadOnlySpan<byte>.Empty;
                    fixedOffset += len; // fixed slot is reserved even when NULL

                    value = isNull || slice.Length < len
                        ? SqlValue.Null
                        : SqlTypeReader.Decode(column, slice);
                }
                else
                {
                    bitPosition = 8;
                    value = DecodeVariable(record, column, ref variableSlot, variableCount, offsetArrayStart,
                        variableDataStart, isNull);
                }

                decoded.Add(new DecodedColumn(column, value));
            }

            // Total record length: the end of the last variable column, or the end of
            // the NULL bitmap when there are no variable columns.
            int byteLength = afterNullBitmap;
            if (hasVariable && variableCount > 0)
            {
                byteLength = new SpanReader(record).PeekAndReadUInt16(offsetArrayStart + (variableCount - 1) * 2) & ~ComplexColumnFlag;
            }

            // How far the record must reach on structure alone: past the fixed region, the
            // column count, the NULL bitmap and the whole variable-offset array. Unlike
            // byteLength this is derived from counts rather than from a stored offset, so
            // it survives a corrupted offset entry — which matters because the length is
            // otherwise used to judge whether the image was corrupted in the first place.
            int structuralEnd = hasVariable && variableCount > 0 ? variableDataStart : afterNullBitmap;

            return new DataRecord(recordType, decoded, declaredColumnCount, byteLength, structuralEnd);
        }

        private static SqlValue DecodeVariable(
            ReadOnlySpan<byte> record,
            ColumnSchema column,
            ref int variableSlot,
            int variableCount,
            int offsetArrayStart,
            int variableDataStart,
            bool isNull)
        {
            if (variableSlot >= variableCount)
            {
                // No slot in the offset array => trailing column omitted by the engine => NULL.
                return SqlValue.Null;
            }

            int slot = variableSlot++;
            ushort rawEnd = new SpanReader(record).PeekAndReadUInt16(offsetArrayStart + slot * 2);
            bool complex = (rawEnd & ComplexColumnFlag) != 0;
            int end = rawEnd & ~ComplexColumnFlag;
            int start = slot == 0
                ? variableDataStart
                : (new SpanReader(record).PeekAndReadUInt16(offsetArrayStart + (slot - 1) * 2) & ~ComplexColumnFlag);

            if (isNull) return SqlValue.Null;
            if (complex) return SqlValue.Unsupported("off-row / row-overflow pointer");
            if (start < 0 || end < start || end > record.Length)
            {
                return SqlValue.Unsupported("variable column offset out of range");
            }

            ReadOnlySpan<byte> slice = record.Slice(start, end - start);
            return SqlTypeReader.Decode(column, slice);
        }

        private static bool IsNullBit(ReadOnlySpan<byte> nullBitmap, int ordinal)
        {
            int byteIndex = ordinal / 8;
            if (byteIndex >= nullBitmap.Length) return false;
            int bitIndex = ordinal % 8;
            return ((nullBitmap[byteIndex] >> bitIndex) & 1) != 0;
        }

        private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> buffer, int start, int length)
        {
            if (start < 0 || length < 0 || start + length > buffer.Length)
            {
                throw new RecordParseException(
                    $"Slice [{start}, {start + length}) is outside the {buffer.Length}-byte record.");
            }

            return buffer.Slice(start, length);
        }
    }
}
