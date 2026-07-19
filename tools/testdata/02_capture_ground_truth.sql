/*
    Emits one pipe-delimited line per relevant log record so the offline decoder's
    output can be diffed against SQL Server's own interpretation of the log.

    Columns:  Operation | AllocUnitName | CurrentLSN | RowImageHex

    RowImageHex is [RowLog Contents 0] in hex (CONVERT style 2 => no 0x prefix).
    For LOP_INSERT_ROWS / LOP_DELETE_ROWS this is the full physical record image
    of the inserted / deleted row.
*/
SET NOCOUNT ON;
USE RecoveryTest;
GO

SELECT
    Operation + '|' +
    ISNULL(AllocUnitName, '') + '|' +
    [Current LSN] + '|' +
    ISNULL(CONVERT(VARCHAR(MAX), [RowLog Contents 0], 2), '')
FROM fn_dblog(NULL, NULL)
WHERE Operation IN ('LOP_INSERT_ROWS', 'LOP_DELETE_ROWS')
  AND (AllocUnitName LIKE 'dbo.Employees%' OR AllocUnitName LIKE 'dbo.TypeSamples%')
ORDER BY AllocUnitName, [Current LSN];
GO
