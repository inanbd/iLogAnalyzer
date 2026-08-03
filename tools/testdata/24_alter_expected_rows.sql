/*
    The 11 deleted rows exactly as SQL Server held them at the moment of deletion.
    This is what a correct recovery run must reproduce, and it is grouped by the
    physical layout the record actually had on disk:

      OLD  the original 15-column layout. Rows 7/23/42/58/91 were deleted before
           the ALTERs; rows 12/77 were deleted *after* them but were never
           rewritten, so their images are still in the old layout, Weight and
           Notes values included.
      NEW  rows 101/103/105, inserted after the ALTERs.
      RW   row 33, rewritten by an UPDATE after the ALTERs (so the added columns
           are materialised) and only then deleted.

    Emitted as: ROW|<layout>|<OrderId>|<column>=<value>|<column>=<value>|...
    NULLs are rendered as the literal (null); this is a text oracle for diffing,
    not a data interchange format.
*/
SET NOCOUNT ON;
USE AlterVerify;
GO

DECLARE @old TABLE (OrderId INT);
INSERT INTO @old VALUES (7), (23), (42), (58), (91), (12), (77);

SELECT 'ROW|OLD|' + CAST(e.OrderId AS VARCHAR(10))
     + '|OrderId='      + CAST(e.OrderId AS VARCHAR(10))
     + '|CustomerId='   + CAST(e.CustomerId AS VARCHAR(10))
     + '|IsPaid='       + CAST(e.IsPaid AS VARCHAR(1))
     + '|IsShipped='    + CAST(e.IsShipped AS VARCHAR(1))
     + '|Quantity='     + CAST(e.Quantity AS VARCHAR(3))
     + '|UnitPrice='    + CONVERT(VARCHAR(30), e.UnitPrice)
     + '|Discount='     + CONVERT(VARCHAR(30), e.Discount)
     + '|Weight='       + CONVERT(VARCHAR(30), e.Weight, 3)
     + '|OrderDate='    + CONVERT(VARCHAR(10), e.OrderDate, 23)
     + '|PlacedAt='     + CONVERT(VARCHAR(30), e.PlacedAt, 121)
     + '|TrackingId='   + CAST(e.TrackingId AS VARCHAR(40))
     + '|Region='       + e.Region
     + '|CustomerName=' + e.CustomerName
     + '|Notes='        + ISNULL(CAST(e.Notes AS NVARCHAR(200)), N'(null)')
     + '|Sku='          + e.Sku
FROM dbo.Era1Rows e
JOIN @old o ON o.OrderId = e.OrderId
ORDER BY e.OrderId;
GO

SELECT 'ROW|NEW|' + CAST(e.OrderId AS VARCHAR(10))
     + '|OrderId='      + CAST(e.OrderId AS VARCHAR(10))
     + '|CustomerId='   + CAST(e.CustomerId AS VARCHAR(10))
     + '|IsPaid='       + CAST(e.IsPaid AS VARCHAR(1))
     + '|IsShipped='    + CAST(e.IsShipped AS VARCHAR(1))
     + '|Quantity='     + CAST(e.Quantity AS VARCHAR(3))
     + '|UnitPrice='    + CONVERT(VARCHAR(30), e.UnitPrice)
     + '|Discount='     + CONVERT(VARCHAR(30), e.Discount)
     + '|OrderDate='    + CONVERT(VARCHAR(10), e.OrderDate, 23)
     + '|PlacedAt='     + CONVERT(VARCHAR(30), e.PlacedAt, 121)
     + '|TrackingId='   + CAST(e.TrackingId AS VARCHAR(40))
     + '|Region='       + e.Region
     + '|CustomerName=' + e.CustomerName
     + '|Sku='          + e.Sku
     + '|Priority='     + CAST(e.Priority AS VARCHAR(3))
     + '|ShippedOn='    + ISNULL(CONVERT(VARCHAR(10), e.ShippedOn, 23), '(null)')
     + '|Comment='      + ISNULL(e.Comment, '(null)')
FROM dbo.Era2Rows e
WHERE e.OrderId IN (101, 103, 105)
ORDER BY e.OrderId;
GO

SELECT 'ROW|RW|' + CAST(e.OrderId AS VARCHAR(10))
     + '|OrderId='      + CAST(e.OrderId AS VARCHAR(10))
     + '|CustomerId='   + CAST(e.CustomerId AS VARCHAR(10))
     + '|IsPaid='       + CAST(e.IsPaid AS VARCHAR(1))
     + '|IsShipped='    + CAST(e.IsShipped AS VARCHAR(1))
     + '|Quantity='     + CAST(e.Quantity AS VARCHAR(3))
     + '|UnitPrice='    + CONVERT(VARCHAR(30), e.UnitPrice)
     + '|Discount='     + CONVERT(VARCHAR(30), e.Discount)
     + '|OrderDate='    + CONVERT(VARCHAR(10), e.OrderDate, 23)
     + '|PlacedAt='     + CONVERT(VARCHAR(30), e.PlacedAt, 121)
     + '|TrackingId='   + CAST(e.TrackingId AS VARCHAR(40))
     + '|Region='       + e.Region
     + '|CustomerName=' + e.CustomerName
     + '|Sku='          + e.Sku
     + '|Priority='     + CAST(e.Priority AS VARCHAR(3))
     + '|ShippedOn='    + ISNULL(CONVERT(VARCHAR(10), e.ShippedOn, 23), '(null)')
     + '|Comment='      + ISNULL(e.Comment, '(null)')
FROM dbo.Era2UpdatedRow e
ORDER BY e.OrderId;
GO
