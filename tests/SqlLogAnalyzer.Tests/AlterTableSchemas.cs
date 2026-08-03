namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// The migration history of dataset 3's <c>dbo.Orders</c>, exactly as
    /// <c>tools/testdata/alter_schema.sql</c> holds it: the original CREATE TABLE followed
    /// by every ALTER that has run since. Kept as a string so the tests exercise the same
    /// path a user does — hand the analyzer a migration script, get every layout back.
    /// </summary>
    internal static class AlterTableSchemas
    {
        public const string MigrationDdl = @"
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
";

        /// <summary>
        /// The table's definition as it stands *today* — the thing a user naturally reaches
        /// for, and the thing that cannot decode rows written before the ALTERs.
        /// </summary>
        public const string CurrentDefinitionOnlyDdl = @"
CREATE TABLE dbo.Orders
(
    OrderId      INT              NOT NULL,
    CustomerId   SMALLINT         NOT NULL,
    IsPaid       BIT              NOT NULL,
    IsShipped    BIT              NOT NULL,
    Quantity     TINYINT          NOT NULL,
    UnitPrice    MONEY            NOT NULL,
    Discount     DECIMAL(9,4)     NOT NULL,
    OrderDate    DATE             NOT NULL,
    PlacedAt     DATETIME2(3)     NOT NULL,
    TrackingId   UNIQUEIDENTIFIER NOT NULL,
    Region       CHAR(3)          NOT NULL,
    CustomerName VARCHAR(60)      NOT NULL,
    Sku          VARCHAR(20)      NOT NULL,
    Priority     TINYINT          NOT NULL,
    ShippedOn    DATE                 NULL,
    Comment      VARCHAR(50)          NULL
);
";
    }
}
