using System;
using SqlLogAnalyzer.Core.Records;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Decodes the second real dataset (ShopDB), targeting edge cases the first dataset
    /// does not exercise: an IDENTITY column, a non-dbo schema, decimal(38,10) beyond
    /// System.Decimal's range, time(0)/datetime2(3), NULLs in fixed-length columns, a
    /// non-trailing NULL variable column, a pure fixed-length record, an embedded quote,
    /// and a Unicode surrogate pair (emoji). All bytes are genuine SQL Server 2022 output.
    /// </summary>
    public class ShopRowImageTests
    {
        private readonly RealRowImages _images =
            RealRowImages.Load("shop_row_images.txt", TestSchemas.Orders(), TestSchemas.Products());

        private static object? Clr(DataRecord r, string col) => r[col]!.Value.ClrValue;
        private static string Display(DataRecord r, string col) => r[col]!.Value.Display;
        private static bool IsNull(DataRecord r, string col) => r[col]!.Value.IsNull;

        [Fact]
        public void Orders_Row1_EmojiAndBigIntMax()
        {
            DataRecord r = _images.Inserted("sales.Orders", 1);

            Assert.Equal(1, Clr(r, "OrderId"));
            Assert.Equal(long.MaxValue, Clr(r, "RowVer"));
            Assert.Equal((short)3, Clr(r, "Qty"));
            Assert.Equal(true, Clr(r, "IsRush"));
            Assert.Equal(12345678901234567.1234567890m, Clr(r, "UnitPrice"));
            Assert.Equal(250.75m, Clr(r, "Total"));
            Assert.Equal("2026-01-15", Display(r, "OrderDate"));
            Assert.Equal("08:30:00.0000000", Display(r, "ShipTime"));         // time(0)
            Assert.Equal("2026-01-15 08:30:00.5000000", Display(r, "OrderedAt")); // datetime2(3)
            Assert.Equal("Alice \U0001F600", Clr(r, "CustomerName"));         // surrogate-pair emoji
            Assert.Equal("first order", Clr(r, "Comment"));
            Assert.Equal("TRK-001", Clr(r, "TrackingCode"));
        }

        [Fact]
        public void Orders_Row2_NullFixedColumns_And_NonTrailingNullVariable()
        {
            DataRecord r = _images.Inserted("sales.Orders", 2);

            Assert.Equal(long.MinValue, Clr(r, "RowVer"));
            Assert.True(IsNull(r, "Qty"));      // NULL smallint (fixed slot present, bitmap-flagged)
            Assert.True(IsNull(r, "IsRush"));   // NULL bit
            Assert.True(IsNull(r, "ShipTime")); // NULL time
            Assert.Equal(0.0000000001m, Clr(r, "UnitPrice"));
            Assert.Equal("O'Brien", Clr(r, "CustomerName"));      // embedded quote
            Assert.True(IsNull(r, "Comment"));                     // non-trailing NULL variable column
            Assert.Equal("TRK-002", Clr(r, "TrackingCode"));       // set column AFTER the NULL one
        }

        [Fact]
        public void Orders_Row3_DecimalBeyondSystemDecimal_RendersExactLiteral()
        {
            DataRecord r = _images.Inserted("sales.Orders", 3);

            // 36 significant digits: too large for System.Decimal, so it is carried as
            // exact numeric text and must render UNQUOTED in T-SQL.
            Assert.Equal("99999999999999999999999999.9999999999", Display(r, "UnitPrice"));
            Assert.Equal("99999999999999999999999999.9999999999", r["UnitPrice"]!.Value.ToSqlLiteral());
            Assert.Equal(922337203685477.5807m, Clr(r, "Total"));   // money max
            Assert.True(IsNull(r, "TrackingCode"));                 // trailing NULL variable column
        }

        [Fact]
        public void Orders_DeletedRows_AreRecoverable_WithUpdatedValues()
        {
            // OrderId 1 was UPDATEd (Qty 3 -> 5) before deletion; the delete image must
            // reflect the latest committed state.
            DataRecord r1 = _images.Deleted("sales.Orders", 1);
            Assert.Equal((short)5, Clr(r1, "Qty"));
            Assert.Equal("Alice \U0001F600", Clr(r1, "CustomerName"));

            DataRecord r3 = _images.Deleted("sales.Orders", 3);
            Assert.Equal("approved - expedite shipping immediately please", Clr(r3, "Comment"));
        }

        [Fact]
        public void Products_PureFixedLengthRecord_Decodes()
        {
            // ref.Products has no variable-length columns at all.
            DataRecord ins = _images.Inserted("ref.Products", 1);
            Assert.Equal(1, Clr(ins, "ProductId"));
            Assert.Equal("WIDGET01", Clr(ins, "Sku"));   // char(8), exact width
            Assert.Equal(19.99m, Clr(ins, "Price"));
            Assert.Equal(true, Clr(ins, "InStock"));
            Assert.Equal(2.5f, (float)Clr(ins, "Weight")!);
            Assert.Equal("2026-01-01 09:00:00", Display(ins, "AddedOn"));

            DataRecord del = _images.Deleted("ref.Products", 2);
            Assert.Equal("GIZMO-02", Clr(del, "Sku"));
            Assert.Equal(0.01m, Clr(del, "Price"));
            Assert.True(IsNull(del, "Weight"));          // NULL real in a fixed-only record
        }
    }
}
