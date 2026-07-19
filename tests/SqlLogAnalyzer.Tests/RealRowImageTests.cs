using System;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.TypeSystem;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Decodes real SQL Server row images and asserts the decoded values match what
    /// was inserted. Every assertion here runs against genuine bytes captured from a
    /// live SQL Server 2022 instance, so a green run means the physical-record decoder
    /// and the full type system agree with the engine itself.
    /// </summary>
    public class RealRowImageTests
    {
        private readonly RealRowImages _images =
            RealRowImages.Load("real_row_images.txt", TestSchemas.Employees(), TestSchemas.TypeSamples());

        private static object? Clr(DataRecord r, string col) => r[col]!.Value.ClrValue;
        private static string Display(DataRecord r, string col) => r[col]!.Value.Display;
        private static bool IsNull(DataRecord r, string col) => r[col]!.Value.IsNull;

        [Fact]
        public void TypeSamples_Row1_DecodesEveryColumn()
        {
            DataRecord r = _images.Inserted("dbo.TypeSamples", 1);

            Assert.Equal(1, Clr(r, "Id"));
            Assert.Equal(1234567890123L, Clr(r, "ColBigInt"));
            Assert.Equal(true, Clr(r, "ColBit"));
            Assert.Equal(false, Clr(r, "ColBit2"));      // bit-packed alongside ColBit
            Assert.Equal(255, Clr(r, "ColTinyInt"));
            Assert.Equal((short)-12345, Clr(r, "ColSmallInt"));
            Assert.Equal(1.25f, (float)Clr(r, "ColReal")!);
            Assert.Equal(3.5d, (double)Clr(r, "ColFloat")!);
            Assert.Equal(12.34m, Clr(r, "ColSmallMoney"));
            Assert.Equal(9999999.9999m, Clr(r, "ColMoney"));
            Assert.Equal(12345.6789m, Clr(r, "ColDecimal"));
            Assert.Equal(1234567.89m, Clr(r, "ColNumeric"));

            Assert.Equal("2022-02-22", Display(r, "ColDate"));
            Assert.Equal("13:45:30.1234567", Display(r, "ColTime"));
            Assert.Equal("2022-02-22 13:46:00", Display(r, "ColSmallDateTime"));
            Assert.Equal("2022-02-22 13:45:30.123", Display(r, "ColDateTime"));
            Assert.Equal("2022-02-22 13:45:30.1234567", Display(r, "ColDateTime2"));
            Assert.Equal("2022-02-22 13:45:30.1234567 +05:30", Display(r, "ColDateTimeOffset"));

            Assert.Equal(new Guid("0A0B0C0D-0E0F-1011-1213-141516171819"), Clr(r, "ColGuid"));
            Assert.Equal("ABC", Clr(r, "ColChar"));       // CHAR(5), trailing spaces trimmed
            Assert.Equal("WXYZ", Clr(r, "ColNChar"));
            Assert.Equal("0xDEADBEEF", Display(r, "ColBinary"));
            Assert.Equal("Hello, World", Clr(r, "ColVarChar"));
            Assert.Equal("Unicode snow", Clr(r, "ColNVarChar"));
            Assert.Equal("0x0102030405", Display(r, "ColVarBinary"));
            Assert.True(IsNull(r, "ColNullable"));
        }

        [Fact]
        public void TypeSamples_Row2_DecodesNegativesAndEdges()
        {
            DataRecord r = _images.Inserted("dbo.TypeSamples", 2);

            Assert.Equal(-1L, Clr(r, "ColBigInt"));
            Assert.Equal(false, Clr(r, "ColBit"));
            Assert.Equal(true, Clr(r, "ColBit2"));
            Assert.Equal(0, Clr(r, "ColTinyInt"));
            Assert.Equal((short)32767, Clr(r, "ColSmallInt"));
            Assert.Equal(-2.5f, (float)Clr(r, "ColReal")!);
            Assert.Equal(-0.5d, (double)Clr(r, "ColFloat")!);
            Assert.Equal(-1m, Clr(r, "ColSmallMoney"));
            Assert.Equal(-5000m, Clr(r, "ColMoney"));
            Assert.Equal(-12345.6789m, Clr(r, "ColDecimal"));
            Assert.Equal(-1234567.89m, Clr(r, "ColNumeric"));

            Assert.Equal("0001-01-01", Display(r, "ColDate"));               // min date
            Assert.Equal("00:00:00.0000000", Display(r, "ColTime"));         // midnight
            Assert.Equal("2079-06-06 23:59:00", Display(r, "ColSmallDateTime"));
            Assert.Equal("1900-01-01 00:00:00.000", Display(r, "ColDateTime")); // datetime epoch
            Assert.Equal("9999-12-31 23:59:59.9999999", Display(r, "ColDateTime2")); // max datetime2
            Assert.Equal("2000-01-01 00:00:00.0000000 -08:00", Display(r, "ColDateTimeOffset"));

            Assert.Equal(new Guid("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF"), Clr(r, "ColGuid"));
            Assert.Equal("Z", Clr(r, "ColChar"));
            Assert.Equal("A", Clr(r, "ColNChar"));
            Assert.Equal("0x00000000", Display(r, "ColBinary"));
            Assert.Equal("", Clr(r, "ColVarChar"));      // empty (not null) variable column
            Assert.Equal("x", Clr(r, "ColNVarChar"));
            Assert.Equal("0x", Display(r, "ColVarBinary")); // empty varbinary
            Assert.Equal("present", Clr(r, "ColNullable")); // nullable column that is populated
        }

        [Theory]
        [InlineData(1, true, 30, (short)100, "Alice", "Anderson")]
        [InlineData(3, true, 28, (short)0, "Carol", "Çelik")]
        [InlineData(5, true, 19, (short)42, "Eve", "Evans")]
        public void Employees_InsertedRows_Decode(int id, bool active, int age, short score, string first, string last)
        {
            DataRecord r = _images.Inserted("dbo.Employees", id);
            Assert.Equal(id, Clr(r, "Id"));
            Assert.Equal(active, Clr(r, "IsActive"));
            Assert.Equal(age, Clr(r, "Age"));
            Assert.Equal(score, Clr(r, "Score"));
            Assert.Equal(first, Clr(r, "FirstName"));
            Assert.Equal(last, Clr(r, "LastName"));
        }

        [Fact]
        public void Employees_DeletedRow_Bob_IsFullyRecoverable()
        {
            // This is the headline scenario: reconstruct a DELETEd row from its
            // LOP_DELETE_ROWS image alone.
            DataRecord r = _images.Deleted("dbo.Employees", 2);

            Assert.Equal(2, Clr(r, "Id"));
            Assert.Equal(false, Clr(r, "IsActive"));
            Assert.Equal(45, Clr(r, "Age"));
            Assert.Equal((short)-50, Clr(r, "Score"));
            Assert.Equal(7500.50m, Clr(r, "Salary"));
            Assert.Equal(0.0001m, Clr(r, "Balance"));
            Assert.Equal("2019-06-01", Display(r, "HireDate"));
            Assert.Equal("2019-06-01 14:00:00.000", Display(r, "CreatedAt"));
            Assert.Equal(new Guid("22222222-2222-2222-2222-222222222222"), Clr(r, "RowGuid"));
            Assert.Equal("Bob", Clr(r, "FirstName"));
            Assert.Equal("Brown", Clr(r, "LastName"));
            Assert.True(IsNull(r, "Notes"));
        }

        [Fact]
        public void Employees_DeletedRow_Dmitri_IsFullyRecoverable()
        {
            DataRecord r = _images.Deleted("dbo.Employees", 4);

            Assert.Equal(4, Clr(r, "Id"));
            Assert.Equal(false, Clr(r, "IsActive"));
            Assert.Equal(61, Clr(r, "Age"));
            Assert.Equal((short)1000, Clr(r, "Score"));
            Assert.Equal(250.25m, Clr(r, "Salary"));
            Assert.Equal("Dmitri", Clr(r, "FirstName"));
            Assert.Equal("Díaz", Clr(r, "LastName"));       // Unicode nvarchar
            Assert.Equal("Long tenure", Clr(r, "Notes"));
        }

        [Fact]
        public void DeletedRow_ReconstructsAsInsertLiteralSql()
        {
            DataRecord r = _images.Deleted("dbo.Employees", 2);
            // Spot-check that decoded values render as valid T-SQL literals for UNDO scripts.
            Assert.Equal("2", r["Id"]!.Value.ToSqlLiteral());
            Assert.Equal("N'Bob'", r["FirstName"]!.Value.ToSqlLiteral());
            Assert.Equal("NULL", r["Notes"]!.Value.ToSqlLiteral());
        }
    }
}
