CREATE TYPE dbo.SectionList AS TABLE (
    Ordinal          int              NOT NULL PRIMARY KEY,
    ParentOrdinal    int              NULL,
    LoincCode        varchar(10)      NOT NULL,
    LoincDisplayName nvarchar(200)    NOT NULL,
    SectionKey       nvarchar(400)    NOT NULL,
    Title            nvarchar(2000)   NOT NULL,
    ContentText      nvarchar(max)    NOT NULL,
    ContentXml       nvarchar(max)    NOT NULL,
    SplSectionId     uniqueidentifier NULL
);
GO

CREATE TYPE dbo.NdcList AS TABLE (
    Ndc              varchar(20)   NOT NULL PRIMARY KEY,
    ProprietaryName  nvarchar(200) NOT NULL
);
GO

CREATE PROCEDURE dbo.usp_ImportJob_Start
    @SetId  uniqueidentifier,
    @UserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    INSERT dbo.ImportJob (SetId, RequestedBy, Status) VALUES (@SetId, @UserId, 'Running');
    SELECT CAST(SCOPE_IDENTITY() AS int) AS ImportJobId;
END
GO

CREATE PROCEDURE dbo.usp_ImportJob_Finish
    @ImportJobId      int,
    @Status           varchar(10),
    @VersionsImported int,
    @Error            nvarchar(max) = NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @Status NOT IN ('Succeeded', 'Failed')
        THROW 50422, 'Status must be Succeeded or Failed.', 1;

    UPDATE dbo.ImportJob
    SET Status = @Status, VersionsImported = @VersionsImported, Error = @Error, FinishedUtc = sysutcdatetime()
    WHERE ImportJobId = @ImportJobId AND Status = 'Running';

    IF @@ROWCOUNT = 0
        THROW 50404, 'Running import job not found.', 1;
END
GO

CREATE PROCEDURE dbo.usp_Product_Upsert
    @SetId   uniqueidentifier,
    @Title   nvarchar(500),
    @Labeler nvarchar(200),
    @UserId  nvarchar(450)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF NULLIF(LTRIM(@Title), N'') IS NULL
        THROW 50422, 'Title is required.', 1;

    BEGIN TRAN;
    DECLARE @ProductId int = (SELECT ProductId FROM dbo.Product WITH (UPDLOCK, HOLDLOCK) WHERE SetId = @SetId);

    IF @ProductId IS NULL
    BEGIN
        INSERT dbo.Product (SetId, Title, Labeler) VALUES (@SetId, @Title, @Labeler);
        SET @ProductId = SCOPE_IDENTITY();
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@UserId, 'Product', @ProductId, 'Created', CONCAT(N'setid ', @SetId));
    END
    ELSE
        UPDATE dbo.Product SET Title = @Title, Labeler = @Labeler WHERE ProductId = @ProductId;
    COMMIT;

    SELECT @ProductId AS ProductId;
END
GO

CREATE PROCEDURE dbo.usp_Product_SetNdcs
    @ProductId int,
    @Ndcs      dbo.NdcList READONLY
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.Product WHERE ProductId = @ProductId)
        THROW 50404, 'Product not found.', 1;

    BEGIN TRAN;
    DELETE dbo.ProductNdc WHERE ProductId = @ProductId;
    INSERT dbo.ProductNdc (ProductId, Ndc, ProprietaryName) SELECT @ProductId, Ndc, ProprietaryName FROM @Ndcs;
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_ListSplVersions
    @SetId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    SELECT v.SplVersion
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    WHERE p.SetId = @SetId AND v.SplVersion IS NOT NULL;
END
GO

-- imported versions are published labels: newest SPL version is Effective, older ones Superseded
CREATE PROCEDURE dbo.usp_LabelVersion_Import
    @ProductId     int,
    @SplVersion    int,
    @SplDocumentId uniqueidentifier,
    @EffectiveDate date,
    @ContentHash   binary(32),
    @Sections      dbo.SectionList READONLY,
    @UserId        nvarchar(450)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF @SplVersion IS NULL OR @SplVersion < 1
        THROW 50422, 'SplVersion must be positive.', 1;
    IF NOT EXISTS (SELECT 1 FROM @Sections)
        THROW 50422, 'A label version needs at least one section.', 1;
    IF EXISTS (SELECT 1 FROM @Sections s WHERE s.ParentOrdinal IS NOT NULL
               AND NOT EXISTS (SELECT 1 FROM @Sections p WHERE p.Ordinal = s.ParentOrdinal))
        THROW 50422, 'Section parent ordinal not found.', 1;

    BEGIN TRAN;
    IF NOT EXISTS (SELECT 1 FROM dbo.Product WITH (UPDLOCK, HOLDLOCK) WHERE ProductId = @ProductId)
        THROW 50404, 'Product not found.', 1;
    IF EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE ProductId = @ProductId AND SplVersion = @SplVersion)
        THROW 50409, 'This SPL version is already imported.', 1;

    DECLARE @CurrentId int, @CurrentSpl int;
    SELECT @CurrentId = LabelVersionId, @CurrentSpl = SplVersion
    FROM dbo.LabelVersion WHERE ProductId = @ProductId AND StatusId = 4;

    -- shortcut: an Effective version authored in app always wins over imports, revisit with change control in week 5
    DECLARE @StatusId tinyint =
        CASE WHEN @CurrentId IS NULL THEN 4
             WHEN @CurrentSpl IS NOT NULL AND @SplVersion > @CurrentSpl THEN 4
             ELSE 5 END;

    IF @StatusId = 4 AND @CurrentId IS NOT NULL
    BEGIN
        UPDATE dbo.LabelVersion SET StatusId = 5 WHERE LabelVersionId = @CurrentId;
        INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
        VALUES (@CurrentId, 4, 5, @UserId, CONCAT(N'Superseded by imported SPL version ', @SplVersion));
    END

    INSERT dbo.SectionType (LoincCode, DisplayName)
    SELECT DISTINCT s.LoincCode, s.LoincDisplayName
    FROM @Sections s
    WHERE NOT EXISTS (SELECT 1 FROM dbo.SectionType t WHERE t.LoincCode = s.LoincCode);

    INSERT dbo.LabelVersion (ProductId, StatusId, SplVersion, SplDocumentId, EffectiveDate, ContentHash, CreatedBy)
    VALUES (@ProductId, @StatusId, @SplVersion, @SplDocumentId, @EffectiveDate, @ContentHash, @UserId);
    DECLARE @LabelVersionId int = SCOPE_IDENTITY();

    INSERT dbo.LabelSection (LabelVersionId, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId)
    SELECT @LabelVersionId, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId
    FROM @Sections;

    UPDATE child
    SET ParentSectionId = parent.LabelSectionId
    FROM dbo.LabelSection child
    JOIN @Sections s ON s.Ordinal = child.Ordinal
    JOIN dbo.LabelSection parent ON parent.LabelVersionId = @LabelVersionId AND parent.Ordinal = s.ParentOrdinal
    WHERE child.LabelVersionId = @LabelVersionId;

    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
    VALUES (@LabelVersionId, NULL, @StatusId, @UserId, CONCAT(N'Imported SPL version ', @SplVersion));

    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'Imported',
            CONCAT(N'spl version ', @SplVersion, N', sha256 ', CONVERT(varchar(64), @ContentHash, 2)));
    COMMIT;

    SELECT @LabelVersionId AS LabelVersionId;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_ListByProduct
    @SetId uniqueidentifier
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.Product WHERE SetId = @SetId)
        THROW 50404, 'Product not found.', 1;

    SELECT v.LabelVersionId, v.SplVersion, s.Name AS Status, v.EffectiveDate,
           CONVERT(varchar(64), v.ContentHash, 2) AS ContentHash,
           (SELECT COUNT(*) FROM dbo.LabelSection x WHERE x.LabelVersionId = v.LabelVersionId) AS SectionCount
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    JOIN dbo.WorkflowStatus s ON s.StatusId = v.StatusId
    WHERE p.SetId = @SetId
    ORDER BY v.SplVersion DESC;
END
GO
