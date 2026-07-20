/*
    Second test dataset for SqlLogAnalyzer ("ShopDB"), designed to exercise what the
    first dataset (RecoveryTest) does not:

      * an IDENTITY column                      (recovery must SET IDENTITY_INSERT)
      * a non-dbo schema (sales / ref)          (qualified-name handling)
      * decimal(38,10)                          (17-byte decimal storage; one value
                                                 exceeds .NET System.Decimal)
      * time(0) and datetime2(3)                (3- and 4-byte temporal storage)
      * NULL values in FIXED-length columns     (smallint / bit / time slots)
      * a non-trailing NULL variable column     (NULL Comment before a set TrackingCode)
      * a trailing NULL variable column
      * bigint min / max, money max
      * Unicode surrogate pair (emoji) and embedded quote (O'Brien)
      * a PURE fixed-length table               (no variable section at all)
      * UPDATE operations                       (observe LOP_MODIFY_* behavior)
      * DELETE of every row in a table

    Tables are heaps so physical column order equals creation order.
    The emoji is composed with NCHAR() so this file stays pure ASCII.
*/
SET NOCOUNT ON;

IF DB_ID('ShopDB') IS NOT NULL
BEGIN
    ALTER DATABASE ShopDB SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE ShopDB;
END
GO

CREATE DATABASE ShopDB;
GO
ALTER DATABASE ShopDB SET RECOVERY FULL;
GO
USE ShopDB;
GO
CREATE SCHEMA sales;
GO
CREATE SCHEMA ref;
GO

CREATE TABLE sales.Orders
(
    OrderId      INT IDENTITY(1,1) NOT NULL,  -- fixed 4, identity
    RowVer       BIGINT            NOT NULL,  -- fixed 8
    Qty          SMALLINT              NULL,  -- fixed 2  (NULL in one row)
    IsRush       BIT                   NULL,  -- fixed bit (NULL in one row)
    UnitPrice    DECIMAL(38,10)    NOT NULL,  -- fixed 17
    Total        MONEY             NOT NULL,  -- fixed 8
    OrderDate    DATE              NOT NULL,  -- fixed 3
    ShipTime     TIME(0)               NULL,  -- fixed 3  (NULL in one row)
    OrderedAt    DATETIME2(3)      NOT NULL,  -- fixed 7 (4 time + 3 date)
    CustomerName NVARCHAR(60)      NOT NULL,  -- variable
    Comment      VARCHAR(300)          NULL,  -- variable (non-trailing NULL case)
    TrackingCode VARCHAR(40)           NULL   -- variable (trailing NULL case)
);
GO

CREATE TABLE ref.Products
(
    ProductId INT           NOT NULL,   -- fixed 4
    Sku       CHAR(8)       NOT NULL,   -- fixed 8
    Price     MONEY         NOT NULL,   -- fixed 8
    InStock   BIT           NOT NULL,   -- fixed bit
    Weight    REAL              NULL,   -- fixed 4  (NULL in one row)
    AddedOn   SMALLDATETIME NOT NULL    -- fixed 4
    -- no variable-length columns at all: pure FixedVar "fixed only" record
);
GO

BACKUP DATABASE ShopDB TO DISK = N'/var/opt/mssql/backup/ShopDB_full.bak' WITH INIT, FORMAT;
GO

INSERT INTO sales.Orders (RowVer, Qty, IsRush, UnitPrice, Total, OrderDate, ShipTime, OrderedAt, CustomerName, Comment, TrackingCode)
VALUES
 (9223372036854775807, 3, 1,
  12345678901234567.1234567890, 250.75, '2026-01-15', '08:30:00', '2026-01-15T08:30:00.500',
  N'Alice ' + NCHAR(0xD83D) + NCHAR(0xDE00),          -- "Alice <grinning-face emoji>"
  'first order', 'TRK-001'),

 (-9223372036854775808, NULL, NULL,
  0.0000000001, -42.5000, '2026-02-01', NULL, '2026-02-01T12:00:00.000',
  N'O''Brien',
  NULL, 'TRK-002'),                                    -- NULL Comment BEFORE a set TrackingCode

 (42, 100, 0,
  99999999999999999999999999.9999999999,               -- 36 digits: exceeds System.Decimal
  922337203685477.5807,                                -- money max
  '2026-03-10', '23:59:59', '2026-03-10T23:59:59.999',
  N'Chen Wei', 'bulk order, needs approval', NULL);    -- trailing NULL TrackingCode
GO

INSERT INTO ref.Products (ProductId, Sku, Price, InStock, Weight, AddedOn)
VALUES
 (1, 'WIDGET01', 19.99, 1, 2.5,  '2026-01-01T09:00:00'),
 (2, 'GIZMO-02',  0.01, 0, NULL, '2026-06-30T18:30:00');
GO

-- UPDATEs. Fixed-length in-place changes become LOP_MODIFY_ROW (one per column,
-- across several types to validate the offset->column mapper); the growing
-- variable-length change becomes LOP_MODIFY_COLUMNS.
UPDATE sales.Orders SET Qty       = 5            WHERE OrderId = 1;  -- smallint  @ off 16
UPDATE sales.Orders SET Total     = 999.9900     WHERE OrderId = 1;  -- money     @ off 36
UPDATE sales.Orders SET OrderDate = '2027-12-25' WHERE OrderId = 2;  -- date      @ off 44
UPDATE sales.Orders SET IsRush    = 1            WHERE OrderId = 3;  -- bit (packed byte)
UPDATE ref.Products SET Price     = 29.9900      WHERE ProductId = 1;-- money in a fixed-only table
UPDATE sales.Orders SET RowVer    = 1234          WHERE OrderId = 2;  -- bigint, 8-byte change
UPDATE sales.Orders SET Comment   = 'approved - expedite shipping immediately please' WHERE OrderId = 3;
GO

-- The recovery targets: every order, and one product.
DELETE FROM sales.Orders;
DELETE FROM ref.Products WHERE ProductId = 2;
GO

SELECT 'OrdersRemaining' AS Marker, COUNT(*) AS Cnt FROM sales.Orders
UNION ALL
SELECT 'ProductsRemaining', COUNT(*) FROM ref.Products;
GO
