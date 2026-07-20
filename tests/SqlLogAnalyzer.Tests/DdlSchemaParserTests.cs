using System.Collections.Generic;
using System.Linq;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Verifies the CREATE TABLE DDL parser produces schemas that are physically identical
    /// to the hand-built ones, and that a schema parsed from DDL decodes real SQL Server
    /// row images correctly. The DDL here exercises brackets, a non-dbo schema, IDENTITY,
    /// typed facets, inline comments and a table-level constraint (which must be skipped).
    /// </summary>
    public class DdlSchemaParserTests
    {
        private const string OrdersDdl = @"
            CREATE TABLE [sales].[Orders]
            (
                OrderId      INT IDENTITY(1,1) NOT NULL,  -- identity key
                RowVer       BIGINT            NOT NULL,
                Qty          SMALLINT              NULL,
                IsRush       BIT                   NULL,
                UnitPrice    DECIMAL(38,10)    NOT NULL,
                Total        MONEY             NOT NULL,
                OrderDate    DATE              NOT NULL,
                ShipTime     TIME(0)               NULL,
                OrderedAt    DATETIME2(3)      NOT NULL,
                CustomerName NVARCHAR(60)      NOT NULL,
                Comment      VARCHAR(300)          NULL,
                TrackingCode VARCHAR(40)           NULL,
                CONSTRAINT PK_Orders PRIMARY KEY (OrderId)  /* skip me */
            );";

        private const string ProductsDdl = @"
            CREATE TABLE ref.Products (
                ProductId INT           NOT NULL,
                Sku       CHAR(8)       NOT NULL,
                Price     MONEY         NOT NULL,
                InStock   BIT           NOT NULL,
                Weight    REAL              NULL,
                AddedOn   SMALLDATETIME NOT NULL
            );";

        private static void AssertPhysicallyEqual(TableSchema expected, TableSchema actual)
        {
            Assert.Equal(expected.QualifiedName, actual.QualifiedName);
            Assert.Equal(expected.Columns.Count, actual.Columns.Count);
            Assert.Equal(expected.HasIdentityColumn, actual.HasIdentityColumn);
            for (int i = 0; i < expected.Columns.Count; i++)
            {
                ColumnSchema e = expected.Columns[i], a = actual.Columns[i];
                Assert.Equal(e.Name, a.Name);
                Assert.Equal(e.DataType, a.DataType);
                Assert.Equal(e.IsFixedLength, a.IsFixedLength);
                Assert.Equal(e.FixedLength, a.FixedLength);   // covers length/precision/scale for storage
                Assert.Equal(e.IsIdentity, a.IsIdentity);
                Assert.Equal(e.IsNullable, a.IsNullable);
            }
        }

        [Fact]
        public void Parses_MultipleTables_MatchingHandBuiltSchemas()
        {
            IReadOnlyList<TableSchema> tables = SqlDdlSchemaParser.Parse(OrdersDdl + "\nGO\n" + ProductsDdl);

            Assert.Equal(2, tables.Count);
            AssertPhysicallyEqual(TestSchemas.Orders(), tables.Single(t => t.Name == "Orders"));
            AssertPhysicallyEqual(TestSchemas.Products(), tables.Single(t => t.Name == "Products"));
        }

        [Fact]
        public void SkipsTableConstraints_AndKeepsColumnOrder()
        {
            TableSchema orders = SqlDdlSchemaParser.Parse(OrdersDdl).Single();
            Assert.Equal("sales", orders.SchemaName);
            Assert.Equal(12, orders.Columns.Count);              // PK constraint line excluded
            Assert.Equal("OrderId", orders.Columns[0].Name);
            Assert.True(orders.Columns[0].IsIdentity);
            Assert.Equal("TrackingCode", orders.Columns[11].Name);
        }

        [Fact]
        public void ParsedFromDdl_DecodesRealRowImages()
        {
            IReadOnlyList<TableSchema> tables = SqlDdlSchemaParser.Parse(OrdersDdl + ProductsDdl);
            RealRowImages images = RealRowImages.Load("shop_row_images.txt",
                tables.Single(t => t.Name == "Orders"), tables.Single(t => t.Name == "Products"));

            DataRecord order = images.Inserted("sales.Orders", 3);
            Assert.Equal("99999999999999999999999999.9999999999", order["UnitPrice"]!.Value.Display);
            Assert.Equal("Chen Wei", order["CustomerName"]!.Value.ClrValue);

            DataRecord product = images.Inserted("ref.Products", 1);
            Assert.Equal("WIDGET01", product["Sku"]!.Value.ClrValue);
            Assert.Equal(19.99m, product["Price"]!.Value.ClrValue);
        }

        [Theory]
        [InlineData("CREATE TABLE T ([Amt] varchar(max) NULL)", "Amt", SqlDataType.VarChar, -1)]
        [InlineData("CREATE TABLE T (n NCHAR(4) NOT NULL)", "n", SqlDataType.NChar, 8)]   // 4 chars * 2 bytes
        [InlineData("create table t (b VARBINARY(16))", "b", SqlDataType.VarBinary, 16)]
        public void ParsesTypedFacets(string ddl, string col, SqlDataType type, int maxLength)
        {
            ColumnSchema c = SqlDdlSchemaParser.Parse(ddl).Single().Columns.Single();
            Assert.Equal(col, c.Name);
            Assert.Equal(type, c.DataType);
            Assert.Equal(maxLength, c.MaxLength);
        }

        [Fact]
        public void IgnoresNonCreateTableStatements_AndComments()
        {
            string script = @"
                CREATE DATABASE Foo;
                GO
                -- a comment mentioning CREATE TABLE that must not confuse us
                /* CREATE TABLE Ghost (x int) */
                INSERT INTO Bar VALUES (1);
                CREATE TABLE dbo.Real (Id INT NOT NULL);";
            IReadOnlyList<TableSchema> tables = SqlDdlSchemaParser.Parse(script);
            TableSchema only = Assert.Single(tables);
            Assert.Equal("dbo.Real", only.QualifiedName);
        }

        // SSMS "Script Table as > CREATE To" brackets both names AND types, adds COLLATE,
        // and a PRIMARY KEY CLUSTERED (...) WITH (...) ON [PRIMARY] constraint.
        private const string SsmsOrdersDdl = @"
            SET ANSI_NULLS ON
            GO
            CREATE TABLE [sales].[Orders](
                [OrderId] [int] IDENTITY(1,1) NOT NULL,
                [RowVer] [bigint] NOT NULL,
                [Qty] [smallint] NULL,
                [IsRush] [bit] NULL,
                [UnitPrice] [decimal](38, 10) NOT NULL,
                [Total] [money] NOT NULL,
                [OrderDate] [date] NOT NULL,
                [ShipTime] [time](0) NULL,
                [OrderedAt] [datetime2](3) NOT NULL,
                [CustomerName] [nvarchar](60) COLLATE SQL_Latin1_General_CP1_CI_AS NOT NULL,
                [Comment] [varchar](300) NULL,
                [TrackingCode] [varchar](40) NULL,
             CONSTRAINT [PK_Orders] PRIMARY KEY CLUSTERED ([OrderId] ASC) WITH (PAD_INDEX = OFF) ON [PRIMARY]
            ) ON [PRIMARY]
            GO";

        [Fact]
        public void Parses_SsmsStyle_BracketedTypeNames()
        {
            TableSchema orders = Assert.Single(SqlDdlSchemaParser.Parse(SsmsOrdersDdl));
            AssertPhysicallyEqual(TestSchemas.Orders(), orders);
        }

        [Fact]
        public void SkipsComputedColumns()
        {
            // A non-persisted computed column is not stored in the row, so it is skipped.
            IReadOnlyList<ColumnSchema> cols =
                SqlDdlSchemaParser.Parse("CREATE TABLE dbo.T ([A] [int] NOT NULL, [Full] AS ([A] + 1), [B] [int] NOT NULL)")
                    .Single().Columns;
            Assert.Equal(new[] { "A", "B" }, cols.Select(c => c.Name).ToArray());
        }

        [Fact]
        public void SchemaLoader_DetectsJsonVersusDdl_ByContent()
        {
            const string json = "{ \"tables\": [ { \"name\": \"T\", \"columns\": [ { \"name\": \"Id\", \"type\": \"int\" } ] } ] }";
            Assert.Equal("dbo.T", SchemaLoader.LoadText(json).Single().QualifiedName);

            const string ddl = "CREATE TABLE dbo.T (Id INT NOT NULL)";
            Assert.Equal("dbo.T", SchemaLoader.LoadText(ddl).Single().QualifiedName);
        }
    }
}
