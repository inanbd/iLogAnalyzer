/*
    Compares the rows the recovery script put back into the live AlterTest database
    against the values SQL Server itself held for them before they were deleted
    (AlterVerify, captured by 20_alter_era1.sql / 21_alter_ddl_and_era2.sql).

    The comparison is column by column, and it accounts for what a restore into the
    CURRENT table can and cannot carry:

      * Weight and Notes were dropped, so their data — although the analyzer does
        recover it out of the old-layout images — has no column to go back into and is
        not compared here.
      * Priority, ShippedOn and Comment were added after the Era-1 rows were written,
        so those rows have no stored value for them. A correct restore omits the
        columns and lets the table's own DEFAULT apply: Priority = 5, the others NULL.

    Emits one line per expected row: MATCH, DIFF (with the offending columns) or
    MISSING, then a summary.
*/
SET NOCOUNT ON;
GO

USE AlterTest;
GO

WITH Expected AS
(
    -- Rows written under the ORIGINAL layout. Their post-restore values for the three
    -- later-added columns are the table's defaults, not stored data.
    SELECT e.OrderId, e.CustomerId, e.IsPaid, e.IsShipped, e.Quantity, e.UnitPrice,
           e.Discount, e.OrderDate, e.PlacedAt, e.TrackingId, e.Region, e.CustomerName, e.Sku,
           CAST(5 AS TINYINT) AS Priority, CAST(NULL AS DATE) AS ShippedOn, CAST(NULL AS VARCHAR(50)) AS Comment
    FROM AlterVerify.dbo.Era1Rows e
    WHERE e.OrderId IN (7, 23, 42, 58, 91, 12, 77)

    UNION ALL

    -- Rows inserted AFTER the schema change: every current column is stored data.
    SELECT e.OrderId, e.CustomerId, e.IsPaid, e.IsShipped, e.Quantity, e.UnitPrice,
           e.Discount, e.OrderDate, e.PlacedAt, e.TrackingId, e.Region, e.CustomerName, e.Sku,
           e.Priority, e.ShippedOn, e.Comment
    FROM AlterVerify.dbo.Era2Rows e
    WHERE e.OrderId IN (101, 103, 105)

    UNION ALL

    -- The row an UPDATE rewrote after the schema change.
    SELECT e.OrderId, e.CustomerId, e.IsPaid, e.IsShipped, e.Quantity, e.UnitPrice,
           e.Discount, e.OrderDate, e.PlacedAt, e.TrackingId, e.Region, e.CustomerName, e.Sku,
           e.Priority, e.ShippedOn, e.Comment
    FROM AlterVerify.dbo.Era2UpdatedRow e
),
Diffs AS
(
    SELECT x.OrderId, d.ColumnName
    FROM Expected x
    LEFT JOIN dbo.Orders r ON r.OrderId = x.OrderId
    CROSS APPLY (VALUES
        ('CustomerId',   CAST(x.CustomerId   AS NVARCHAR(60)), CAST(r.CustomerId   AS NVARCHAR(60))),
        ('IsPaid',       CAST(x.IsPaid       AS NVARCHAR(60)), CAST(r.IsPaid       AS NVARCHAR(60))),
        ('IsShipped',    CAST(x.IsShipped    AS NVARCHAR(60)), CAST(r.IsShipped    AS NVARCHAR(60))),
        ('Quantity',     CAST(x.Quantity     AS NVARCHAR(60)), CAST(r.Quantity     AS NVARCHAR(60))),
        ('UnitPrice',    CAST(x.UnitPrice    AS NVARCHAR(60)), CAST(r.UnitPrice    AS NVARCHAR(60))),
        ('Discount',     CAST(x.Discount     AS NVARCHAR(60)), CAST(r.Discount     AS NVARCHAR(60))),
        ('OrderDate',    CONVERT(NVARCHAR(60), x.OrderDate, 23),  CONVERT(NVARCHAR(60), r.OrderDate, 23)),
        ('PlacedAt',     CONVERT(NVARCHAR(60), x.PlacedAt, 121),  CONVERT(NVARCHAR(60), r.PlacedAt, 121)),
        ('TrackingId',   CAST(x.TrackingId   AS NVARCHAR(60)), CAST(r.TrackingId   AS NVARCHAR(60))),
        ('Region',       CAST(x.Region       AS NVARCHAR(60)), CAST(r.Region       AS NVARCHAR(60))),
        ('CustomerName', CAST(x.CustomerName AS NVARCHAR(60)), CAST(r.CustomerName AS NVARCHAR(60))),
        ('Sku',          CAST(x.Sku          AS NVARCHAR(60)), CAST(r.Sku          AS NVARCHAR(60))),
        ('Priority',     CAST(x.Priority     AS NVARCHAR(60)), CAST(r.Priority     AS NVARCHAR(60))),
        ('ShippedOn',    CONVERT(NVARCHAR(60), x.ShippedOn, 23), CONVERT(NVARCHAR(60), r.ShippedOn, 23)),
        ('Comment',      CAST(x.Comment      AS NVARCHAR(60)), CAST(r.Comment      AS NVARCHAR(60)))
    ) AS d(ColumnName, Want, Got)
    WHERE r.OrderId IS NOT NULL
      AND (d.Want <> d.Got
           OR (d.Want IS NULL AND d.Got IS NOT NULL)
           OR (d.Want IS NOT NULL AND d.Got IS NULL))
)
SELECT CASE
         WHEN r.OrderId IS NULL THEN 'MISSING|' + CAST(x.OrderId AS VARCHAR(10)) + '|row was not restored'
         WHEN NOT EXISTS (SELECT 1 FROM Diffs d WHERE d.OrderId = x.OrderId)
              THEN 'MATCH  |' + CAST(x.OrderId AS VARCHAR(10))
         ELSE 'DIFF   |' + CAST(x.OrderId AS VARCHAR(10)) + '|' +
              STUFF((SELECT ', ' + d.ColumnName FROM Diffs d
                     WHERE d.OrderId = x.OrderId ORDER BY d.ColumnName FOR XML PATH('')), 1, 2, '')
       END
FROM Expected x
LEFT JOIN dbo.Orders r ON r.OrderId = x.OrderId
ORDER BY x.OrderId;
GO

/*  Summary: how many of the 11 deleted rows came back exactly right.  */
WITH Expected AS
(
    SELECT OrderId FROM AlterVerify.dbo.Era1Rows WHERE OrderId IN (7, 23, 42, 58, 91, 12, 77)
    UNION ALL SELECT OrderId FROM AlterVerify.dbo.Era2Rows WHERE OrderId IN (101, 103, 105)
    UNION ALL SELECT OrderId FROM AlterVerify.dbo.Era2UpdatedRow
)
SELECT 'SUMMARY|expected=' + CAST(COUNT(*) AS VARCHAR(10))
     + '|restored=' + CAST(SUM(CASE WHEN r.OrderId IS NOT NULL THEN 1 ELSE 0 END) AS VARCHAR(10))
FROM Expected x
LEFT JOIN dbo.Orders r ON r.OrderId = x.OrderId;
GO
