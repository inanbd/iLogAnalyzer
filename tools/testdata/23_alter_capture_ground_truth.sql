/*
    Ground truth for dataset 3: SQL Server's own interpretation of every row
    image the DDL-evolving Orders table produced.

    Columns:  Operation | AllocUnitName | CurrentLSN | RowImageHex

    RowImageHex is [RowLog Contents 0] in hex (CONVERT style 2 => no 0x prefix).
    For LOP_INSERT_ROWS / LOP_DELETE_ROWS that is the full physical record image
    of the inserted / deleted row — in whichever layout was current when the row
    was written, which is the entire point of this dataset.
*/
SET NOCOUNT ON;
USE AlterTest;
GO

SELECT
    Operation + '|' +
    ISNULL(AllocUnitName, '') + '|' +
    [Current LSN] + '|' +
    ISNULL(CONVERT(VARCHAR(MAX), [RowLog Contents 0], 2), '')
FROM fn_dblog(NULL, NULL)
WHERE Operation IN ('LOP_INSERT_ROWS', 'LOP_DELETE_ROWS', 'LOP_MODIFY_ROW')
  AND AllocUnitName LIKE 'dbo.Orders%'
ORDER BY [Current LSN];
GO
