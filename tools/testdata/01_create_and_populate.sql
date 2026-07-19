/*
    Test-data generator for SqlLogAnalyzer.

    Creates a FULL-recovery database with two heap tables:
      * dbo.Employees   - a small, readable example table.
      * dbo.TypeSamples - one column per supported SQL data type, to validate the
                          decoder end-to-end against SQL Server's own storage.

    Both tables are heaps (no clustered index) so physical column order equals
    creation order, keeping the decoder's schema mapping unambiguous.

    Rows are inserted then deleted, so the log holds LOP_INSERT_ROWS and
    LOP_DELETE_ROWS records whose row images we decode offline.
*/
SET NOCOUNT ON;

IF DB_ID('RecoveryTest') IS NOT NULL
BEGIN
    ALTER DATABASE RecoveryTest SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
    DROP DATABASE RecoveryTest;
END
GO

CREATE DATABASE RecoveryTest;
GO
ALTER DATABASE RecoveryTest SET RECOVERY FULL;
GO
USE RecoveryTest;
GO

CREATE TABLE dbo.Employees
(
    Id        INT               NOT NULL,
    IsActive  BIT               NOT NULL,
    Age       TINYINT           NOT NULL,
    Score     SMALLINT          NOT NULL,
    Salary    MONEY             NOT NULL,
    Balance   DECIMAL(18,4)     NOT NULL,
    Ratio     FLOAT             NOT NULL,
    HireDate  DATE              NOT NULL,
    CreatedAt DATETIME          NOT NULL,
    RowGuid   UNIQUEIDENTIFIER  NOT NULL,
    FirstName VARCHAR(50)       NOT NULL,
    LastName  NVARCHAR(50)      NOT NULL,
    Notes     VARCHAR(200)          NULL
);
GO

CREATE TABLE dbo.TypeSamples
(
    Id                 INT              NOT NULL,
    ColBigInt          BIGINT           NOT NULL,
    ColBit             BIT              NOT NULL,
    ColBit2            BIT              NOT NULL,   -- adjacent bit => tests bit packing
    ColTinyInt         TINYINT          NOT NULL,
    ColSmallInt        SMALLINT         NOT NULL,
    ColReal            REAL             NOT NULL,
    ColFloat           FLOAT            NOT NULL,
    ColSmallMoney      SMALLMONEY       NOT NULL,
    ColMoney           MONEY            NOT NULL,
    ColDecimal         DECIMAL(18,4)    NOT NULL,
    ColNumeric         NUMERIC(9,2)     NOT NULL,   -- 5-byte decimal storage
    ColDate            DATE             NOT NULL,
    ColTime            TIME(7)          NOT NULL,
    ColSmallDateTime   SMALLDATETIME    NOT NULL,
    ColDateTime        DATETIME         NOT NULL,
    ColDateTime2       DATETIME2(7)     NOT NULL,
    ColDateTimeOffset  DATETIMEOFFSET(7) NOT NULL,
    ColGuid            UNIQUEIDENTIFIER NOT NULL,
    ColChar            CHAR(5)          NOT NULL,
    ColNChar           NCHAR(4)         NOT NULL,
    ColBinary          BINARY(4)        NOT NULL,
    ColVarChar         VARCHAR(50)      NOT NULL,
    ColNVarChar        NVARCHAR(50)     NOT NULL,
    ColVarBinary       VARBINARY(50)    NOT NULL,
    ColNullable        VARCHAR(10)          NULL
);
GO

BACKUP DATABASE RecoveryTest TO DISK = N'/var/opt/mssql/backup/RecoveryTest_full.bak' WITH INIT, FORMAT;
GO

INSERT INTO dbo.Employees (Id, IsActive, Age, Score, Salary, Balance, Ratio, HireDate, CreatedAt, RowGuid, FirstName, LastName, Notes)
VALUES
 (1, 1, 30,  100,  5000.0000, 12345.6789, 1.5,      '2020-01-15', '2020-01-15T09:30:00', '11111111-1111-1111-1111-111111111111', 'Alice',   N'Anderson', 'First employee'),
 (2, 0, 45,  -50,  7500.5000,     0.0001, 3.141592, '2019-06-01', '2019-06-01T14:00:00', '22222222-2222-2222-2222-222222222222', 'Bob',     N'Brown',    NULL),
 (3, 1, 28,    0, 12000.7500, 99999.9999, -2.5,     '2021-03-10', '2021-03-10T08:00:00', '33333333-3333-3333-3333-333333333333', 'Carol',   N'Çelik',    'Has unicode surname'),
 (4, 0, 61, 1000,   250.2500,     1.0000, 0.0,      '2005-12-31', '2005-12-31T23:59:59', '44444444-4444-4444-4444-444444444444', 'Dmitri',  N'Díaz',     'Long tenure'),
 (5, 1, 19,   42,   100.0000,    42.4200, 100.25,   '2023-07-04', '2023-07-04T12:00:00', '55555555-5555-5555-5555-555555555555', 'Eve',     N'Evans',    NULL);
GO

INSERT INTO dbo.TypeSamples VALUES
 (1, 1234567890123, 1, 0, 255, -12345, 1.25, 3.5,
  12.3400, 9999999.9999, 12345.6789, 1234567.89,
  '2022-02-22', '13:45:30.1234567', '2022-02-22T13:46:00', '2022-02-22T13:45:30.123',
  '2022-02-22T13:45:30.1234567', '2022-02-22T13:45:30.1234567+05:30',
  '0A0B0C0D-0E0F-1011-1213-141516171819',
  'ABC', N'WXYZ', 0xDEADBEEF,
  'Hello, World', N'Unicode snow', 0x0102030405, NULL),
 (2, -1, 0, 1, 0, 32767, -2.5, -0.5,
  -1.0000, -5000.0000, -12345.6789, -1234567.89,
  '0001-01-01', '00:00:00.0000000', '2079-06-06T23:59:00', '1900-01-01T00:00:00',
  '9999-12-31T23:59:59.9999999', '2000-01-01T00:00:00-08:00',
  'FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF',
  'Z', N'A', 0x00000000,
  '', N'x', 0x, 'present');
GO

DELETE FROM dbo.Employees WHERE Id IN (2, 4);
GO
DELETE FROM dbo.TypeSamples WHERE Id IN (1, 2);
GO

SELECT 'EmployeesRemaining' AS Marker, COUNT(*) AS Cnt FROM dbo.Employees;
GO
