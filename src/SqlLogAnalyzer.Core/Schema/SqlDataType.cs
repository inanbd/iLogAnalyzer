namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// The SQL Server system data types understood by the record decoder.
    /// The values intentionally mirror <c>sys.types</c> naming so schemas imported
    /// from a live catalog map across cleanly.
    /// </summary>
    public enum SqlDataType
    {
        Unknown = 0,

        // Exact numerics (fixed length)
        Bit,
        TinyInt,
        SmallInt,
        Int,
        BigInt,
        Decimal,   // decimal / numeric (p, s)
        Numeric,
        SmallMoney,
        Money,

        // Approximate numerics (fixed length)
        Real,      // float(24)  -> 4 bytes
        Float,     // float(53)  -> 8 bytes

        // Date and time (fixed length)
        Date,           // 3 bytes
        Time,           // 3-5 bytes (scale dependent)
        SmallDateTime,  // 4 bytes
        DateTime,       // 8 bytes
        DateTime2,      // 6-8 bytes (scale dependent)
        DateTimeOffset, // 8-10 bytes (scale dependent)

        // Character strings
        Char,      // fixed
        VarChar,   // variable
        Text,      // LOB (off-row)

        // Unicode character strings
        NChar,     // fixed
        NVarChar,  // variable
        NText,     // LOB (off-row)

        // Binary strings
        Binary,     // fixed
        VarBinary,  // variable
        Image,      // LOB (off-row)

        // Other
        UniqueIdentifier, // 16 bytes
        Xml,              // stored like nvarchar(max) / LOB
        SqlVariant,       // header + payload (partial support)
    }
}
