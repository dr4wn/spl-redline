CREATE INDEX IX_AuditEvent_Entity ON dbo.AuditEvent (EntityType, EntityId, AuditEventId);
GO

-- One serializable, read-only snapshot for a closed change. The application login still has EXECUTE only.
CREATE PROCEDURE dbo.usp_EvidenceBundle_Get
    @LabelVersionId int,
    @UserId         nvarchar(450)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;

    BEGIN TRY
        SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
        BEGIN TRAN;

        IF dbo.fn_UserHasRole(@UserId, 'Admin') = 0 AND dbo.fn_UserHasRole(@UserId, 'QAApprover') = 0
            THROW 50403, 'Only an Admin or QA Approver can export evidence.', 1;
        IF NOT EXISTS (SELECT 1 FROM dbo.LabelVersion WHERE LabelVersionId = @LabelVersionId)
            THROW 50404, 'Label version not found.', 1;
        IF NOT EXISTS (
            SELECT 1
            FROM dbo.LabelVersion v
            JOIN dbo.ChangeRequest cr ON cr.LabelVersionId = v.LabelVersionId
            WHERE v.LabelVersionId = @LabelVersionId
              AND v.BasedOnVersionId IS NOT NULL
              AND cr.ClosedUtc IS NOT NULL)
            THROW 50409, 'Evidence can only be exported for a closed change.', 1;

        SELECT cr.ChangeRequestId, v.LabelVersionId, p.SetId, p.Title AS ProductTitle, p.Labeler,
               status.Name AS Status, v.SplVersion, v.EffectiveDate, v.PublishedDate,
               CONVERT(varchar(64), v.ContentHash, 2) AS StoredContentHash,
               CONVERT(varchar(64), dbo.fn_LabelVersion_Hash(v.LabelVersionId), 2) AS CalculatedContentHash,
               CAST(IIF(v.ContentHash = dbo.fn_LabelVersion_Hash(v.LabelVersionId), 1, 0) AS bit) AS StoredHashMatches,
               v.RequiresReview, dbo.fn_IsSyntheticUser(v.CreatedBy) AS IsSynthetic,
               b.LabelVersionId AS BasedOnVersionId, baseStatus.Name AS BasedOnStatus, b.SplVersion AS BasedOnSplVersion,
               b.EffectiveDate AS BasedOnEffectiveDate, b.PublishedDate AS BasedOnPublishedDate,
               CONVERT(varchar(64), b.ContentHash, 2) AS BasedOnStoredContentHash,
               CONVERT(varchar(64), dbo.fn_LabelVersion_Hash(b.LabelVersionId), 2) AS BasedOnCalculatedContentHash,
               CAST(IIF(b.ContentHash = dbo.fn_LabelVersion_Hash(b.LabelVersionId), 1, 0) AS bit) AS BasedOnStoredHashMatches,
               cr.Title AS ChangeTitle, cr.Justification, cr.CreatedBy,
               COALESCE(author.DisplayName, cr.CreatedBy) AS CreatedByName, cr.CreatedUtc, cr.ClosedUtc
        FROM dbo.LabelVersion v
        JOIN dbo.Product p ON p.ProductId = v.ProductId
        JOIN dbo.WorkflowStatus status ON status.StatusId = v.StatusId
        JOIN dbo.LabelVersion b ON b.LabelVersionId = v.BasedOnVersionId
        JOIN dbo.WorkflowStatus baseStatus ON baseStatus.StatusId = b.StatusId
        JOIN dbo.ChangeRequest cr ON cr.LabelVersionId = v.LabelVersionId
        LEFT JOIN dbo.AppUser author ON author.UserId = cr.CreatedBy
        WHERE v.LabelVersionId = @LabelVersionId;

        ;WITH tree AS (
            SELECT x.LabelSectionId, t.IsHighRisk
            FROM dbo.LabelSection x
            JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
            JOIN dbo.LabelVersion v ON v.BasedOnVersionId = x.LabelVersionId
            WHERE v.LabelVersionId = @LabelVersionId AND x.ParentSectionId IS NULL
            UNION ALL
            SELECT c.LabelSectionId, CAST(IIF(tree.IsHighRisk = 1 OR t.IsHighRisk = 1, 1, 0) AS bit)
            FROM dbo.LabelSection c
            JOIN tree ON c.ParentSectionId = tree.LabelSectionId
            JOIN dbo.SectionType t ON t.LoincCode = c.LoincCode
        )
        SELECT x.LabelSectionId, x.ParentSectionId, parent.Ordinal AS ParentOrdinal, x.Ordinal,
               x.LoincCode, t.DisplayName AS LoincDisplayName, x.SectionKey, x.Title,
               x.ContentText, x.ContentXml, tree.IsHighRisk
        FROM dbo.LabelSection x
        JOIN tree ON tree.LabelSectionId = x.LabelSectionId
        JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
        LEFT JOIN dbo.LabelSection parent ON parent.LabelSectionId = x.ParentSectionId
        ORDER BY x.Ordinal;

        ;WITH tree AS (
            SELECT x.LabelSectionId, t.IsHighRisk
            FROM dbo.LabelSection x
            JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
            WHERE x.LabelVersionId = @LabelVersionId AND x.ParentSectionId IS NULL
            UNION ALL
            SELECT c.LabelSectionId, CAST(IIF(tree.IsHighRisk = 1 OR t.IsHighRisk = 1, 1, 0) AS bit)
            FROM dbo.LabelSection c
            JOIN tree ON c.ParentSectionId = tree.LabelSectionId
            JOIN dbo.SectionType t ON t.LoincCode = c.LoincCode
        )
        SELECT x.LabelSectionId, x.ParentSectionId, parent.Ordinal AS ParentOrdinal, x.Ordinal,
               x.LoincCode, t.DisplayName AS LoincDisplayName, x.SectionKey, x.Title,
               x.ContentText, x.ContentXml, tree.IsHighRisk
        FROM dbo.LabelSection x
        JOIN tree ON tree.LabelSectionId = x.LabelSectionId
        JOIN dbo.SectionType t ON t.LoincCode = x.LoincCode
        LEFT JOIN dbo.LabelSection parent ON parent.LabelSectionId = x.ParentSectionId
        WHERE x.LabelVersionId = @LabelVersionId
        ORDER BY x.Ordinal;

        SELECT s.SignatureId, s.UserId, s.UserDisplayName, s.Meaning,
               CONVERT(varchar(64), s.ContentHash, 2) AS ContentHash, s.SignedUtc,
               dbo.fn_IsSyntheticUser(s.UserId) AS IsSynthetic
        FROM dbo.Signature s
        WHERE s.LabelVersionId = @LabelVersionId
        ORDER BY s.SignatureId;

        SELECT w.WorkflowTransitionId, fromStatus.Name AS FromStatus, toStatus.Name AS ToStatus,
               w.UserId, COALESCE(u.DisplayName, w.UserId) AS UserName, w.Reason, w.OccurredUtc,
               dbo.fn_IsSyntheticUser(w.UserId) AS IsSynthetic
        FROM dbo.WorkflowTransition w
        LEFT JOIN dbo.WorkflowStatus fromStatus ON fromStatus.StatusId = w.FromStatusId
        JOIN dbo.WorkflowStatus toStatus ON toStatus.StatusId = w.ToStatusId
        LEFT JOIN dbo.AppUser u ON u.UserId = w.UserId
        WHERE w.LabelVersionId = @LabelVersionId
        ORDER BY w.WorkflowTransitionId;

        SELECT a.AuditEventId, a.OccurredUtc, a.UserId, COALESCE(u.DisplayName, a.UserId) AS UserName,
               a.Action, a.Detail, dbo.fn_IsSyntheticUser(a.UserId) AS IsSynthetic
        FROM dbo.AuditEvent a
        LEFT JOIN dbo.AppUser u ON u.UserId = a.UserId
        WHERE a.EntityType = 'LabelVersion' AND a.EntityId = @LabelVersionId
        ORDER BY a.AuditEventId;

        COMMIT;
        SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
    END TRY
    BEGIN CATCH
        IF @@TRANCOUNT > 0 ROLLBACK;
        SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
        THROW;
    END CATCH
END
GO
