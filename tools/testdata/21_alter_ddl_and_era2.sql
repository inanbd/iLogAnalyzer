/*
    Dataset 3, part 2: the schema change and the Era-2 activity.

    Run AFTER 20_alter_era1.sql (and after capturing the Era-1 physical layout,
    because the ALTERs below are what make the two layouts diverge).
*/
SET NOCOUNT ON;
USE AlterTest;
GO

/* ------------------------------------------------------------------ DDL --- */
/*
    Both drops are metadata-only. Weight is fixed-length, so its 4 bytes remain
    reserved in every subsequently inserted row (SQL Server keeps the slot, it
    just stops naming it). Notes is variable-length, so its variable-column
    ordinal stays allocated too.

    Priority is added NOT NULL WITH a default: on Developer/Enterprise edition
    this is the "online add non-null column with values" optimisation, another
    metadata-only change — existing rows are NOT rewritten and read the value
    from metadata, while newly inserted rows do store it physically.
*/
ALTER TABLE dbo.Orders DROP COLUMN Weight;
GO
ALTER TABLE dbo.Orders DROP COLUMN Notes;
GO
ALTER TABLE dbo.Orders ADD Priority  TINYINT NOT NULL CONSTRAINT DF_Orders_Priority DEFAULT (5);
GO
ALTER TABLE dbo.Orders ADD ShippedOn DATE NULL;
GO
ALTER TABLE dbo.Orders ADD Comment   VARCHAR(50) NULL;
GO

/* ---------------------------------------------------------------- Era 2 --- */

-- 6 rows inserted under the new definition: these carry the post-DDL layout.
INSERT INTO dbo.Orders
    (OrderId, CustomerId, IsPaid, IsShipped, Quantity, UnitPrice, Discount,
     OrderDate, PlacedAt, TrackingId, Region, CustomerName, Sku,
     Priority, ShippedOn, Comment)
VALUES
 (101, 2001, 1, 0,  12,  1499.9900,  5.0000, '2024-01-05', '2024-01-05T10:15:30.123',
  '0A0B0C0D-0E0F-1011-1213-141516171819', 'EUR', 'Post-DDL Customer A', 'SKU-10101-EUR',
  1, '2024-01-09', 'expedited'),
 (102, 2002, 0, 0,   7,   250.0000,  0.0000, '2024-02-11', '2024-02-11T23:59:59.997',
  '1A1B1C1D-1E1F-2021-2223-242526272829', 'APJ', 'Post-DDL Customer B', 'SKU-10202-APJ',
  9, NULL, NULL),
 (103, 2003, 1, 1, 255, 99999.9900, 99.9999, '2024-03-30', '2024-03-30T00:00:00.000',
  '2A2B2C2D-2E2F-3031-3233-343536373839', 'AMR', 'Post-DDL Customer C', 'SKU-10303-AMR',
  5, '2024-04-01', 'bulk order — 255 units'),
 (104, 2004, 0, 1,   1,     0.0100,  0.0001, '2024-04-15', '2024-04-15T12:00:00.500',
  '3A3B3C3D-3E3F-4041-4243-444546474849', 'LAT', 'Post-DDL Customer D', 'SKU-10404-LAT',
  3, '2024-04-16', NULL),
 (105, 2005, 1, 0,  42,  4242.4200, 42.4242, '2024-05-20', '2024-05-20T06:30:00.250',
  '4A4B4C4D-4E4F-5051-5253-545556575859', 'EUR', 'Post-DDL Customer E', 'SKU-10505-EUR',
  7, NULL, 'contains ''quoted'' text'),
 (106, 2006, 0, 0,  99,   777.7700,  7.7777, '2024-06-25', '2024-06-25T18:45:15.750',
  '5A5B5C5D-5E5F-6061-6263-646566676869', 'APJ', 'Post-DDL Customer F', 'SKU-10606-APJ',
  2, '2024-06-30', 'unicode ✈ 日本語');
GO

-- Snapshot the post-DDL state of everything Era 2 will delete (see 20_alter_era1.sql
-- for why the snapshot lives in a separate database).
SELECT * INTO AlterVerify.dbo.Era2Rows
FROM dbo.Orders WHERE OrderId IN (101, 103, 105, 12, 77, 33);
GO

-- (a) delete rows that were INSERTED after the DDL => new layout.
DELETE FROM dbo.Orders WHERE OrderId IN (101, 103, 105);
GO

-- (b) delete rows that predate the DDL and were never touched since.
--     Their images are still in the OLD layout even though the table's current
--     definition no longer matches it. This is the case that breaks naive tools.
DELETE FROM dbo.Orders WHERE OrderId IN (12, 77);
GO

-- (c) update an Era-1 row first (which materialises the added columns and
--     rewrites the record), then delete it => a third layout variant.
UPDATE dbo.Orders SET Priority = 8, Comment = 'materialised', ShippedOn = '2024-07-01'
WHERE OrderId = 33;
GO
SELECT * INTO AlterVerify.dbo.Era2UpdatedRow FROM dbo.Orders WHERE OrderId = 33;
GO
DELETE FROM dbo.Orders WHERE OrderId = 33;
GO

SELECT 'Era2Remaining' AS Marker, COUNT(*) AS Cnt FROM dbo.Orders;
GO

-- The exact set of rows a recovery run must return (11 deleted rows).
SELECT 'ExpectedDeleted' AS Marker, '7,23,42,58,91,101,103,105,12,77,33' AS OrderIds;
GO
