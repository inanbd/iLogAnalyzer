/*
    Dumps the PHYSICAL column layout SQL Server is actually using for dbo.Orders
    right now. This is the ground truth for how a record is laid out on disk, and
    it is deliberately not the same thing as the table's CREATE TABLE definition:

      leaf_offset > 0   fixed-length column, stored at this byte offset in the
                        record's fixed region
      leaf_offset < 0   variable-length column; its ordinal in the variable-column
                        array is ABS(leaf_offset)
      is_dropped = 1    the column was dropped by ALTER TABLE but its slot is
                        still reserved in the record

    Emitted pipe-delimited so the analyzer's schema can be diffed against it.
    Columns: Ordinal|Name|TypeName|MaxLen|Precision|Scale|LeafOffset|NullBit|BitPos|IsDropped
*/
SET NOCOUNT ON;
USE AlterTest;
GO

SELECT
    CAST(pc.partition_column_id AS VARCHAR(10)) + '|' +
    ISNULL(c.name, '(dropped)') + '|' +
    ISNULL(t.name, CAST(pc.system_type_id AS VARCHAR(10))) + '|' +
    CAST(pc.max_length AS VARCHAR(10)) + '|' +
    CAST(pc.precision AS VARCHAR(10)) + '|' +
    CAST(pc.scale AS VARCHAR(10)) + '|' +
    CAST(pc.leaf_offset AS VARCHAR(10)) + '|' +
    CAST(pc.leaf_null_bit AS VARCHAR(10)) + '|' +
    CAST(ISNULL(pc.leaf_bit_position, 0) AS VARCHAR(10)) + '|' +
    CAST(pc.is_dropped AS VARCHAR(1))
FROM sys.system_internals_partition_columns pc
JOIN sys.partitions p
    ON p.partition_id = pc.partition_id
LEFT JOIN sys.columns c
    ON c.object_id = p.object_id AND c.column_id = pc.partition_column_id
LEFT JOIN sys.types t
    ON t.system_type_id = pc.system_type_id AND t.user_type_id = t.system_type_id
WHERE p.object_id = OBJECT_ID('dbo.Orders')
  AND p.index_id IN (0, 1)
ORDER BY pc.partition_column_id;
GO
