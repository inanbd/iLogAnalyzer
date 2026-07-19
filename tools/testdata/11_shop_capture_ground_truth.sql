/*
    Ground-truth capture for the ShopDB dataset. Same format as
    02_capture_ground_truth.sql:  Operation | AllocUnitName | CurrentLSN | RowImageHex

    MODIFY operations are captured too so UPDATE behavior can be studied; their
    [RowLog Contents 0] is a byte fragment, not a full row image.
*/
SET NOCOUNT ON;
USE ShopDB;
GO

SELECT
    Operation + '|' +
    ISNULL(AllocUnitName, '') + '|' +
    [Current LSN] + '|' +
    ISNULL(CONVERT(VARCHAR(MAX), [RowLog Contents 0], 2), '')
FROM fn_dblog(NULL, NULL)
WHERE Operation IN ('LOP_INSERT_ROWS', 'LOP_DELETE_ROWS', 'LOP_MODIFY_ROW', 'LOP_MODIFY_COLUMNS')
  AND (AllocUnitName LIKE 'sales.Orders%' OR AllocUnitName LIKE 'ref.Products%')
ORDER BY AllocUnitName, [Current LSN];
GO
