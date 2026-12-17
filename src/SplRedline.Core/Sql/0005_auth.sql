-- users are deactivated, never deleted, so signatures and audit rows always resolve to a person

CREATE TABLE dbo.AppUser (
    UserId              nvarchar(450)  NOT NULL CONSTRAINT PK_AppUser PRIMARY KEY,
    UserName            nvarchar(256)  NOT NULL,
    NormalizedUserName  nvarchar(256)  NOT NULL CONSTRAINT UQ_AppUser_NormalizedUserName UNIQUE,
    DisplayName         nvarchar(256)  NOT NULL,
    PasswordHash        nvarchar(max)  NULL,
    SecurityStamp       nvarchar(100)  NOT NULL,
    ConcurrencyStamp    nvarchar(100)  NOT NULL,
    LockoutEnabled      bit            NOT NULL,
    LockoutEnd          datetimeoffset(3) NULL,
    AccessFailedCount   int            NOT NULL CONSTRAINT DF_AppUser_AccessFailedCount DEFAULT 0,
    IsActive            bit            NOT NULL CONSTRAINT DF_AppUser_IsActive DEFAULT 1,
    CreatedUtc          datetime2(3)   NOT NULL CONSTRAINT DF_AppUser_CreatedUtc DEFAULT sysutcdatetime()
);

CREATE TABLE dbo.AppRole (
    RoleName  varchar(20) NOT NULL CONSTRAINT PK_AppRole PRIMARY KEY
);

INSERT dbo.AppRole (RoleName) VALUES ('Author'), ('Reviewer'), ('QAApprover'), ('Admin');

CREATE TABLE dbo.AppUserRole (
    UserId    nvarchar(450) NOT NULL CONSTRAINT FK_AppUserRole_User REFERENCES dbo.AppUser,
    RoleName  varchar(20)   NOT NULL CONSTRAINT FK_AppUserRole_Role REFERENCES dbo.AppRole,
    CONSTRAINT PK_AppUserRole PRIMARY KEY (UserId, RoleName)
);
GO

-- role check every workflow proc calls; inactive users hold no roles
CREATE FUNCTION dbo.fn_UserHasRole (@UserId nvarchar(450), @RoleName varchar(20))
RETURNS bit
AS
BEGIN
    RETURN CASE WHEN EXISTS (
        SELECT 1 FROM dbo.AppUserRole r JOIN dbo.AppUser u ON u.UserId = r.UserId
        WHERE r.UserId = @UserId AND r.RoleName = @RoleName AND u.IsActive = 1) THEN 1 ELSE 0 END;
END
GO

CREATE PROCEDURE dbo.usp_User_Create
    @UserId             nvarchar(450),
    @UserName           nvarchar(256),
    @NormalizedUserName nvarchar(256),
    @DisplayName        nvarchar(256),
    @PasswordHash       nvarchar(max),
    @SecurityStamp      nvarchar(100),
    @ConcurrencyStamp   nvarchar(100),
    @LockoutEnabled     bit
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF EXISTS (SELECT 1 FROM dbo.AppUser WHERE NormalizedUserName = @NormalizedUserName)
        THROW 50409, 'User name is taken.', 1;

    BEGIN TRAN;
    INSERT dbo.AppUser (UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp, LockoutEnabled)
    VALUES (@UserId, @UserName, @NormalizedUserName, @DisplayName, @PasswordHash, @SecurityStamp, @ConcurrencyStamp, @LockoutEnabled);
    INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
    VALUES (@UserId, 'User', 0, 'Created', @UserName);
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_User_FindById
    @UserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp,
           LockoutEnabled, LockoutEnd, AccessFailedCount, IsActive
    FROM dbo.AppUser WHERE UserId = @UserId;
END
GO

CREATE PROCEDURE dbo.usp_User_FindByName
    @NormalizedUserName nvarchar(256)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT UserId, UserName, NormalizedUserName, DisplayName, PasswordHash, SecurityStamp, ConcurrencyStamp,
           LockoutEnabled, LockoutEnd, AccessFailedCount, IsActive
    FROM dbo.AppUser WHERE NormalizedUserName = @NormalizedUserName;
END
GO

-- optimistic concurrency: caller passes the stamp it read, a mismatch means someone else saved first
CREATE PROCEDURE dbo.usp_User_Update
    @UserId                   nvarchar(450),
    @ExpectedConcurrencyStamp nvarchar(100),
    @UserName                 nvarchar(256),
    @NormalizedUserName       nvarchar(256),
    @DisplayName              nvarchar(256),
    @PasswordHash             nvarchar(max),
    @SecurityStamp            nvarchar(100),
    @ConcurrencyStamp         nvarchar(100),
    @LockoutEnabled           bit,
    @LockoutEnd               datetimeoffset(3),
    @AccessFailedCount        int
AS
BEGIN
    SET NOCOUNT ON;
    UPDATE dbo.AppUser
    SET UserName = @UserName, NormalizedUserName = @NormalizedUserName, DisplayName = @DisplayName,
        PasswordHash = @PasswordHash, SecurityStamp = @SecurityStamp, ConcurrencyStamp = @ConcurrencyStamp,
        LockoutEnabled = @LockoutEnabled, LockoutEnd = @LockoutEnd, AccessFailedCount = @AccessFailedCount
    WHERE UserId = @UserId AND ConcurrencyStamp = @ExpectedConcurrencyStamp;

    IF @@ROWCOUNT = 0
        THROW 50409, 'User was changed by someone else.', 1;
END
GO

CREATE PROCEDURE dbo.usp_UserRole_Add
    @UserId   nvarchar(450),
    @RoleName varchar(20)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    IF NOT EXISTS (SELECT 1 FROM dbo.AppRole WHERE RoleName = @RoleName)
        THROW 50422, 'Unknown role.', 1;

    BEGIN TRAN;
    IF NOT EXISTS (SELECT 1 FROM dbo.AppUserRole WHERE UserId = @UserId AND RoleName = @RoleName)
    BEGIN
        INSERT dbo.AppUserRole (UserId, RoleName) VALUES (@UserId, @RoleName);
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@UserId, 'User', 0, 'RoleGranted', @RoleName);
    END
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_UserRole_Remove
    @UserId   nvarchar(450),
    @RoleName varchar(20)
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    BEGIN TRAN;
    DELETE dbo.AppUserRole WHERE UserId = @UserId AND RoleName = @RoleName;
    IF @@ROWCOUNT > 0
        INSERT dbo.AuditEvent (UserId, EntityType, EntityId, Action, Detail)
        VALUES (@UserId, 'User', 0, 'RoleRevoked', @RoleName);
    COMMIT;
END
GO

CREATE PROCEDURE dbo.usp_UserRole_ListForUser
    @UserId nvarchar(450)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT RoleName FROM dbo.AppUserRole WHERE UserId = @UserId ORDER BY RoleName;
END
GO

CREATE PROCEDURE dbo.usp_UserRole_ListUsers
    @RoleName varchar(20)
AS
BEGIN
    SET NOCOUNT ON;
    SELECT u.UserId, u.UserName, u.NormalizedUserName, u.DisplayName, u.PasswordHash, u.SecurityStamp, u.ConcurrencyStamp,
           u.LockoutEnabled, u.LockoutEnd, u.AccessFailedCount, u.IsActive
    FROM dbo.AppUser u JOIN dbo.AppUserRole r ON r.UserId = u.UserId
    WHERE r.RoleName = @RoleName;
END
GO
