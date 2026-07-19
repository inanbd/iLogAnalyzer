using System.Collections.Generic;

namespace SqlLogAnalyzer.Core.Logging
{
    /// <summary>
    /// Transaction-log operation codes (the <c>LOP_*</c> values surfaced by fn_dblog).
    /// The numeric values are the operation byte found in the physical log-record header;
    /// the DML values (Insert/Delete/Modify) are verified against real SQL Server 2022
    /// logs, the remainder are the well-known catalog values kept for classification and
    /// display.
    /// </summary>
    public enum LogOperation : byte
    {
        Unknown = 0x00,
        InsertRows = 0x02,       // LOP_INSERT_ROWS  (verified)
        DeleteRows = 0x03,       // LOP_DELETE_ROWS  (verified)
        ModifyRow = 0x04,        // LOP_MODIFY_ROW   (verified position; UPDATE deltas)
        ModifyColumns = 0x05,    // LOP_MODIFY_COLUMNS
        BeginTransaction = 0x80, // LOP_BEGIN_XACT
        CommitTransaction = 0x81,// LOP_COMMIT_XACT
        AbortTransaction = 0x82, // LOP_ABORT_XACT
    }

    /// <summary>Human-readable names and DML classification for <see cref="LogOperation"/>.</summary>
    public static class LogOperations
    {
        private static readonly Dictionary<LogOperation, string> Names = new Dictionary<LogOperation, string>
        {
            [LogOperation.InsertRows] = "LOP_INSERT_ROWS",
            [LogOperation.DeleteRows] = "LOP_DELETE_ROWS",
            [LogOperation.ModifyRow] = "LOP_MODIFY_ROW",
            [LogOperation.ModifyColumns] = "LOP_MODIFY_COLUMNS",
            [LogOperation.BeginTransaction] = "LOP_BEGIN_XACT",
            [LogOperation.CommitTransaction] = "LOP_COMMIT_XACT",
            [LogOperation.AbortTransaction] = "LOP_ABORT_XACT",
        };

        public static string Name(LogOperation op) =>
            Names.TryGetValue(op, out string? n) ? n : $"LOP_0x{(byte)op:X2}";

        /// <summary>True for operations that carry a full row image (INSERT / DELETE).</summary>
        public static bool CarriesRowImage(LogOperation op) =>
            op == LogOperation.InsertRows || op == LogOperation.DeleteRows;

        /// <summary>Maps a DML operation to the SQL verb it represents.</summary>
        public static string SqlVerb(LogOperation op)
        {
            switch (op)
            {
                case LogOperation.InsertRows: return "INSERT";
                case LogOperation.DeleteRows: return "DELETE";
                case LogOperation.ModifyRow:
                case LogOperation.ModifyColumns: return "UPDATE";
                default: return "?";
            }
        }
    }
}
