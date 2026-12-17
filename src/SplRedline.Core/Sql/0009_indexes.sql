-- foreign keys had no indexes, so every "sections of version X" read scanned the whole LabelSection table.
-- under concurrent drafts those scans queued behind other transactions' inserts and deadlocked (found by the simulator)
CREATE UNIQUE INDEX UX_LabelSection_Version_Ordinal ON dbo.LabelSection (LabelVersionId, Ordinal);
CREATE INDEX IX_LabelSection_Parent ON dbo.LabelSection (ParentSectionId) WHERE ParentSectionId IS NOT NULL;
CREATE INDEX IX_LabelVersion_Product ON dbo.LabelVersion (ProductId) INCLUDE (StatusId, SplVersion, CreatedBy);
CREATE INDEX IX_ChangeRequest_Version ON dbo.ChangeRequest (LabelVersionId);
CREATE INDEX IX_WorkflowTransition_Version ON dbo.WorkflowTransition (LabelVersionId);
CREATE INDEX IX_Signature_Version ON dbo.Signature (LabelVersionId);
GO

CREATE OR ALTER FUNCTION dbo.fn_LabelVersion_Hash (@LabelVersionId int)
RETURNS binary(32)
AS
BEGIN
    RETURN (
        SELECT HASHBYTES('SHA2_256', CAST(
            STRING_AGG(CAST(SectionKey + NCHAR(31) + Title + NCHAR(31) AS nvarchar(max)) + ContentXml + NCHAR(30), N'')
                WITHIN GROUP (ORDER BY Ordinal)
            COLLATE Latin1_General_100_BIN2_UTF8 AS varchar(max)))
        FROM dbo.LabelSection WITH (FORCESEEK)
        WHERE LabelVersionId = @LabelVersionId);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Draft_Create
    @SetId         uniqueidentifier,
    @UserId        nvarchar(450),
    @Title         nvarchar(200),
    @Justification nvarchar(4000)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Author') = 0
        THROW 50403, 'Only an Author can start a label change.', 1;
    IF LEN(TRIM(ISNULL(@Title, N''))) = 0 OR LEN(TRIM(ISNULL(@Justification, N''))) = 0
        THROW 50422, 'A change needs a title and a justification.', 1;

    BEGIN TRAN;
    DECLARE @ProductId int, @BaseId int, @Id int;
    SELECT @ProductId = ProductId FROM dbo.Product WITH (UPDLOCK, HOLDLOCK) WHERE SetId = @SetId;
    IF @ProductId IS NULL
        THROW 50404, 'Product not found.', 1;
    SELECT @BaseId = LabelVersionId FROM dbo.LabelVersion WHERE ProductId = @ProductId AND StatusId = 4;
    IF @BaseId IS NULL
        THROW 50409, 'The product has no Effective label to change.', 1;
    IF EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE ProductId = @ProductId AND StatusId IN (1, 2, 3))
        THROW 50409, 'A change is already open for this product.', 1;

    INSERT dbo.LabelVersion (ProductId, StatusId, BasedOnVersionId, ContentHash, CreatedBy)
    SELECT @ProductId, 1, @BaseId, ContentHash, @UserId FROM dbo.LabelVersion WHERE LabelVersionId = @BaseId;
    SET @Id = SCOPE_IDENTITY();

    -- seeks keep this to the base version's rows and this draft's own row; a scan here runs into other drafts'
    -- uncommitted rows, and two drafts created at once deadlock (reproduced by the simulator on small tables)
    INSERT dbo.LabelSection (LabelVersionId, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId)
    SELECT @Id, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId
    FROM dbo.LabelSection WITH (FORCESEEK) WHERE LabelVersionId = @BaseId
    OPTION (LOOP JOIN);

    UPDATE child
    SET ParentSectionId = newParent.LabelSectionId
    FROM dbo.LabelSection child WITH (FORCESEEK)
    JOIN dbo.LabelSection oldChild WITH (FORCESEEK) ON oldChild.LabelVersionId = @BaseId AND oldChild.Ordinal = child.Ordinal
    JOIN dbo.LabelSection oldParent WITH (FORCESEEK) ON oldParent.LabelSectionId = oldChild.ParentSectionId
    JOIN dbo.LabelSection newParent WITH (FORCESEEK) ON newParent.LabelVersionId = @Id AND newParent.Ordinal = oldParent.Ordinal
    WHERE child.LabelVersionId = @Id
    OPTION (LOOP JOIN);

    UPDATE dbo.LabelVersion SET ContentHash = dbo.fn_LabelVersion_Hash(@Id) WHERE LabelVersionId = @Id;

    INSERT dbo.ChangeRequest (ProductId, LabelVersionId, Title, Justification, CreatedBy)
    VALUES (@ProductId, @Id, TRIM(@Title), TRIM(@Justification), @UserId);
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
    VALUES (@Id, NULL, 1, @UserId, TRIM(@Title));
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @Id, 'DraftCreated', CONCAT(N'based on version ', @BaseId, N': ', TRIM(@Title)));
    COMMIT;

    SELECT @Id AS LabelVersionId;
END
GO
