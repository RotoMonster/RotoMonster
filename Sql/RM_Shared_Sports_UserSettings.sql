IF OBJECT_ID('dbo.Sports') IS NULL
BEGIN
    CREATE TABLE dbo.Sports (
        Id int NOT NULL CONSTRAINT PK_Sports PRIMARY KEY,
        Code nvarchar(3) NOT NULL CONSTRAINT UX_Sports_Code UNIQUE,
        SportType nvarchar(20) NULL,
        DivisionTitle nvarchar(20) NULL,
        UsesCategories bit NOT NULL,
        UsesPointsPerStat bit NOT NULL,
        DefaultScoringSystem nvarchar(max) NULL,
        StartDayOfWeek int NOT NULL,
        MenuColor nvarchar(10) NULL,
        LogoColor nvarchar(10) NULL,
        LowPoints float NOT NULL,
        HighPoints float NOT NULL,
        PeriodsPerGame int NOT NULL,
        MinutesPerPeriod int NOT NULL,
        ESPNCode nvarchar(5) NULL,
        UseTotalMonsterBar bit NOT NULL
    );
END
GO
MERGE dbo.Sports AS t
USING (VALUES
    (1,'NBA','Basketball','Conference',1,1,'C',1,'ffebe6','b35900',90.0,130.0,4,12,'FBA',0),
    (2,'MLB','Baseball','League',1,1,'C',1,'00b33c','00b33c',0.0,10.0,9,0,'FLB',0),
    (3,'NFL','Football','Conference',0,1,'P',4,'86592d','86592d',15.0,30.0,4,15,'FFL',0),
    (4,'NHL','Hockey','Conference',1,1,'C',1,'0066cc','0066cc',1.0,6.0,3,20,'fhl',0)
) AS s (Id,Code,SportType,DivisionTitle,UsesCategories,UsesPointsPerStat,DefaultScoringSystem,StartDayOfWeek,MenuColor,LogoColor,LowPoints,HighPoints,PeriodsPerGame,MinutesPerPeriod,ESPNCode,UseTotalMonsterBar)
ON t.Id = s.Id
WHEN NOT MATCHED THEN INSERT (Id,Code,SportType,DivisionTitle,UsesCategories,UsesPointsPerStat,DefaultScoringSystem,StartDayOfWeek,MenuColor,LogoColor,LowPoints,HighPoints,PeriodsPerGame,MinutesPerPeriod,ESPNCode,UseTotalMonsterBar)
VALUES (s.Id,s.Code,s.SportType,s.DivisionTitle,s.UsesCategories,s.UsesPointsPerStat,s.DefaultScoringSystem,s.StartDayOfWeek,s.MenuColor,s.LogoColor,s.LowPoints,s.HighPoints,s.PeriodsPerGame,s.MinutesPerPeriod,s.ESPNCode,s.UseTotalMonsterBar);
GO
IF OBJECT_ID('dbo.UserSettings') IS NULL
BEGIN
    CREATE TABLE dbo.UserSettings (
        Id int IDENTITY(1,1) NOT NULL CONSTRAINT PK_UserSettings PRIMARY KEY,
        UserId nvarchar(450) NOT NULL CONSTRAINT FK_UserSettings_AspNetUsers REFERENCES dbo.AspNetUsers(Id) ON DELETE CASCADE,
        SportId int NULL CONSTRAINT FK_UserSettings_Sports REFERENCES dbo.Sports(Id),
        Settings nvarchar(max) NOT NULL CONSTRAINT DF_UserSettings_Settings DEFAULT N'{}',
        DateAdded datetime2 NOT NULL CONSTRAINT DF_UserSettings_DateAdded DEFAULT SYSUTCDATETIME(),
        UpdatedDate datetime2 NULL
    );
    CREATE UNIQUE INDEX UX_UserSettings_User_Sport ON dbo.UserSettings (UserId, SportId);
END
GO
IF OBJECT_ID('dbo.CK_UserSettings_Json') IS NULL
   AND CAST(SERVERPROPERTY('ProductMajorVersion') AS int) >= 13
   AND (SELECT compatibility_level FROM sys.databases WHERE name = DB_NAME()) >= 130
    EXEC('ALTER TABLE dbo.UserSettings ADD CONSTRAINT CK_UserSettings_Json CHECK (ISJSON(Settings) = 1)');
GO
