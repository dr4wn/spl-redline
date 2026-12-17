-- DailyMed publication date; EffectiveDate in the SPL is the label revision date and often older
ALTER TABLE dbo.LabelVersion ADD PublishedDate date NULL;
GO

CREATE TYPE dbo.VersionDateList AS TABLE (
    SplVersion    int  NOT NULL PRIMARY KEY,
    PublishedDate date NOT NULL
);
GO

CREATE PROCEDURE dbo.usp_LabelVersion_SetPublishedDates
    @SetId uniqueidentifier,
    @Dates dbo.VersionDateList READONLY
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE v
    SET PublishedDate = d.PublishedDate
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    JOIN @Dates d ON d.SplVersion = v.SplVersion
    WHERE p.SetId = @SetId AND (v.PublishedDate IS NULL OR v.PublishedDate <> d.PublishedDate);
END
GO

CREATE PROCEDURE dbo.usp_Product_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT p.SetId, p.Title, p.Labeler,
           e.LabelVersionId AS EffectiveVersionId, e.SplVersion AS EffectiveSplVersion, e.PublishedDate AS EffectivePublishedDate,
           (SELECT COUNT(*) FROM dbo.LabelVersion v WHERE v.ProductId = p.ProductId) AS VersionCount
    FROM dbo.Product p
    LEFT JOIN dbo.LabelVersion e ON e.ProductId = p.ProductId AND e.StatusId = 4
    ORDER BY p.Title;
END
GO

CREATE PROCEDURE dbo.usp_Product_Get
    @SetId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    DECLARE @ProductId int = (SELECT ProductId FROM dbo.Product WHERE SetId = @SetId);
    IF @ProductId IS NULL
        THROW 50404, 'Product not found.', 1;

    SELECT SetId, Title, Labeler FROM dbo.Product WHERE ProductId = @ProductId;
    SELECT Ndc, ProprietaryName FROM dbo.ProductNdc WHERE ProductId = @ProductId ORDER BY Ndc;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_LabelVersion_ListByProduct
    @SetId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.Product WHERE SetId = @SetId)
        THROW 50404, 'Product not found.', 1;

    SELECT v.LabelVersionId, v.SplVersion, s.Name AS Status, v.EffectiveDate, v.PublishedDate,
           CONVERT(varchar(64), v.ContentHash, 2) AS ContentHash,
           (SELECT COUNT(*) FROM dbo.LabelSection x WHERE x.LabelVersionId = v.LabelVersionId) AS SectionCount
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    JOIN dbo.WorkflowStatus s ON s.StatusId = v.StatusId
    WHERE p.SetId = @SetId
    ORDER BY COALESCE(v.SplVersion, 2147483647) DESC, v.LabelVersionId DESC;
END
GO

-- a section is high risk when its own type or any ancestor's type is
CREATE PROCEDURE dbo.usp_LabelVersion_Get
    @LabelVersionId int
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE LabelVersionId = @LabelVersionId)
        THROW 50404, 'Label version not found.', 1;

    SELECT v.LabelVersionId, p.SetId, p.Title AS ProductTitle, v.SplVersion, s.Name AS Status,
           v.EffectiveDate, v.PublishedDate, CONVERT(varchar(64), v.ContentHash, 2) AS ContentHash, v.RequiresReview
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    JOIN dbo.WorkflowStatus s ON s.StatusId = v.StatusId
    WHERE v.LabelVersionId = @LabelVersionId;

    WITH tree AS (
        SELECT x.LabelSectionId, t.IsHighRisk
        FROM dbo.LabelSection x
        JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
        WHERE x.LabelVersionId = @LabelVersionId AND x.ParentSectionId IS NULL
        UNION ALL
        SELECT c.LabelSectionId, CAST(CASE WHEN tree.IsHighRisk = 1 OR t.IsHighRisk = 1 THEN 1 ELSE 0 END AS bit)
        FROM dbo.LabelSection c
        JOIN tree ON c.ParentSectionId = tree.LabelSectionId
        JOIN dbo.SectionType t ON t.LoincCode = c.LoincCode
    )
    SELECT x.LabelSectionId, x.ParentSectionId, x.Ordinal, x.LoincCode, t.DisplayName AS LoincDisplayName,
           x.SectionKey, x.Title, x.ContentText, x.ContentXml, tree.IsHighRisk
    FROM dbo.LabelSection x
    JOIN tree ON tree.LabelSectionId = x.LabelSectionId
    JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
    ORDER BY x.Ordinal;
END
GO
