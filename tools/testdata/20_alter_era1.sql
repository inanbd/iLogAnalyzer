/*
    Dataset 3 for SqlLogAnalyzer: recovery across a schema change (DDL).

    This is the hard case. SQL Server's ALTER TABLE ADD/DROP COLUMN is a
    metadata-only operation: it does NOT rewrite existing rows. So after the
    ALTER, the log contains row images in *two different physical layouts* for
    one and the same table, and neither of them necessarily matches the table's
    current CREATE TABLE definition:

      * a row deleted BEFORE the ALTER carries the old layout;
      * a row inserted AFTER the ALTER carries the new layout;
      * a row that existed BEFORE the ALTER and is deleted AFTER it *still*
        carries the old layout, because nothing ever rewrote it;
      * a dropped column's bytes stay in the record and its slot stays reserved
        for new rows, so "drop" does not mean "the space went away".

    The timeline below is deliberately built so all four appear in one log.

      Era 1   create Orders (15 columns), insert 100 rows, delete 5
      DDL     drop 2 columns (one fixed, one variable), add 3 columns
      Era 2   insert 6 new-layout rows, delete 3 of them, delete 2 Era-1 rows,
              and update-then-delete one Era-1 row (forces materialisation of
              the added columns => a third layout variant)

    Data is pseudo-random but fully deterministic (a plain LCG over the row
    number), so re-running this script reproduces byte-identical rows.

    Heap table, no clustered index, so physical column order is unambiguous.
*/
SET NOCOUNT ON;
GO

IF DB_ID('AlterTest') IS NOT NULL
BEGIN
    ALTER DATABASE AlterTest SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE AlterTest;
END
GO

CREATE DATABASE AlterTest;
GO
ALTER DATABASE AlterTest SET RECOVERY FULL;
GO
USE AlterTest;
GO

/* ---------------------------------------------------------------- Era 1 --- */

CREATE TABLE dbo.Orders
(
    OrderId      INT              NOT NULL,   -- fixed  4
    CustomerId   SMALLINT         NOT NULL,   -- fixed  2
    IsPaid       BIT              NOT NULL,   -- fixed  bit-packed
    IsShipped    BIT              NOT NULL,   -- fixed  bit-packed (same byte)
    Quantity     TINYINT          NOT NULL,   -- fixed  1
    UnitPrice    MONEY            NOT NULL,   -- fixed  8
    Discount     DECIMAL(9,4)     NOT NULL,   -- fixed  5
    Weight       REAL             NOT NULL,   -- fixed  4   <== DROPPED in the DDL step
    OrderDate    DATE             NOT NULL,   -- fixed  3
    PlacedAt     DATETIME2(3)     NOT NULL,   -- fixed  7
    TrackingId   UNIQUEIDENTIFIER NOT NULL,   -- fixed 16
    Region       CHAR(3)          NOT NULL,   -- fixed  3
    CustomerName VARCHAR(60)      NOT NULL,   -- variable
    Notes        NVARCHAR(100)        NULL,   -- variable   <== DROPPED in the DDL step
    Sku          VARCHAR(20)      NOT NULL    -- variable
);
GO

-- A full backup starts the log chain so nothing is truncated away underneath us.
BACKUP DATABASE AlterTest TO DISK = N'/var/opt/mssql/backup/AlterTest_full.bak' WITH INIT, FORMAT;
GO

/*
    100 rows of deterministic pseudo-random data.

    r1..r10 are independent streams from a linear congruential generator seeded
    with the row number, computed in BIGINT to avoid overflow. HASHBYTES gives a
    stable per-row GUID. Notes is NULL for roughly a third of the rows, which
    exercises a NULL *non-trailing* variable-length column.
*/
;WITH Nums AS
(
    SELECT TOP (100) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS i
    FROM sys.all_columns
),
Rand AS
(
    SELECT i,
           (i * 1103515245 + 12345)      % 2147483647 AS r1,
           (i * 1103515247 + 54321)      % 2147483647 AS r2,
           (i * 22695477   + 1)          % 2147483647 AS r3,
           (i * 69069      + 1234567)    % 2147483647 AS r4,
           (i * 214013     + 2531011)    % 2147483647 AS r5,
           (i * 1664525    + 1013904223) % 2147483647 AS r6,
           (i * 16807      + 7)          % 2147483647 AS r7,
           (i * 48271      + 11)         % 2147483647 AS r8,
           (i * 65539      + 17)         % 2147483647 AS r9,
           (i * 1103515245 + 999)        % 2147483647 AS r10
    FROM Nums
)
INSERT INTO dbo.Orders
    (OrderId, CustomerId, IsPaid, IsShipped, Quantity, UnitPrice, Discount,
     Weight, OrderDate, PlacedAt, TrackingId, Region, CustomerName, Notes, Sku)
SELECT
    i,
    CAST(1000 + ABS(r1) % 9000 AS SMALLINT),
    CAST(ABS(r2) % 2 AS BIT),
    CAST(ABS(r3) % 2 AS BIT),
    CAST(ABS(r4) % 256 AS TINYINT),
    CAST(ABS(r5) % 10000000 / 100.0 AS MONEY),
    CAST(ABS(r6) % 1000000  / 10000.0 AS DECIMAL(9,4)),
    CAST(ABS(r7) % 100000   / 100.0 AS REAL),
    DATEADD(DAY, ABS(r8) % 4000, '2015-01-01'),
    DATEADD(MILLISECOND, ABS(r9) % 86400000,
            CAST(DATEADD(DAY, ABS(r8) % 4000, '2015-01-01') AS DATETIME2(3))),
    CONVERT(UNIQUEIDENTIFIER, HASHBYTES('MD5', CAST(i AS VARCHAR(10)))),
    CHOOSE(1 + ABS(r10) % 4, 'EUR', 'APJ', 'AMR', 'LAT'),
    CHOOSE(1 + ABS(r1) % 6, 'Contoso', 'Fabrikam', 'Northwind Traders',
                            'Adventure Works Cycles', 'Wide World Importers', 'Tailspin Toys')
        + ' #' + CAST(i AS VARCHAR(3)),
    CASE WHEN ABS(r2) % 3 = 0 THEN NULL
         ELSE N'Order note ' + CAST(i AS NVARCHAR(3)) + N' — priorité normale ✔'
    END,
    'SKU-' + RIGHT('00000' + CAST(ABS(r5) % 99999 AS VARCHAR(5)), 5)
           + '-' + CHOOSE(1 + ABS(r10) % 4, 'EUR', 'APJ', 'AMR', 'LAT')
FROM Rand
ORDER BY i;
GO

SELECT 'Era1Inserted' AS Marker, COUNT(*) AS Cnt FROM dbo.Orders;
GO

/*
    Snapshot every Era-1 row into a SEPARATE database before anything is deleted.

    Separate on purpose: a verification table living inside AlterTest would put
    its own row images into the very log we are about to parse, which would be
    cheating (and could confuse a size-based record scan). AlterVerify's log is
    never read by the analyzer.
*/
IF DB_ID('AlterVerify') IS NOT NULL
BEGIN
    ALTER DATABASE AlterVerify SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE AlterVerify;
END
GO
CREATE DATABASE AlterVerify;
GO

SELECT * INTO AlterVerify.dbo.Era1Rows FROM dbo.Orders;
GO

-- Era 1 deletes: 5 rows, still in the original 15-column layout.
DELETE FROM dbo.Orders WHERE OrderId IN (7, 23, 42, 58, 91);
GO
