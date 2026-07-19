using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Schema definitions mirroring tools/testdata/01_create_and_populate.sql, in the
    /// exact physical (creation) order SQL Server used, so the real captured row images
    /// decode correctly.
    /// </summary>
    internal static class TestSchemas
    {
        public static TableSchema Employees() => TableSchema.Create("Employees")
            .Int("Id", nullable: false)
            .Bit("IsActive", nullable: false)
            .TinyInt("Age", nullable: false)
            .SmallInt("Score", nullable: false)
            .Money("Salary", nullable: false)
            .Decimal("Balance", 18, 4, nullable: false)
            .Float("Ratio", nullable: false)
            .Date("HireDate", nullable: false)
            .DateTime("CreatedAt", nullable: false)
            .UniqueIdentifier("RowGuid", nullable: false)
            .VarChar("FirstName", 50, nullable: false)
            .NVarChar("LastName", 50, nullable: false)
            .VarChar("Notes", 200, nullable: true)
            .Build();

        public static TableSchema TypeSamples() => TableSchema.Create("TypeSamples")
            .Int("Id", nullable: false)
            .BigInt("ColBigInt", nullable: false)
            .Bit("ColBit", nullable: false)
            .Bit("ColBit2", nullable: false)
            .TinyInt("ColTinyInt", nullable: false)
            .SmallInt("ColSmallInt", nullable: false)
            .Real("ColReal", nullable: false)
            .Float("ColFloat", nullable: false)
            .SmallMoney("ColSmallMoney", nullable: false)
            .Money("ColMoney", nullable: false)
            .Decimal("ColDecimal", 18, 4, nullable: false)
            .Decimal("ColNumeric", 9, 2, nullable: false)
            .Date("ColDate", nullable: false)
            .Time("ColTime", 7, nullable: false)
            .SmallDateTime("ColSmallDateTime", nullable: false)
            .DateTime("ColDateTime", nullable: false)
            .DateTime2("ColDateTime2", 7, nullable: false)
            .DateTimeOffset("ColDateTimeOffset", 7, nullable: false)
            .UniqueIdentifier("ColGuid", nullable: false)
            .Char("ColChar", 5, nullable: false)
            .NChar("ColNChar", 4, nullable: false)
            .Binary("ColBinary", 4, nullable: false)
            .VarChar("ColVarChar", 50, nullable: false)
            .NVarChar("ColNVarChar", 50, nullable: false)
            .VarBinary("ColVarBinary", 50, nullable: false)
            .VarChar("ColNullable", 10, nullable: true)
            .Build();

        // Second dataset (ShopDB) — mirrors tools/testdata/10_shop_create_and_populate.sql.
        public static TableSchema Orders() => TableSchema.Create("Orders", "sales")
            .Int("OrderId", nullable: false, identity: true)
            .BigInt("RowVer", nullable: false)
            .SmallInt("Qty")
            .Bit("IsRush")
            .Decimal("UnitPrice", 38, 10, nullable: false)
            .Money("Total", nullable: false)
            .Date("OrderDate", nullable: false)
            .Time("ShipTime", 0)
            .DateTime2("OrderedAt", 3, nullable: false)
            .NVarChar("CustomerName", 60, nullable: false)
            .VarChar("Comment", 300)
            .VarChar("TrackingCode", 40)
            .Build();

        public static TableSchema Products() => TableSchema.Create("Products", "ref")
            .Int("ProductId", nullable: false)
            .Char("Sku", 8, nullable: false)
            .Money("Price", nullable: false)
            .Bit("InStock", nullable: false)
            .Real("Weight")
            .SmallDateTime("AddedOn", nullable: false)
            .Build();
    }
}
