-- synthetic users come from the workflow simulator; everything they create or sign is flagged in every read path
ALTER TABLE dbo.AppUser ADD IsSynthetic bit NOT NULL CONSTRAINT DF_AppUser_IsSynthetic DEFAULT 0;
GO

CREATE FUNCTION dbo.fn_IsSyntheticUser (@UserId nvarchar(450))
RETURNS bit
AS
BEGIN
    RETURN ISNULL((SELECT IsSynthetic FROM dbo.AppUser WHERE UserId = @UserId), 0);
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_User_FindById
    @UserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp,
           LockoutEnabled, LockoutEnd, AccessFailedCount, IsActive, IsSynthetic
    FROM dbo.AppUser WHERE UserId = @UserId;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_User_FindByName
    @NormalizedUserName nvarchar(256)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp,
           LockoutEnabled, LockoutEnd, AccessFailedCount, IsActive, IsSynthetic
    FROM dbo.AppUser WHERE NormalizedUserName = @NormalizedUserName;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_UserRole_ListUsers
    @RoleName varchar(20)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT u.UserId, u.UserName, u.NormalizedUserName, u.DisplayName, u.PasswordHash, u.SecurityStamp, u.ConcurrencyStamp,
           u.LockoutEnabled, u.LockoutEnd, u.AccessFailedCount, u.IsActive, u.IsSynthetic
    FROM dbo.AppUser u JOIN dbo.AppUserRole r ON r.UserId = u.UserId
    WHERE r.RoleName = @RoleName;
END
GO

-- set once at creation; there is no proc that changes it afterwards
CREATE OR ALTER PROCEDURE dbo.usp_User_Create
    @UserId             nvarchar(450),
    @UserName           nvarchar(256),
    @NormalizedUserName nvarchar(256),
    @DisplayName        nvarchar(256),
    @PasswordHash       nvarchar(max),
    @SecurityStamp      nvarchar(100),
    @ConcurrencyStamp   nvarchar(100),
    @LockoutEnabled     bit,
    @IsSynthetic        bit = 0
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF EXISTS (SELECT 1 FROM dbo.AppUser WHERE NormalizedUserName = @NormalizedUserName)
        THROW 50409, 'User name is taken.', 1;

    BEGIN TRAN;
    INSERT dbo.AppUser (UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp, LockoutEnabled, IsSynthetic)
    VALUES (@UserId, @UserName, @NormalizedUserName, @DisplayName, @PasswordHash, @SecurityStamp, @ConcurrencyStamp, @LockoutEnabled, @IsSynthetic);
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'User', 0, 'Created', IIF(@IsSynthetic = 1, CONCAT(@UserName, N' (synthetic)'), @UserName));
    COMMIT;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Product_List
AS
BEGIN
    SET NOCOUNT ON;
    SELECT p.SetId, p.Title, p.Labeler,
           e.LabelVersionId AS EffectiveVersionId, e.SplVersion AS EffectiveSplVersion, e.PublishedDate AS EffectivePublishedDate,
           (SELECT COUNT(*) FROM dbo.LabelVersion v WHERE v.ProductId = p.ProductId) AS VersionCount,
           ISNULL(dbo.fn_IsSyntheticUser(e.CreatedBy), 0) AS EffectiveIsSynthetic,
           (SELECT COUNT(*) FROM dbo.LabelVersion v WHERE v.ProductId = p.ProductId AND dbo.fn_IsSyntheticUser(v.CreatedBy) = 1) AS SyntheticChanges
    FROM dbo.Product p
    LEFT JOIN dbo.LabelVersion e ON e.ProductId = p.ProductId AND e.StatusId = 4
    ORDER BY p.Title;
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
           (SELECT COUNT(*) FROM dbo.LabelSection x WHERE x.LabelVersionId = v.LabelVersionId) AS SectionCount,
           dbo.fn_IsSyntheticUser(v.CreatedBy) AS IsSynthetic
    FROM dbo.LabelVersion v
    JOIN dbo.Product p ON p.ProductId = v.ProductId
    JOIN dbo.WorkflowStatus s ON s.StatusId = v.StatusId
    WHERE p.SetId = @SetId
    ORDER BY COALESCE(v.SplVersion, 2147483647) DESC, v.LabelVersionId DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_LabelVersion_Get
    @LabelVersionId int
AS
BEGIN
    SET NOCOUNT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE LabelVersionId = @LabelVersionId)
        THROW 50404, 'Label version not found.', 1;

    SELECT v.LabelVersionId, p.SetId, p.Title AS ProductTitle, v.SplVersion, s.Name AS Status,
           v.EffectiveDate, v.PublishedDate, CONVERT(varchar(64), v.ContentHash, 2) AS ContentHash, v.RequiresReview,
           dbo.fn_IsSyntheticUser(v.CreatedBy) AS IsSynthetic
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

CREATE OR ALTER PROCEDURE dbo.usp_LabelVersion_GetWorkflow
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
           cr.Title AS ChangeTitle, cr.Justification, CAST(ISNULL(u.IsSynthetic, 0) AS bit) AS IsSynthetic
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

CREATE OR ALTER PROCEDURE dbo.usp_AuditEvent_List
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
           a.EntityType, a.EntityId, a.Action, a.Detail, CAST(ISNULL(u.IsSynthetic, 0) AS bit) AS IsSynthetic
    FROM dbo.AuditEvent a
    LEFT JOIN dbo.AppUser u ON u.UserId = a.UserId
    WHERE @BeforeId IS NULL OR a.AuditEventId < @BeforeId
    ORDER BY a.AuditEventId DESC;
END
GO

CREATE OR ALTER PROCEDURE dbo.usp_Admin_User_List
    @ActingUserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    EXEC dbo.usp_Admin_Require @ActingUserId;

    SELECT u.UserId, u.UserName, u.DisplayName, u.IsActive, u.LockoutEnd, u.CreatedUtc,
           ISNULL((SELECT STRING_AGG(CAST(r.RoleName AS varchar(100)), ',') WITHIN GROUP (ORDER BY r.RoleName)
                   FROM dbo.AppUserRole r WHERE r.UserId = u.UserId), '') AS Roles,
           u.IsSynthetic
    FROM dbo.AppUser u
    ORDER BY u.IsActive DESC, u.IsSynthetic, u.DisplayName;
END
GO
