/*
    Schema input for dataset 3 (AlterTest), for `sqlloganalyzer --schema`.

    This is deliberately the table's whole migration history, not its current
    definition: the CREATE TABLE followed by every ALTER TABLE that has run since.
    The analyzer replays them to rebuild each physical layout the table has had, so
    rows deleted before a schema change decode with the schema they were written
    under rather than the one in force today.

    Supplying only the current definition would silently misread every row written
    before the ALTERs — the dropped columns still occupy their slots on disk.
*/

CREATE TABLE dbo.Orders
(
    OrderId      INT              NOT NULL,
    CustomerId   SMALLINT         NOT NULL,
    IsPaid       BIT              NOT NULL,
    IsShipped    BIT              NOT NULL,
    Quantity     TINYINT          NOT NULL,
    UnitPrice    MONEY            NOT NULL,
    Discount     DECIMAL(9,4)     NOT NULL,
    Weight       REAL             NOT NULL,
    OrderDate    DATE             NOT NULL,
    PlacedAt     DATETIME2(3)     NOT NULL,
    TrackingId   UNIQUEIDENTIFIER NOT NULL,
    Region       CHAR(3)          NOT NULL,
    CustomerName VARCHAR(60)      NOT NULL,
    Notes        NVARCHAR(100)        NULL,
    Sku          VARCHAR(20)      NOT NULL
);
GO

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
