CREATE PROCEDURE dbo.usp_Dashboard
AS
BEGIN
    SET NOCOUNT ON;

    SELECT v.LabelVersionId, c.Title, p.Title AS Product, u.DisplayName AS Author,
           c.CreatedUtc, u.IsSynthetic,
           CASE WHEN v.StatusId = 1 THEN 'Draft'
                WHEN v.StatusId = 3 THEN 'Approved'
                WHEN v.RequiresReview = 1 AND NOT EXISTS (
                    SELECT 1 FROM dbo.Signature r
                    WHERE r.LabelVersionId = v.LabelVersionId AND r.Meaning = 'Reviewed'
                      AND r.ContentHash = v.ContentHash
                      AND r.SignatureId > (SELECT MAX(a.SignatureId) FROM dbo.Signature a
                                           WHERE a.LabelVersionId = v.LabelVersionId AND a.Meaning = 'Authored')
                ) THEN 'Review'
                ELSE 'Approval' END AS Stage
    FROM dbo.ChangeRequest c
    JOIN dbo.LabelVersion v ON v.LabelVersionId = c.LabelVersionId
    JOIN dbo.Product p ON p.ProductId = c.ProductId
    JOIN dbo.AppUser u ON u.UserId = c.CreatedBy
    WHERE c.ClosedUtc IS NULL AND v.StatusId IN (1, 2, 3)
    ORDER BY c.CreatedUtc, v.LabelVersionId;

    -- Review signatures do not change status. Include them without exposing audit details.
    SELECT TOP (10) e.LabelVersionId, c.Title, u.DisplayName AS Actor, e.ActionName,
           e.OccurredUtc, dbo.fn_IsSyntheticUser(c.CreatedBy) AS IsSynthetic
    FROM (
        SELECT LabelVersionId, UserId, OccurredUtc, WorkflowTransitionId AS EventId,
               CASE ToStatusId WHEN 1 THEN IIF(FromStatusId IS NULL, 'Opened', 'Sent back')
                   WHEN 2 THEN 'Submitted' WHEN 3 THEN 'Approved' WHEN 4 THEN 'Made effective'
                   WHEN 6 THEN IIF(FromStatusId = 1, 'Withdrew', 'Rejected') END AS ActionName
        FROM dbo.WorkflowTransition WHERE ToStatusId IN (1, 2, 3, 4, 6)
        UNION ALL
        SELECT LabelVersionId, UserId, SignedUtc, SignatureId, 'Reviewed'
        FROM dbo.Signature WHERE Meaning = 'Reviewed'
    ) e
    JOIN dbo.ChangeRequest c ON c.LabelVersionId = e.LabelVersionId
    JOIN dbo.AppUser u ON u.UserId = e.UserId
    ORDER BY e.OccurredUtc DESC, e.EventId DESC, e.ActionName;
END
