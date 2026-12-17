-- lookups

CREATE TABLE dbo.WorkflowStatus (
    StatusId   tinyint      NOT NULL CONSTRAINT PK_WorkflowStatus PRIMARY KEY,
    Name       varchar(20)  NOT NULL CONSTRAINT UQ_WorkflowStatus_Name UNIQUE
);

INSERT dbo.WorkflowStatus (StatusId, Name) VALUES
    (1, 'Draft'), (2, 'InReview'), (3, 'Approved'), (4, 'Effective'), (5, 'Superseded'), (6, 'Rejected');

CREATE TABLE dbo.SectionType (
    LoincCode    varchar(10)   NOT NULL CONSTRAINT PK_SectionType PRIMARY KEY,
    DisplayName  nvarchar(200) NOT NULL,
    IsHighRisk   bit           NOT NULL CONSTRAINT DF_SectionType_IsHighRisk DEFAULT 0
);

-- products

CREATE TABLE dbo.Product (
    ProductId   int              NOT NULL IDENTITY CONSTRAINT PK_Product PRIMARY KEY,
    SetId       uniqueidentifier NOT NULL CONSTRAINT UQ_Product_SetId UNIQUE,
    Title       nvarchar(500)    NOT NULL,
    Labeler     nvarchar(200)    NULL,
    CreatedUtc  datetime2(3)     NOT NULL CONSTRAINT DF_Product_CreatedUtc DEFAULT sysutcdatetime()
);

CREATE TABLE dbo.ProductNdc (
    ProductId    int           NOT NULL CONSTRAINT FK_ProductNdc_Product REFERENCES dbo.Product,
    Ndc          varchar(20)   NOT NULL,
    ProprietaryName nvarchar(200) NOT NULL,
    CONSTRAINT PK_ProductNdc PRIMARY KEY (ProductId, Ndc)
);

-- versions

CREATE TABLE dbo.LabelVersion (
    LabelVersionId    int              NOT NULL IDENTITY CONSTRAINT PK_LabelVersion PRIMARY KEY,
    ProductId         int              NOT NULL CONSTRAINT FK_LabelVersion_Product REFERENCES dbo.Product,
    StatusId          tinyint          NOT NULL CONSTRAINT FK_LabelVersion_Status REFERENCES dbo.WorkflowStatus,
    SplVersion        int              NULL,  -- null for drafts authored in app
    SplDocumentId     uniqueidentifier NULL,
    EffectiveDate     date             NULL,
    BasedOnVersionId  int              NULL CONSTRAINT FK_LabelVersion_BasedOn REFERENCES dbo.LabelVersion,
    ContentHash       binary(32)       NOT NULL,
    RequiresReview    bit              NOT NULL CONSTRAINT DF_LabelVersion_RequiresReview DEFAULT 0,
    CreatedBy         nvarchar(450)    NOT NULL,
    CreatedUtc        datetime2(3)     NOT NULL CONSTRAINT DF_LabelVersion_CreatedUtc DEFAULT sysutcdatetime(),
    RowVer            rowversion       NOT NULL
);

CREATE UNIQUE INDEX UX_LabelVersion_OneEffective ON dbo.LabelVersion (ProductId) WHERE StatusId = 4;
CREATE UNIQUE INDEX UX_LabelVersion_SplVersion ON dbo.LabelVersion (ProductId, SplVersion) WHERE SplVersion IS NOT NULL;

CREATE TABLE dbo.LabelSection (
    LabelSectionId   int              NOT NULL IDENTITY CONSTRAINT PK_LabelSection PRIMARY KEY,
    LabelVersionId   int              NOT NULL CONSTRAINT FK_LabelSection_Version REFERENCES dbo.LabelVersion,
    ParentSectionId  int              NULL CONSTRAINT FK_LabelSection_Parent REFERENCES dbo.LabelSection,
    Ordinal          int              NOT NULL,
    LoincCode        varchar(10)      NOT NULL CONSTRAINT FK_LabelSection_Type REFERENCES dbo.SectionType,
    SectionKey       nvarchar(400)    NOT NULL,
    Title            nvarchar(2000)   NOT NULL,
    ContentText      nvarchar(max)    NOT NULL,
    ContentXml       nvarchar(max)    NOT NULL,
    SplSectionId     uniqueidentifier NULL,
    CONSTRAINT UQ_LabelSection_Ordinal UNIQUE (LabelVersionId, Ordinal),
    CONSTRAINT UQ_LabelSection_Key UNIQUE (LabelVersionId, SectionKey)
);

-- change control

CREATE TABLE dbo.WorkflowTransition (
    WorkflowTransitionId int           NOT NULL IDENTITY CONSTRAINT PK_WorkflowTransition PRIMARY KEY,
    LabelVersionId       int           NOT NULL CONSTRAINT FK_WorkflowTransition_Version REFERENCES dbo.LabelVersion,
    FromStatusId         tinyint       NULL CONSTRAINT FK_WorkflowTransition_From REFERENCES dbo.WorkflowStatus,
    ToStatusId           tinyint       NOT NULL CONSTRAINT FK_WorkflowTransition_To REFERENCES dbo.WorkflowStatus,
    UserId               nvarchar(450) NOT NULL,
    Reason               nvarchar(1000) NULL,
    OccurredUtc          datetime2(3)  NOT NULL CONSTRAINT DF_WorkflowTransition_OccurredUtc DEFAULT sysutcdatetime()
);

CREATE TABLE dbo.ChangeRequest (
    ChangeRequestId  int            NOT NULL IDENTITY CONSTRAINT PK_ChangeRequest PRIMARY KEY,
    ProductId        int            NOT NULL CONSTRAINT FK_ChangeRequest_Product REFERENCES dbo.Product,
    LabelVersionId   int            NULL CONSTRAINT FK_ChangeRequest_Version REFERENCES dbo.LabelVersion,
    Title            nvarchar(200)  NOT NULL,
    Justification    nvarchar(4000) NOT NULL,
    CreatedBy        nvarchar(450)  NOT NULL,
    CreatedUtc       datetime2(3)   NOT NULL CONSTRAINT DF_ChangeRequest_CreatedUtc DEFAULT sysutcdatetime(),
    ClosedUtc        datetime2(3)   NULL
);

CREATE TABLE dbo.ReviewComment (
    ReviewCommentId  int            NOT NULL IDENTITY CONSTRAINT PK_ReviewComment PRIMARY KEY,
    LabelVersionId   int            NOT NULL CONSTRAINT FK_ReviewComment_Version REFERENCES dbo.LabelVersion,
    LabelSectionId   int            NULL CONSTRAINT FK_ReviewComment_Section REFERENCES dbo.LabelSection,
    UserId           nvarchar(450)  NOT NULL,
    Body             nvarchar(4000) NOT NULL,
    CreatedUtc       datetime2(3)   NOT NULL CONSTRAINT DF_ReviewComment_CreatedUtc DEFAULT sysutcdatetime(),
    ResolvedUtc      datetime2(3)   NULL
);

-- append-only ledger tables, updates and deletes are rejected by the engine

CREATE TABLE dbo.Signature (
    SignatureId     bigint         NOT NULL IDENTITY CONSTRAINT PK_Signature PRIMARY KEY,
    LabelVersionId  int            NOT NULL CONSTRAINT FK_Signature_Version REFERENCES dbo.LabelVersion,
    UserId          nvarchar(450)  NOT NULL,
    UserDisplayName nvarchar(256)  NOT NULL,
    Meaning         varchar(20)    NOT NULL CONSTRAINT CK_Signature_Meaning CHECK (Meaning IN ('Authored', 'Reviewed', 'Approved')),
    ContentHash     binary(32)     NOT NULL,
    SignedUtc       datetime2(3)   NOT NULL CONSTRAINT DF_Signature_SignedUtc DEFAULT sysutcdatetime()
) WITH (LEDGER = ON (APPEND_ONLY = ON));

CREATE TABLE dbo.AuditEvent (
    AuditEventId  bigint         NOT NULL IDENTITY CONSTRAINT PK_AuditEvent PRIMARY KEY,
    OccurredUtc   datetime2(3)   NOT NULL CONSTRAINT DF_AuditEvent_OccurredUtc DEFAULT sysutcdatetime(),
    UserId        nvarchar(450)  NOT NULL,
    EntityType    varchar(40)    NOT NULL,
    EntityId      int            NOT NULL,
    Action        varchar(40)    NOT NULL,
    Detail        nvarchar(4000) NULL
) WITH (LEDGER = ON (APPEND_ONLY = ON));

-- imports

CREATE TABLE dbo.ImportJob (
    ImportJobId       int              NOT NULL IDENTITY CONSTRAINT PK_ImportJob PRIMARY KEY,
    SetId             uniqueidentifier NOT NULL,
    RequestedBy       nvarchar(450)    NOT NULL,
    Status            varchar(10)      NOT NULL CONSTRAINT CK_ImportJob_Status CHECK (Status IN ('Running', 'Succeeded', 'Failed')),
    VersionsImported  int              NOT NULL CONSTRAINT DF_ImportJob_VersionsImported DEFAULT 0,
    Error             nvarchar(max)    NULL,
    StartedUtc        datetime2(3)     NOT NULL CONSTRAINT DF_ImportJob_StartedUtc DEFAULT sysutcdatetime(),
    FinishedUtc       datetime2(3)     NULL
);

-- app login gets EXECUTE only, no table access
CREATE ROLE app_executor;
GRANT EXECUTE ON SCHEMA::dbo TO app_executor;
