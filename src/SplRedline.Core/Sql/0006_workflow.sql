-- change control: Draft -> InReview -> Approved -> Effective, with send back, reject and withdraw
-- every proc re-checks role, status and content hash itself; the app only adds the password check before signing

-- one open change per product, so two drafts never race to become Effective
CREATE UNIQUE INDEX UX_LabelVersion_OneOpen ON dbo.LabelVersion (ProductId) WHERE StatusId IN (1, 2, 3);
GO

-- must match ContentHash.cs byte for byte: utf-8 of key US title US xml RS, by ordinal
CREATE FUNCTION dbo.fn_LabelVersion_Hash (@LabelVersionId int)
RETURNS binary(32)
AS
BEGIN
    RETURN (
        SELECT HASHBYTES('SHA2_256', CAST(
            STRING_AGG(CAST(SectionKey + NCHAR(31) + Title + NCHAR(31) AS nvarchar(max)) + ContentXml + NCHAR(30), N'')
                WITHIN GROUP (ORDER BY Ordinal)
            COLLATE Latin1_General_100_BIN2_UTF8 AS varchar(max)))
        FROM dbo.LabelSection
        WHERE LabelVersionId = @LabelVersionId);
END
GO

-- a changed section is high risk if its own type or any ancestor's type is; drafts keep the base's section keys
CREATE FUNCTION dbo.fn_HighRiskChanged (@DraftId int, @BaseId int)
RETURNS bit
AS
BEGIN
    DECLARE @Changed bit = 0;
    WITH tree AS (
        SELECT x.LabelSectionId, t.IsHighRisk
        FROM dbo.LabelSection x
        JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
        WHERE x.LabelVersionId = @DraftId AND x.ParentSectionId IS NULL
        UNION ALL
        SELECT c.LabelSectionId, CAST(CASE WHEN tree.IsHighRisk = 1 OR t.IsHighRisk = 1 THEN 1 ELSE 0 END AS bit)
        FROM dbo.LabelSection c
        JOIN tree ON c.ParentSectionId = tree.LabelSectionId
        JOIN dbo.SectionType t ON t.LoincCode = c.LoincCode
    )
    SELECT @Changed = 1
    WHERE EXISTS (
        SELECT 1
        FROM dbo.LabelSection d
        JOIN tree ON tree.LabelSectionId = d.LabelSectionId AND tree.IsHighRisk = 1
        LEFT JOIN dbo.LabelSection b ON b.LabelVersionId = @BaseId AND b.SectionKey = d.SectionKey
        WHERE d.LabelVersionId = @DraftId
          AND (b.LabelSectionId IS NULL OR b.Title <> d.Title COLLATE Latin1_General_100_BIN2
               OR b.ContentXml <> d.ContentXml COLLATE Latin1_General_100_BIN2));
    RETURN @Changed;
END
GO

CREATE PROCEDURE dbo.usp_Draft_Create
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

    INSERT dbo.LabelSection (LabelVersionId, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId)
    SELECT @Id, Ordinal, LoincCode, SectionKey, Title, ContentText, ContentXml, SplSectionId
    FROM dbo.LabelSection WHERE LabelVersionId = @BaseId;

    UPDATE child
    SET ParentSectionId = newParent.LabelSectionId
    FROM dbo.LabelSection child
    JOIN dbo.LabelSection oldChild ON oldChild.LabelVersionId = @BaseId AND oldChild.Ordinal = child.Ordinal
    JOIN dbo.LabelSection oldParent ON oldParent.LabelSectionId = oldChild.ParentSectionId
    JOIN dbo.LabelSection newParent ON newParent.LabelVersionId = @Id AND newParent.Ordinal = oldParent.Ordinal
    WHERE child.LabelVersionId = @Id;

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

CREATE PROCEDURE dbo.usp_Draft_UpdateSection
    @LabelVersionId int,
    @LabelSectionId int,
    @ContentXml     nvarchar(max),
    @ContentText    nvarchar(max),
    @ExpectedHash   binary(32),
    @UserId         nvarchar(450)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Author') = 0
        THROW 50403, 'Only an Author can edit a draft.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450), @Key nvarchar(400);
    SELECT @Status = StatusId, @CreatedBy = CreatedBy
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 1
        THROW 50409, 'Only drafts can be edited.', 1;
    IF @CreatedBy <> @UserId
        THROW 50403, 'Only the author of this draft can edit it.', 1;
    IF @ExpectedHash IS NULL OR dbo.fn_LabelVersion_Hash(@LabelVersionId) <> @ExpectedHash
        THROW 50409, 'The draft changed since you opened it. Reload and edit again.', 1;
    SELECT @Key = SectionKey FROM dbo.LabelSection WHERE LabelSectionId = @LabelSectionId AND LabelVersionId = @LabelVersionId;
    IF @Key IS NULL
        THROW 50404, 'Section not found in this draft.', 1;

    UPDATE dbo.LabelSection SET ContentXml = @ContentXml, ContentText = @ContentText WHERE LabelSectionId = @LabelSectionId;
    DECLARE @Hash binary(32) = dbo.fn_LabelVersion_Hash(@LabelVersionId);
    UPDATE dbo.LabelVersion SET ContentHash = @Hash WHERE LabelVersionId = @LabelVersionId;
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'SectionEdited', CONCAT(@Key, N', sha256 ', CONVERT(varchar(64), @Hash, 2)));
    COMMIT;

    SELECT CONVERT(varchar(64), @Hash, 2) AS ContentHash;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_Submit
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @ExpectedHash   binary(32),
    @RequiresReview bit
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Author') = 0
        THROW 50403, 'Only an Author can submit a draft.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450), @BaseId int;
    SELECT @Status = StatusId, @CreatedBy = CreatedBy, @BaseId = BasedOnVersionId
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 1
        THROW 50409, 'Only drafts can be submitted.', 1;
    IF @CreatedBy <> @UserId
        THROW 50403, 'Only the author of this draft can submit it.', 1;

    DECLARE @Hash binary(32) = dbo.fn_LabelVersion_Hash(@LabelVersionId);
    IF @ExpectedHash IS NULL OR @Hash <> @ExpectedHash
        THROW 50409, 'The draft changed since you opened it. Review it again before signing.', 1;
    IF @Hash = dbo.fn_LabelVersion_Hash(@BaseId)
        THROW 50422, 'The draft has no changes.', 1;

    -- the app adds dose changes it detects; the proc enforces the section rule on its own
    DECLARE @Requires bit = CASE WHEN @RequiresReview = 1 OR dbo.fn_HighRiskChanged(@LabelVersionId, @BaseId) = 1 THEN 1 ELSE 0 END;

    UPDATE dbo.LabelVersion SET StatusId = 2, ContentHash = @Hash, RequiresReview = @Requires WHERE LabelVersionId = @LabelVersionId;
    INSERT dbo.Signature (LabelVersionId, UserId, UserDisplayName, Meaning, ContentHash)
    SELECT @LabelVersionId, UserId, DisplayName, 'Authored', @Hash FROM dbo.AppUser WHERE UserId = @UserId;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId)
    VALUES (@LabelVersionId, 1, 2, @UserId);
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'Submitted',
            CONCAT(N'signed Authored, sha256 ', CONVERT(varchar(64), @Hash, 2), N', reviewer signature ', IIF(@Requires = 1, N'required', N'not required')));
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_SignReview
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @ExpectedHash   binary(32)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Reviewer') = 0
        THROW 50403, 'Only a Reviewer can sign a review.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450);
    SELECT @Status = StatusId, @CreatedBy = CreatedBy
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 2
        THROW 50409, 'Only versions in review can be reviewed.', 1;
    IF @CreatedBy = @UserId
        THROW 50403, 'Authors cannot review their own change.', 1;

    DECLARE @Hash binary(32) = dbo.fn_LabelVersion_Hash(@LabelVersionId);
    IF @ExpectedHash IS NULL OR @Hash <> @ExpectedHash
        THROW 50409, 'The content changed since you opened it. Review it again before signing.', 1;
    -- signatures from before the latest submit belong to an earlier review round
    DECLARE @RoundStart bigint = (SELECT MAX(SignatureId) FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND Meaning = 'Authored');
    IF EXISTS (SELECT 1 FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND SignatureId > @RoundStart
               AND Meaning = 'Reviewed' AND UserId = @UserId)
        THROW 50409, 'You already signed this review.', 1;

    INSERT dbo.Signature (LabelVersionId, UserId, UserDisplayName, Meaning, ContentHash)
    SELECT @LabelVersionId, UserId, DisplayName, 'Reviewed', @Hash FROM dbo.AppUser WHERE UserId = @UserId;
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'Reviewed', CONCAT(N'signed Reviewed, sha256 ', CONVERT(varchar(64), @Hash, 2)));
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_SendBack
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @Reason         nvarchar(1000)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Reviewer') = 0 AND dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0
        THROW 50403, 'Only a Reviewer or QA Approver can send a change back.', 1;
    IF LEN(TRIM(ISNULL(@Reason, N''))) = 0
        THROW 50422, 'Say what needs to change.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450);
    SELECT @Status = StatusId, @CreatedBy = CreatedBy
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 2
        THROW 50409, 'Only versions in review can be sent back.', 1;
    IF @CreatedBy = @UserId
        THROW 50403, 'Authors cannot send back their own change.', 1;

    UPDATE dbo.LabelVersion SET StatusId = 1 WHERE LabelVersionId = @LabelVersionId;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
    VALUES (@LabelVersionId, 2, 1, @UserId, TRIM(@Reason));
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'SentBack', TRIM(@Reason));
    COMMIT;
END
GO

-- author withdraws a draft, or a reviewer or QA approver rejects a submitted or approved change
CREATE PROCEDURE dbo.usp_LabelVersion_Reject
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @Reason         nvarchar(1000)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF LEN(TRIM(ISNULL(@Reason, N''))) = 0
        THROW 50422, 'A reason is required.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450);
    SELECT @Status = StatusId, @CreatedBy = CreatedBy
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status NOT IN (1, 2, 3)
        THROW 50409, 'This version is not an open change.', 1;
    IF @Status = 1 AND (@CreatedBy <> @UserId OR dbo.fn_UserHasRole(@UserId, 'Author') = 0)
        THROW 50403, 'Only the author can withdraw a draft.', 1;
    IF @Status IN (2, 3) AND (@CreatedBy = @UserId
        OR (dbo.fn_UserHasRole(@UserId, 'Reviewer') = 0 AND dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0))
        THROW 50403, 'Only a Reviewer or QA Approver other than the author can reject a change.', 1;

    UPDATE dbo.LabelVersion SET StatusId = 6 WHERE LabelVersionId = @LabelVersionId;
    UPDATE dbo.ChangeRequest SET ClosedUtc = sysutcdatetime() WHERE LabelVersionId = @LabelVersionId AND ClosedUtc IS NULL;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
    VALUES (@LabelVersionId, @Status, 6, @UserId, TRIM(@Reason));
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, IIF(@Status = 1, 'Withdrawn', 'Rejected'), TRIM(@Reason));
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_Approve
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @ExpectedHash   binary(32)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0
        THROW 50403, 'Only a QA Approver can approve a change.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @CreatedBy nvarchar(450), @Requires bit;
    SELECT @Status = StatusId, @CreatedBy = CreatedBy, @Requires = RequiresReview
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 2
        THROW 50409, 'Only versions in review can be approved.', 1;
    IF @CreatedBy = @UserId
        THROW 50403, 'Authors cannot approve their own change.', 1;
    IF EXISTS (SELECT 1 FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND Meaning = 'Reviewed' AND UserId = @UserId)
        THROW 50403, 'A reviewer of this change cannot also approve it.', 1;

    DECLARE @Hash binary(32) = dbo.fn_LabelVersion_Hash(@LabelVersionId);
    IF @ExpectedHash IS NULL OR @Hash <> @ExpectedHash
        THROW 50409, 'The content changed since you opened it. Review it again before signing.', 1;
    DECLARE @RoundStart bigint = (SELECT MAX(SignatureId) FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND Meaning = 'Authored');
    IF @Requires = 1 AND NOT EXISTS (
        SELECT 1 FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND SignatureId > @RoundStart
        AND Meaning = 'Reviewed' AND ContentHash = @Hash)
        THROW 50409, 'This change needs a reviewer signature before approval.', 1;

    UPDATE dbo.LabelVersion SET StatusId = 3 WHERE LabelVersionId = @LabelVersionId;
    INSERT dbo.Signature (LabelVersionId, UserId, UserDisplayName, Meaning, ContentHash)
    SELECT @LabelVersionId, UserId, DisplayName, 'Approved', @Hash FROM dbo.AppUser WHERE UserId = @UserId;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId)
    VALUES (@LabelVersionId, 2, 3, @UserId);
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'Approved', CONCAT(N'signed Approved, sha256 ', CONVERT(varchar(64), @Hash, 2)));
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_LabelVersion_MakeEffective
    @LabelVersionId int,
    @UserId         nvarchar(450),
    @EffectiveDate  date
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0
        THROW 50403, 'Only a QA Approver can make a change Effective.', 1;

    BEGIN TRAN;
    DECLARE @Status tinyint, @BaseId int, @ProductId int;
    SELECT @Status = StatusId, @BaseId = BasedOnVersionId, @ProductId = ProductId
    FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @LabelVersionId;
    IF @Status IS NULL
        THROW 50404, 'Label version not found.', 1;
    IF @Status <> 3
        THROW 50409, 'Only approved versions can be made Effective.', 1;
    IF NOT EXISTS (SELECT 1 FROM dbo.LabelVersion WITH (UPDLOCK, HOLDLOCK) WHERE LabelVersionId = @BaseId AND StatusId = 4)
        THROW 50409, 'The Effective label changed after this draft was started. Reject it and start a new change.', 1;
    IF NOT EXISTS (
        SELECT 1 FROM (SELECT TOP (1) ContentHash FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId AND Meaning = 'Approved' ORDER BY SignatureId DESC) a
        WHERE a.ContentHash = dbo.fn_LabelVersion_Hash(@LabelVersionId))
        THROW 50409, 'The content no longer matches the approval signature.', 1;

    SET @EffectiveDate = ISNULL(@EffectiveDate, CAST(sysutcdatetime() AS date));
    UPDATE dbo.LabelVersion SET StatusId = 5 WHERE LabelVersionId = @BaseId;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId, Reason)
    VALUES (@BaseId, 4, 5, @UserId, CONCAT(N'Superseded by change ', @LabelVersionId));
    UPDATE dbo.LabelVersion SET StatusId = 4, EffectiveDate = @EffectiveDate WHERE LabelVersionId = @LabelVersionId;
    INSERT dbo.WorkflowTransition (LabelVersionId, FromStatusId, ToStatusId, UserId)
    VALUES (@LabelVersionId, 3, 4, @UserId);
    UPDATE dbo.ChangeRequest SET ClosedUtc = sysutcdatetime() WHERE LabelVersionId = @LabelVersionId AND ClosedUtc IS NULL;
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'LabelVersion', @LabelVersionId, 'MadeEffective', CONCAT(N'effective ', @EffectiveDate, N', supersedes version ', @BaseId));
    COMMIT;
END
GO

-- header, signatures (each re-checked against the stored content), transitions
CREATE PROCEDURE dbo.usp_LabelVersion_GetWorkflow
    @LabelVersionId int
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE LabelVersionId = @LabelVersionId)
        THROW 50404, 'Label version not found.', 1;

    DECLARE @Current binary(32) = dbo.fn_LabelVersion_Hash(@LabelVersionId);

    SELECT v.LabelVersionId, s.Name AS Status, v.CreatedBy, COALESCE(u.DisplayName, v.CreatedBy) AS CreatedByName,
           v.BasedOnVersionId, b.SplVersion AS BasedOnSplVersion, v.RequiresReview,
           CONVERT(varchar(64), @Current, 2) AS CurrentHash, CAST(IIF(v.ContentHash = @Current, 1, 0) AS bit) AS StoredHashMatches,
           cr.Title AS ChangeTitle, cr.Justification
    FROM dbo.LabelVersion v
    JOIN dbo.WorkflowStatus s ON s.StatusId = v.StatusId
    LEFT JOIN dbo.AppUser u ON u.UserId = v.CreatedBy
    LEFT JOIN dbo.LabelVersion b ON b.LabelVersionId = v.BasedOnVersionId
    LEFT JOIN dbo.ChangeRequest cr ON cr.LabelVersionId = v.LabelVersionId
    WHERE v.LabelVersionId = @LabelVersionId;

    SELECT SignatureId, UserId, UserDisplayName, Meaning, CONVERT(varchar(64), ContentHash, 2) AS ContentHash, SignedUtc,
           CAST(IIF(ContentHash = @Current, 1, 0) AS bit) AS MatchesContent
    FROM dbo.Signature WHERE LabelVersionId = @LabelVersionId ORDER BY SignatureId;

    SELECT f.Name AS FromStatus, t.Name AS ToStatus, w.UserId, COALESCE(u.DisplayName, w.UserId) AS UserName, w.Reason, w.OccurredUtc
    FROM dbo.WorkflowTransition w
    LEFT JOIN dbo.WorkflowStatus f ON f.StatusId = w.FromStatusId
    JOIN dbo.WorkflowStatus t ON t.StatusId = w.ToStatusId
    LEFT JOIN dbo.AppUser u ON u.UserId = w.UserId
    WHERE w.LabelVersionId = @LabelVersionId
    ORDER BY w.WorkflowTransitionId;
END
GO

CREATE PROCEDURE dbo.usp_AuditEvent_List
    @UserId   nvarchar(450),
    @BeforeId bigint = NULL,
    @Take     int = 100
AS
BEGIN
    SET NOCOUNT ON;
    IF dbo.fn_UserHasRole(@UserId, 'Admin') = 0 AND dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0
        THROW 50403, 'Only an Admin or QA Approver can read the audit trail.', 1;
    IF @Take IS NULL OR @Take < 1 OR @Take > 500
        THROW 50422, 'Take must be between 1 and 500.', 1;

    SELECT TOP (@Take) a.AuditEventId, a.OccurredUtc, a.UserId, COALESCE(u.DisplayName, a.UserId) AS UserName,
           a.EntityType, a.EntityId, a.Action, a.Detail
    FROM dbo.AuditEvent a
    LEFT JOIN dbo.AppUser u ON u.UserId = a.UserId
    WHERE @BeforeId IS NULL OR a.AuditEventId < @BeforeId
    ORDER BY a.AuditEventId DESC;
END
GO
