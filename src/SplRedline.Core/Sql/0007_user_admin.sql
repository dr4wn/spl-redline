-- user administration for the Admin role; every change is audited under the acting admin, not the target user.
-- deactivation rotates the security stamp, so the user's open sessions end at the next stamp check (one minute)

-- shared guard: THROW in a nested proc ends the caller's batch, so callers stop here on failure
CREATE PROCEDURE dbo.usp_Admin_Require
    @ActingUserId nvarchar(450),
    @UserId       nvarchar(450) = NULL,
    @UserName     nvarchar(256) = NULL OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    IF dbo.fn_UserHasRole(@ActingUserId, 'Admin') = 0
        THROW 50403, 'Only an Admin can manage users.', 1;
    IF @UserId IS NOT NULL
    BEGIN
        SET @UserName = (SELECT UserName FROM dbo.AppUser WHERE UserId = @UserId);
        IF @UserName IS NULL
            THROW 50404, 'User not found.', 1;
    END
END
GO

CREATE PROCEDURE dbo.usp_Admin_User_List
    @ActingUserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    EXEC dbo.usp_Admin_Require @ActingUserId;

    SELECT u.UserId, u.UserName, u.DisplayName, u.IsActive, u.LockoutEnd, u.CreatedUtc,
           ISNULL((SELECT STRING_AGG(CAST(r.RoleName AS varchar(100)), ',') WITHIN GROUP (ORDER BY r.RoleName)
                   FROM dbo.AppUserRole r WHERE r.UserId = u.UserId), '') AS Roles
    FROM dbo.AppUser u
    ORDER BY u.IsActive DESC, u.DisplayName;
END
GO

CREATE PROCEDURE dbo.usp_Admin_User_SetRole
    @ActingUserId nvarchar(450),
    @UserId       nvarchar(450),
    @RoleName     varchar(20),
    @Grant        bit
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    DECLARE @UserName nvarchar(256);
    EXEC dbo.usp_Admin_Require @ActingUserId, @UserId, @UserName OUTPUT;
    IF NOT EXISTS (SELECT 1 FROM dbo.AppRole WHERE RoleName = @RoleName)
        THROW 50422, 'Unknown role.', 1;
    -- keeps at least the acting admin able to administer
    IF @Grant = 0 AND @RoleName = 'Admin' AND @UserId = @ActingUserId
        THROW 50409, 'You cannot remove your own Admin role.', 1;

    BEGIN TRAN;
    IF @Grant = 1 AND NOT EXISTS (SELECT 1 FROM dbo.AppUserRole WHERE UserId = @UserId AND RoleName = @RoleName)
    BEGIN
        INSERT dbo.AppUserRole (UserId, RoleName) VALUES (@UserId, @RoleName);
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@ActingUserId, 'User', 0, 'RoleGranted', CONCAT(@RoleName, N' to ', @UserName));
    END
    IF @Grant = 0
    BEGIN
        DELETE dbo.AppUserRole WHERE UserId = @UserId AND RoleName = @RoleName;
        IF @@ROWCOUNT > 0
            INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
            VALUES (@ActingUserId, 'User', 0, 'RoleRevoked', CONCAT(@RoleName, N' from ', @UserName));
    END
    -- role claims live in the cookie; a new stamp makes live sessions pick up the change
    UPDATE dbo.AppUser SET SecurityStamp = CONVERT(nvarchar(100), NEWID()), ConcurrencyStamp = CONVERT(nvarchar(100), NEWID())
    WHERE UserId = @UserId;
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_Admin_User_SetActive
    @ActingUserId nvarchar(450),
    @UserId       nvarchar(450),
    @IsActive     bit
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    DECLARE @UserName nvarchar(256);
    EXEC dbo.usp_Admin_Require @ActingUserId, @UserId, @UserName OUTPUT;
    IF @UserId = @ActingUserId
        THROW 50409, 'You cannot deactivate your own account.', 1;

    BEGIN TRAN;
    UPDATE dbo.AppUser
    SET IsActive = @IsActive, SecurityStamp = CONVERT(nvarchar(100), NEWID()), ConcurrencyStamp = CONVERT(nvarchar(100), NEWID())
    WHERE UserId = @UserId AND IsActive <> @IsActive;
    IF @@ROWCOUNT > 0
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@ActingUserId, 'User', 0, CASE WHEN @IsActive = 1 THEN 'UserReactivated' ELSE 'UserDeactivated' END, @UserName);
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_Admin_User_Unlock
    @ActingUserId nvarchar(450),
    @UserId       nvarchar(450)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    DECLARE @UserName nvarchar(256);
    EXEC dbo.usp_Admin_Require @ActingUserId, @UserId, @UserName OUTPUT;

    BEGIN TRAN;
    UPDATE dbo.AppUser SET LockoutEnd = NULL, AccessFailedCount = 0, ConcurrencyStamp = CONVERT(nvarchar(100), NEWID())
    WHERE UserId = @UserId AND (LockoutEnd IS NOT NULL OR AccessFailedCount > 0);
    IF @@ROWCOUNT > 0
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@ActingUserId, 'User', 0, 'UserUnlocked', @UserName);
    COMMIT;
END
GO
