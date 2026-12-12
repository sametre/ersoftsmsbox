#requires -Version 5.1
<#
ERSoftSMS veritabanini ve ilk aktarimi kurar. SQL Server'in bulundugu Windows
sunucusuna yalniz bu dosyayi kopyalamak yeterlidir. SQL komutlari dosyaya gomuludur.

Windows PowerShell'den:
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\ERSoftSMS-Kur.ps1 -ServerInstance "." -TrustServerCertificate
SQL kullanicisi ile, parola ekranda gizli sorulur:
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\ERSoftSMS-Kur.ps1 -ServerInstance "SUNUCU\INSTANCE" -SqlUser "sa" -TrustServerCertificate
Dakikalik SQL Server Agent gorevi icin -AutomaticSync ekleyin.
Yalniz baglanti/sonuc kontrolu icin -VerifyOnly kullanin.
SQL kullanicisinin kaynakta SELECT ve hedefte kurulum yetkisi olmalidir.
Bu betik SMS gondermez; kaynak veritabanini degistirmez.
#>
[CmdletBinding()]
param(
    [string]$ServerInstance,
    [string]$SqlUser,
    [System.Management.Automation.PSCredential]$Credential,
    [switch]$TrustServerCertificate,
    [switch]$AutomaticSync,
    [switch]$VerifyOnly,
    [ValidateRange(30,7200)][int]$CommandTimeout=600,
    [ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,127}$',Options=[System.Text.RegularExpressions.RegexOptions]::CultureInvariant)][string]$SourceDatabase='EVDUNYASI',
    [ValidatePattern('^ERSoftSMS(?:_[A-Za-z0-9_]+)?$',Options=[System.Text.RegularExpressions.RegexOptions]::CultureInvariant)][string]$TargetDatabase='ERSoftSMS'
)

$ErrorActionPreference='Stop'
Set-StrictMode -Version 2.0

$setupSql = @'
-- SSMS: bu dosyanin tamamini EVDUNYASI ile ayni SQL Server'da calistirin.
-- Kaynaklara yalniz SELECT uygulanir. Kalici yazmalar yalniz ERSoftSMS icindedir.
-- Musteri/ofis/iletisim kopyalanir; finansal gorunumler EVDUNYASI'ni canli okur.
-- Bu dosya SMS gondermez. Uygulama baglantisi ERSoftSMS uzerinden yapilir.
USE [master];
GO
SET NOCOUNT ON;
IF DB_ID(N'EVDUNYASI') IS NULL OR HAS_DBACCESS(N'EVDUNYASI') <> 1
BEGIN
    RAISERROR(N'EVDUNYASI bu sunucuda bulunamadi veya erisim yok. Islem durduruldu.',16,1);
    SET NOEXEC ON;
END;
IF DB_ID(N'ERSoftSMS') IS NULL
    EXEC(N'CREATE DATABASE [ERSoftSMS]');
GO
USE [ERSoftSMS];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF SCHEMA_ID(N'app') IS NULL EXEC(N'CREATE SCHEMA app AUTHORIZATION dbo');
GO
IF OBJECT_ID(N'app.Office',N'U') IS NULL
CREATE TABLE app.Office (
    CompanyCode numeric(4,0) NOT NULL,
    OfficeCode nvarchar(5) NOT NULL,
    OfficeDescription nvarchar(100) NOT NULL,
    IsBlocked bit NOT NULL,
    IsPresent bit NOT NULL,
    SourceUpdatedAt datetime NOT NULL,
    SynchronizedAt datetime2(3) NOT NULL,
    CONSTRAINT PK_ERSoftSMS_Office PRIMARY KEY (CompanyCode,OfficeCode)
);
IF OBJECT_ID(N'app.Customer',N'U') IS NULL
CREATE TABLE app.Customer (
    CompanyCode numeric(4,0) NOT NULL,
    CurrAccTypeCode tinyint NOT NULL,
    CurrAccCode nvarchar(30) NOT NULL,
    OfficeCode nvarchar(5) NOT NULL,
    FullName nvarchar(200) NOT NULL,
    BirthDate date NULL,
    CurrencyCode nvarchar(10) NOT NULL,
    IsBlocked bit NOT NULL,
    IsSendAdvertSMS bit NOT NULL,
    IsPresent bit NOT NULL,
    SourceUpdatedAt datetime NOT NULL,
    SynchronizedAt datetime2(3) NOT NULL,
    CONSTRAINT PK_ERSoftSMS_Customer PRIMARY KEY (CompanyCode,CurrAccTypeCode,CurrAccCode),
    CONSTRAINT CK_ERSoftSMS_CustomerType CHECK (CurrAccTypeCode=4)
);
IF OBJECT_ID(N'app.CustomerCommunication',N'U') IS NULL
CREATE TABLE app.CustomerCommunication (
    CompanyCode numeric(4,0) NOT NULL,
    CommunicationID uniqueidentifier NOT NULL,
    CurrAccTypeCode tinyint NOT NULL,
    CurrAccCode nvarchar(30) NOT NULL,
    CommunicationTypeCode nvarchar(20) NOT NULL,
    TypeDescription nvarchar(100) NOT NULL,
    RawAddress nvarchar(100) NOT NULL,
    NormalizedPhone nvarchar(12) NULL,
    SourceCanSendSMS bit NOT NULL,
    TypeIsBlocked bit NOT NULL,
    ConfirmationRequired bit NOT NULL,
    IsConfirmed bit NOT NULL,
    IsBlocked bit NOT NULL,
    CanSendAdvert bit NOT NULL,
    DefaultRank int NOT NULL,
    IsPresent bit NOT NULL,
    SourceUpdatedAt datetime NOT NULL,
    SynchronizedAt datetime2(3) NOT NULL,
    CONSTRAINT PK_ERSoftSMS_Communication PRIMARY KEY (CompanyCode,CommunicationID),
    CONSTRAINT FK_ERSoftSMS_CommunicationCustomer FOREIGN KEY (CompanyCode,CurrAccTypeCode,CurrAccCode)
        REFERENCES app.Customer(CompanyCode,CurrAccTypeCode,CurrAccCode)
);
IF OBJECT_ID(N'app.CommunicationPermission',N'U') IS NULL
CREATE TABLE app.CommunicationPermission (
    CompanyCode numeric(4,0) NOT NULL,
    CommunicationID uniqueidentifier NOT NULL,
    CompanyBrandCode nvarchar(10) NOT NULL,
    CanSendAdvert bit NOT NULL,
    SMS bit NOT NULL,
    Call bit NOT NULL,
    Email bit NOT NULL,
    IsPresent bit NOT NULL,
    SourceUpdatedAt datetime NOT NULL,
    SynchronizedAt datetime2(3) NOT NULL,
    CONSTRAINT PK_ERSoftSMS_Permission PRIMARY KEY (CompanyCode,CommunicationID,CompanyBrandCode),
    CONSTRAINT FK_ERSoftSMS_PermissionCommunication FOREIGN KEY (CompanyCode,CommunicationID)
        REFERENCES app.CustomerCommunication(CompanyCode,CommunicationID)
);
IF OBJECT_ID(N'app.SynchronizationRun',N'U') IS NULL
CREATE TABLE app.SynchronizationRun (
    RunID bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_ERSoftSMS_SyncRun PRIMARY KEY,
    StartedAt datetime2(3) NOT NULL,
    CompletedAt datetime2(3) NULL,
    Status nvarchar(20) NOT NULL,
    OfficeCount int NULL,
    CustomerCount int NULL,
    CommunicationCount int NULL,
    PermissionCount int NULL,
    ErrorNumber int NULL,
    ErrorMessage nvarchar(4000) NULL,
    ExecutedBy sysname NOT NULL
);
GO
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'app.CustomerCommunication') AND name=N'IX_ERSoftSMS_CommunicationCustomer')
CREATE INDEX IX_ERSoftSMS_CommunicationCustomer ON app.CustomerCommunication(CompanyCode,CurrAccTypeCode,CurrAccCode)
    INCLUDE(NormalizedPhone,IsPresent,IsBlocked,SourceCanSendSMS,TypeIsBlocked,ConfirmationRequired,IsConfirmed,DefaultRank,SourceUpdatedAt,CanSendAdvert);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'app.Customer') AND name=N'IX_ERSoftSMS_CustomerOffice')
CREATE INDEX IX_ERSoftSMS_CustomerOffice ON app.Customer(CompanyCode,OfficeCode,CurrAccCode)
    INCLUDE(FullName,IsPresent,IsBlocked,BirthDate,CurrencyCode);
GO
IF OBJECT_ID(N'app.fn_NormalizeTurkishMobile',N'FN') IS NULL
EXEC(N'CREATE FUNCTION app.fn_NormalizeTurkishMobile(@value nvarchar(100)) RETURNS nvarchar(12) AS BEGIN RETURN NULL; END');
GO
ALTER FUNCTION app.fn_NormalizeTurkishMobile(@value nvarchar(100))
RETURNS nvarchar(12)
AS
BEGIN
    DECLARE @phone nvarchar(100)=LTRIM(RTRIM(@value));
    SET @phone=REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(
        @phone,N' ',N''),N'-',N''),N'(',N''),N')',N''),N'.',N''),NCHAR(160),N''),CHAR(9),N''),CHAR(13)+CHAR(10),N'');
    IF LEFT(@phone,1)=N'+' SET @phone=SUBSTRING(@phone,2,100);
    IF @phone IS NULL OR @phone=N'' OR @phone COLLATE Latin1_General_100_BIN2 LIKE N'%[^0-9]%' RETURN NULL;
    IF LEN(@phone)=14 AND LEFT(@phone,4)=N'0090' SET @phone=SUBSTRING(@phone,3,100);
    IF LEN(@phone)=11 AND LEFT(@phone,2)=N'05' SET @phone=N'90'+SUBSTRING(@phone,2,100);
    IF LEN(@phone)=10 AND LEFT(@phone,1)=N'5' SET @phone=N'90'+@phone;
    IF LEN(@phone)<>12 OR LEFT(@phone,3)<>N'905' RETURN NULL;
    RETURN CONVERT(nvarchar(12),@phone);
END;
GO
IF OBJECT_ID(N'app.usp_SyncFromEvDunyasi',N'P') IS NULL
EXEC(N'CREATE PROCEDURE app.usp_SyncFromEvDunyasi AS RETURN 0;');
GO
ALTER PROCEDURE app.usp_SyncFromEvDunyasi
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0 THROW 51000,N'Senkronizasyonu acik bir transaction disinda calistirin.',1;
    DECLARE @lock int,@run bigint,@now datetime2(3)=SYSUTCDATETIME();
    EXEC @lock=sys.sp_getapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0;
    IF @lock<0 THROW 51001,N'Baska bir ERSoftSMS senkronizasyonu halen calisiyor.',1;
    BEGIN TRY
        INSERT app.SynchronizationRun(StartedAt,Status,ExecutedBy) VALUES(@now,N'Running',ORIGINAL_LOGIN());
        SET @run=SCOPE_IDENTITY();

        -- Kaynakla ayni sirket/cari anahtarlari; Turkce aciklama, yoksa kod kullanilir.
        SELECT o.CompanyCode,o.OfficeCode COLLATE DATABASE_DEFAULT AS OfficeCode,
            COALESCE(d.Description,o.OfficeCode) COLLATE DATABASE_DEFAULT AS OfficeDescription,
            o.IsBlocked,o.LastUpdatedDate AS SourceUpdatedAt
        INTO #Offices
        FROM [EVDUNYASI].dbo.cdOffice o
        OUTER APPLY (SELECT MIN(NULLIF(x.OfficeDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdOfficeDesc x WHERE x.OfficeCode=o.OfficeCode AND x.LangCode=N'TR') d;
        CREATE UNIQUE CLUSTERED INDEX IX_StageOffice ON #Offices(CompanyCode,OfficeCode);

        SELECT c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,
            c.OfficeCode COLLATE DATABASE_DEFAULT AS OfficeCode,
            COALESCE(NULLIF(CASE WHEN c.IsIndividualAcc=1 THEN c.FullName ELSE d.Description END,N''),
                d.Description,NULLIF(c.FullName,N''),c.CurrAccCode) COLLATE DATABASE_DEFAULT AS FullName,
            b.BirthDate,c.CurrencyCode COLLATE DATABASE_DEFAULT AS CurrencyCode,c.IsBlocked,c.IsSendAdvertSMS,
            c.LastUpdatedDate AS SourceUpdatedAt
        INTO #Customers
        FROM [EVDUNYASI].dbo.cdCurrAcc c
        OUTER APPLY (SELECT MIN(NULLIF(x.CurrAccDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdCurrAccDesc x WHERE x.CurrAccTypeCode=c.CurrAccTypeCode
                AND x.CurrAccCode=c.CurrAccCode AND x.LangCode=N'TR') d
        OUTER APPLY (SELECT CASE WHEN COUNT(DISTINCT x.BirthDate)=1 THEN MIN(x.BirthDate) END AS BirthDate
            FROM [EVDUNYASI].dbo.prCurrAccPersonalInfo x WHERE x.CurrAccTypeCode=c.CurrAccTypeCode
                AND x.CurrAccCode=c.CurrAccCode AND (x.ContactID IS NULL OR x.ContactID='00000000-0000-0000-0000-000000000000')
                AND x.BirthDate>CONVERT(date,'19000101',112) AND x.BirthDate<=CONVERT(date,GETDATE())) b
        WHERE c.CurrAccTypeCode=4;
        CREATE UNIQUE CLUSTERED INDEX IX_StageCustomer ON #Customers(CompanyCode,CurrAccTypeCode,CurrAccCode);

        -- Yalniz carinin kendi iletisimleri: kisi/kefil/alt cari telefonlari musteriye karistirilmaz.
        -- Tip numarasi yerine kaynagin CanSendSMS/IsBlocked/ConfirmationRequired alanlari korunur.
        SELECT c.CompanyCode,p.CommunicationID,c.CurrAccTypeCode,c.CurrAccCode,
            p.CommunicationTypeCode COLLATE DATABASE_DEFAULT AS CommunicationTypeCode,
            COALESCE(d.Description,p.CommunicationTypeCode) COLLATE DATABASE_DEFAULT AS TypeDescription,
            p.CommAddress COLLATE DATABASE_DEFAULT AS RawAddress,app.fn_NormalizeTurkishMobile(p.CommAddress) AS NormalizedPhone,
            CONVERT(bit,COALESCE(t.CanSendSMS,0)) AS SourceCanSendSMS,
            CONVERT(bit,COALESCE(t.IsBlocked,1)) AS TypeIsBlocked,
            CONVERT(bit,COALESCE(t.CommunicationConfirmationRequired,1)) AS ConfirmationRequired,
            p.IsConfirmed,p.IsBlocked,p.CanSendAdvert,
            CASE WHEN EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z
                WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                  AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                  AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                  AND (z.CommunicationID=p.CommunicationID OR z.PersonalMobileID=p.CommunicationID)) THEN 1
                WHEN EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z
                WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                  AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                  AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                  AND z.BusinessMobileID=p.CommunicationID) THEN 2 ELSE 3 END AS DefaultRank,
            p.LastUpdatedDate AS SourceUpdatedAt
        INTO #Communications
        FROM [EVDUNYASI].dbo.prCurrAccCommunication p
        JOIN #Customers c ON c.CurrAccTypeCode=p.CurrAccTypeCode AND c.CurrAccCode=p.CurrAccCode COLLATE DATABASE_DEFAULT
        LEFT JOIN [EVDUNYASI].dbo.cdCommunicationType t ON t.CommunicationTypeCode=p.CommunicationTypeCode
        OUTER APPLY (SELECT MIN(NULLIF(x.CommunicationTypeDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdCommunicationTypeDesc x WHERE x.CommunicationTypeCode=p.CommunicationTypeCode AND x.LangCode=N'TR') d
        WHERE (p.ContactID IS NULL OR p.ContactID='00000000-0000-0000-0000-000000000000'
            OR EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                AND (z.CommunicationID=p.CommunicationID OR z.PersonalMobileID=p.CommunicationID OR z.BusinessMobileID=p.CommunicationID)))
          AND (p.SubCurrAccID IS NULL OR p.SubCurrAccID='00000000-0000-0000-0000-000000000000');
        CREATE UNIQUE CLUSTERED INDEX IX_StageCommunication ON #Communications(CompanyCode,CommunicationID);

        -- Markaya ve kanala ait ham izin bayraklari saklanir; SMS bayragina yeni bir anlam atanmaz.
        SELECT c.CompanyCode,p.CommunicationID,p.CompanyBrandCode COLLATE DATABASE_DEFAULT AS CompanyBrandCode,
            CONVERT(bit,MIN(CONVERT(int,p.CanSendAdvert))) AS CanSendAdvert,
            CONVERT(bit,MIN(CONVERT(int,p.SMS))) AS SMS,CONVERT(bit,MIN(CONVERT(int,p.Call))) AS Call,
            CONVERT(bit,MIN(CONVERT(int,p.Email))) AS Email,MAX(p.LastUpdatedDate) AS SourceUpdatedAt
        INTO #Permissions
        FROM [EVDUNYASI].dbo.prCurrAccOptInOptOutStatus p
        JOIN #Communications c ON c.CommunicationID=p.CommunicationID
        GROUP BY c.CompanyCode,p.CommunicationID,p.CompanyBrandCode COLLATE DATABASE_DEFAULT;
        CREATE UNIQUE CLUSTERED INDEX IX_StagePermission ON #Permissions(CompanyCode,CommunicationID,CompanyBrandCode);

        -- Hedef tablolarin tamami tek transaction ile gorunur olur; silinenler pasif isaretlenir.
        BEGIN TRANSACTION;
        UPDATE t SET OfficeDescription=s.OfficeDescription,IsBlocked=s.IsBlocked,IsPresent=1,
            SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.Office t JOIN #Offices s ON s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode;
        INSERT app.Office(CompanyCode,OfficeCode,OfficeDescription,IsBlocked,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.OfficeCode,s.OfficeDescription,s.IsBlocked,1,s.SourceUpdatedAt,@now
        FROM #Offices s WHERE NOT EXISTS(SELECT 1 FROM app.Office t WHERE t.CompanyCode=s.CompanyCode AND t.OfficeCode=s.OfficeCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.Office t
        WHERE t.IsPresent=1 AND NOT EXISTS(SELECT 1 FROM #Offices s WHERE s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode);

        UPDATE t SET OfficeCode=s.OfficeCode,FullName=s.FullName,BirthDate=s.BirthDate,CurrencyCode=s.CurrencyCode,
            IsBlocked=s.IsBlocked,IsSendAdvertSMS=s.IsSendAdvertSMS,IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.Customer t JOIN #Customers s ON s.CompanyCode=t.CompanyCode AND s.CurrAccTypeCode=t.CurrAccTypeCode AND s.CurrAccCode=t.CurrAccCode;
        INSERT app.Customer(CompanyCode,CurrAccTypeCode,CurrAccCode,OfficeCode,FullName,BirthDate,CurrencyCode,IsBlocked,IsSendAdvertSMS,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CurrAccTypeCode,s.CurrAccCode,s.OfficeCode,s.FullName,s.BirthDate,s.CurrencyCode,
            s.IsBlocked,s.IsSendAdvertSMS,1,s.SourceUpdatedAt,@now FROM #Customers s WHERE NOT EXISTS(SELECT 1 FROM app.Customer t
            WHERE t.CompanyCode=s.CompanyCode AND t.CurrAccTypeCode=s.CurrAccTypeCode AND t.CurrAccCode=s.CurrAccCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.Customer t WHERE t.IsPresent=1 AND NOT EXISTS(SELECT 1 FROM #Customers s
            WHERE s.CompanyCode=t.CompanyCode AND s.CurrAccTypeCode=t.CurrAccTypeCode AND s.CurrAccCode=t.CurrAccCode);

        UPDATE t SET CurrAccTypeCode=s.CurrAccTypeCode,CurrAccCode=s.CurrAccCode,CommunicationTypeCode=s.CommunicationTypeCode,
            TypeDescription=s.TypeDescription,RawAddress=s.RawAddress,NormalizedPhone=s.NormalizedPhone,
            SourceCanSendSMS=s.SourceCanSendSMS,TypeIsBlocked=s.TypeIsBlocked,ConfirmationRequired=s.ConfirmationRequired,
            IsConfirmed=s.IsConfirmed,IsBlocked=s.IsBlocked,CanSendAdvert=s.CanSendAdvert,DefaultRank=s.DefaultRank,
            IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.CustomerCommunication t JOIN #Communications s ON s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID;
        INSERT app.CustomerCommunication(CompanyCode,CommunicationID,CurrAccTypeCode,CurrAccCode,CommunicationTypeCode,TypeDescription,RawAddress,NormalizedPhone,SourceCanSendSMS,TypeIsBlocked,ConfirmationRequired,IsConfirmed,IsBlocked,CanSendAdvert,DefaultRank,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CommunicationID,s.CurrAccTypeCode,s.CurrAccCode,s.CommunicationTypeCode,
            s.TypeDescription,s.RawAddress,s.NormalizedPhone,s.SourceCanSendSMS,s.TypeIsBlocked,s.ConfirmationRequired,
            s.IsConfirmed,s.IsBlocked,s.CanSendAdvert,s.DefaultRank,1,s.SourceUpdatedAt,@now
        FROM #Communications s WHERE NOT EXISTS(SELECT 1 FROM app.CustomerCommunication t
            WHERE t.CompanyCode=s.CompanyCode AND t.CommunicationID=s.CommunicationID);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.CustomerCommunication t WHERE t.IsPresent=1
            AND NOT EXISTS(SELECT 1 FROM #Communications s WHERE s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID);

        UPDATE t SET CanSendAdvert=s.CanSendAdvert,SMS=s.SMS,Call=s.Call,Email=s.Email,
            IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.CommunicationPermission t JOIN #Permissions s ON s.CompanyCode=t.CompanyCode
            AND s.CommunicationID=t.CommunicationID AND s.CompanyBrandCode=t.CompanyBrandCode;
        INSERT app.CommunicationPermission(CompanyCode,CommunicationID,CompanyBrandCode,CanSendAdvert,SMS,Call,Email,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CommunicationID,s.CompanyBrandCode,s.CanSendAdvert,
            s.SMS,s.Call,s.Email,1,s.SourceUpdatedAt,@now FROM #Permissions s WHERE NOT EXISTS(SELECT 1 FROM app.CommunicationPermission t
                WHERE t.CompanyCode=s.CompanyCode AND t.CommunicationID=s.CommunicationID AND t.CompanyBrandCode=s.CompanyBrandCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.CommunicationPermission t WHERE t.IsPresent=1
            AND NOT EXISTS(SELECT 1 FROM #Permissions s WHERE s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID
                AND s.CompanyBrandCode=t.CompanyBrandCode);

        UPDATE app.SynchronizationRun SET Status=N'Succeeded',CompletedAt=SYSUTCDATETIME(),
            OfficeCount=(SELECT COUNT(*) FROM #Offices),CustomerCount=(SELECT COUNT(*) FROM #Customers),
            CommunicationCount=(SELECT COUNT(*) FROM #Communications),PermissionCount=(SELECT COUNT(*) FROM #Permissions)
        WHERE RunID=@run;
        COMMIT TRANSACTION;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockOwner=N'Session';
        SELECT * FROM app.SynchronizationRun WHERE RunID=@run;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        UPDATE app.SynchronizationRun SET Status=N'Failed',CompletedAt=SYSUTCDATETIME(),ErrorNumber=ERROR_NUMBER(),ErrorMessage=ERROR_MESSAGE()
        WHERE RunID=@run;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockOwner=N'Session';
        THROW;
    END CATCH;
END;
GO
IF OBJECT_ID(N'app.vSmsRecipients',N'V') IS NULL EXEC(N'CREATE VIEW app.vSmsRecipients AS SELECT 1 AS Placeholder');
GO
ALTER VIEW app.vSmsRecipients AS
WITH Ranked AS (
    SELECT c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode,c.OfficeCode,c.FullName,c.BirthDate,
        c.IsSendAdvertSMS,p.CommunicationID,p.NormalizedPhone,p.CanSendAdvert,p.SourceUpdatedAt,p.SynchronizedAt,
        ROW_NUMBER() OVER (PARTITION BY c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode,p.NormalizedPhone
            ORDER BY p.DefaultRank,p.SourceUpdatedAt DESC,p.CommunicationID) AS DuplicateRank
    FROM app.Customer c JOIN app.CustomerCommunication p ON p.CompanyCode=c.CompanyCode
        AND p.CurrAccTypeCode=c.CurrAccTypeCode AND p.CurrAccCode=c.CurrAccCode
    WHERE c.IsPresent=1 AND c.IsBlocked=0 AND p.IsPresent=1 AND p.IsBlocked=0 AND p.TypeIsBlocked=0
        AND p.SourceCanSendSMS=1 AND p.NormalizedPhone IS NOT NULL
        AND (p.ConfirmationRequired=0 OR p.IsConfirmed=1)
        AND EXISTS(SELECT 1 FROM app.SynchronizationRun r WHERE r.Status=N'Succeeded'
            AND r.CompletedAt>=DATEADD(minute,-5,SYSUTCDATETIME())
            AND r.RunID=(SELECT MAX(RunID) FROM app.SynchronizationRun WHERE Status IN(N'Succeeded',N'Failed')))
)
SELECT CompanyCode,CurrAccTypeCode,CurrAccCode,OfficeCode,FullName,BirthDate,IsSendAdvertSMS,
    CommunicationID,NormalizedPhone,CanSendAdvert,SourceUpdatedAt,SynchronizedAt
FROM Ranked WHERE DuplicateRank=1;
GO
-- Canli finans gorunumleri: kopya yenilemesini beklemeden en guncel kaynak okunur.
IF OBJECT_ID(N'dbo.trDebitHeader',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trDebitHeader AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trDebitHeader AS SELECT DebitHeaderID,CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,DebitNumber,DocumentNumber,DocumentDate,DocumentTime,Description,DocCurrencyCode,LocalCurrencyCode,IsCompleted,CreatedDate,LastUpdatedDate FROM [EVDUNYASI].dbo.trDebitHeader;
GO
IF OBJECT_ID(N'dbo.trDebitLine',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trDebitLine AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trDebitLine AS SELECT DebitLineID,DebitHeaderID,SortOrder,DueDate,LineDescription,DocCurrencyCode,CreatedDate,LastUpdatedDate FROM [EVDUNYASI].dbo.trDebitLine;
GO
IF OBJECT_ID(N'dbo.trDebitLineCurrency',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trDebitLineCurrency AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trDebitLineCurrency AS SELECT DebitLineID,CurrencyCode,Debit,Credit FROM [EVDUNYASI].dbo.trDebitLineCurrency;
GO
IF OBJECT_ID(N'dbo.trPaymentHeader',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trPaymentHeader AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trPaymentHeader AS SELECT PaymentHeaderID,CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,PaymentNumber,DocumentNumber,DocumentDate,DocumentTime,Description,DocCurrencyCode,LocalCurrencyCode,IsCompleted,CreatedDate,LastUpdatedDate FROM [EVDUNYASI].dbo.trPaymentHeader;
GO
IF OBJECT_ID(N'dbo.trPaymentLine',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trPaymentLine AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trPaymentLine AS SELECT PaymentLineID,PaymentHeaderID,SortOrder,PaymentTypeCode,DebitLineID,ReverseDebitLineID,CreatedDate,LastUpdatedDate FROM [EVDUNYASI].dbo.trPaymentLine;
GO
IF OBJECT_ID(N'dbo.trPaymentLineCurrency',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trPaymentLineCurrency AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trPaymentLineCurrency AS SELECT PaymentLineID,CurrencyCode,Payment FROM [EVDUNYASI].dbo.trPaymentLineCurrency;
GO
IF OBJECT_ID(N'dbo.tpPaymentReturn',N'V') IS NULL EXEC(N'CREATE VIEW dbo.tpPaymentReturn AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.tpPaymentReturn AS SELECT PaymentHeaderID,ReturnPaymentHeaderID FROM [EVDUNYASI].dbo.tpPaymentReturn;
GO
IF OBJECT_ID(N'dbo.trCurrAccBook',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trCurrAccBook AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trCurrAccBook AS SELECT CurrAccBookID,CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,DocumentDate,DocumentTime,DocumentNumber,ApplicationCode,ApplicationID,LineDescription,Description,DocCurrencyCode,LocalCurrencyCode,CreatedDate,LastUpdatedDate FROM [EVDUNYASI].dbo.trCurrAccBook;
GO
IF OBJECT_ID(N'dbo.trCurrAccBookCurrency',N'V') IS NULL EXEC(N'CREATE VIEW dbo.trCurrAccBookCurrency AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.trCurrAccBookCurrency AS SELECT CurrAccBookID,CurrencyCode,Debit,Credit FROM [EVDUNYASI].dbo.trCurrAccBookCurrency;
GO
IF OBJECT_ID(N'dbo.bsPaymentTypeDesc',N'V') IS NULL EXEC(N'CREATE VIEW dbo.bsPaymentTypeDesc AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.bsPaymentTypeDesc AS SELECT PaymentTypeCode,LangCode,PaymentTypeDescription FROM [EVDUNYASI].dbo.bsPaymentTypeDesc;
GO
IF OBJECT_ID(N'dbo.prCurrAccPersonalInfo',N'V') IS NULL EXEC(N'CREATE VIEW dbo.prCurrAccPersonalInfo AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.prCurrAccPersonalInfo AS SELECT PersonalInfoID,CurrAccTypeCode,CurrAccCode,ContactID,BirthDate FROM [EVDUNYASI].dbo.prCurrAccPersonalInfo;
GO
IF OBJECT_ID(N'dbo.vOverdueInstallments',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vOverdueInstallments AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.vOverdueInstallments AS
WITH         DebitAmounts AS (
            SELECT c.DebitLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows,
                   MIN(c.Debit) AS Debit, MIN(c.Credit) AS Credit
            FROM dbo.trDebitLineCurrency c
            JOIN dbo.trDebitLine l ON l.DebitLineID=c.DebitLineID
            JOIN dbo.trDebitHeader h ON h.DebitHeaderID=l.DebitHeaderID
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
            GROUP BY c.DebitLineID,c.CurrencyCode
        ), DebitItems AS (
            SELECT l.DebitLineID, h.CurrAccCode, h.CompanyCode, h.OfficeCode, h.DebitNumber,
                   h.DocumentNumber, h.DocumentDate, h.DocumentTime, h.Description, l.LineDescription,
                   l.DueDate, COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode) AS CurrencyCode,
                   CASE WHEN c.AmountRows=1 THEN CONVERT(decimal(28,4),c.Debit-c.Credit) END AS OriginalAmount
            FROM dbo.trDebitHeader h
            JOIN dbo.trDebitLine l ON l.DebitHeaderID=h.DebitHeaderID
            LEFT JOIN DebitAmounts c ON c.DebitLineID=l.DebitLineID
              AND c.CurrencyCode=COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode)
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
        ), PaymentAmounts AS (
            SELECT c.PaymentLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows, MIN(c.Payment) AS Payment
            FROM dbo.trPaymentLineCurrency c
            JOIN dbo.trPaymentLine p ON p.PaymentLineID=c.PaymentLineID
            JOIN DebitItems d ON d.DebitLineID=p.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            GROUP BY c.PaymentLineID,c.CurrencyCode
        ), InstallmentPaymentLines AS (
            SELECT d.DebitLineID, c.Payment,
                   CASE WHEN c.AmountRows IS NULL OR c.AmountRows<>1 OR c.Payment IS NULL OR c.Payment<0
                     OR (p.ReverseDebitLineID IS NOT NULL AND p.ReverseDebitLineID<>'00000000-0000-0000-0000-000000000000')
                     OR EXISTS (SELECT 1 FROM dbo.tpPaymentReturn r
                         WHERE r.PaymentHeaderID=h.PaymentHeaderID OR r.ReturnPaymentHeaderID=h.PaymentHeaderID)
                     THEN 1 ELSE 0 END AS NeedsReview
            FROM DebitItems d
            JOIN dbo.trPaymentLine p ON p.DebitLineID=d.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            LEFT JOIN PaymentAmounts c ON c.PaymentLineID=p.PaymentLineID AND c.CurrencyCode=d.CurrencyCode
        ), InstallmentPayments AS (
            SELECT DebitLineID,CONVERT(decimal(28,4),SUM(CONVERT(decimal(28,4),Payment))) AS PaidAmount,MAX(NeedsReview) AS NeedsReview
            FROM InstallmentPaymentLines GROUP BY DebitLineID
        ), InstallmentBalances AS (
            SELECT d.*, CASE WHEN COALESCE(p.NeedsReview,0)=0 THEN COALESCE(p.PaidAmount,0) END AS PaidAmount,
                   CASE WHEN d.OriginalAmount IS NULL OR COALESCE(p.NeedsReview,0)>0 OR d.CurrencyCode IS NULL OR d.CurrencyCode=N'' THEN NULL
                        WHEN d.OriginalAmount-COALESCE(p.PaidAmount,0)>0 THEN d.OriginalAmount-COALESCE(p.PaidAmount,0)
                        ELSE CONVERT(decimal(28,4),0) END AS RemainingAmount
            FROM DebitItems d LEFT JOIN InstallmentPayments p ON p.DebitLineID=d.DebitLineID
        ), OverdueInstallments AS (
            SELECT *, DATEDIFF(day,DueDate,CONVERT(date,GETDATE())) AS DaysOverdue
            FROM InstallmentBalances WHERE DueDate<CONVERT(date,GETDATE())
              AND (RemainingAmount>0 OR RemainingAmount IS NULL)
        ), OverdueSummary AS (
            SELECT CurrAccCode, MIN(DueDate) AS OldestDueDate, COUNT(*) AS InstallmentCount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 AND COUNT(RemainingAmount)=COUNT(*)
                        THEN SUM(RemainingAmount) END AS OverdueAmount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 THEN MIN(CurrencyCode) END AS CurrencyCode
            FROM OverdueInstallments GROUP BY CurrAccCode
        )
SELECT DebitLineID,CompanyCode,CurrAccCode,OfficeCode,DebitNumber,DocumentNumber,DueDate,DaysOverdue,CurrencyCode,OriginalAmount,PaidAmount,RemainingAmount FROM OverdueInstallments;
GO
IF OBJECT_ID(N'dbo.vOverdueCustomerSummary',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vOverdueCustomerSummary AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.vOverdueCustomerSummary AS
WITH         DebitAmounts AS (
            SELECT c.DebitLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows,
                   MIN(c.Debit) AS Debit, MIN(c.Credit) AS Credit
            FROM dbo.trDebitLineCurrency c
            JOIN dbo.trDebitLine l ON l.DebitLineID=c.DebitLineID
            JOIN dbo.trDebitHeader h ON h.DebitHeaderID=l.DebitHeaderID
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
            GROUP BY c.DebitLineID,c.CurrencyCode
        ), DebitItems AS (
            SELECT l.DebitLineID, h.CurrAccCode, h.CompanyCode, h.OfficeCode, h.DebitNumber,
                   h.DocumentNumber, h.DocumentDate, h.DocumentTime, h.Description, l.LineDescription,
                   l.DueDate, COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode) AS CurrencyCode,
                   CASE WHEN c.AmountRows=1 THEN CONVERT(decimal(28,4),c.Debit-c.Credit) END AS OriginalAmount
            FROM dbo.trDebitHeader h
            JOIN dbo.trDebitLine l ON l.DebitHeaderID=h.DebitHeaderID
            LEFT JOIN DebitAmounts c ON c.DebitLineID=l.DebitLineID
              AND c.CurrencyCode=COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode)
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
        ), PaymentAmounts AS (
            SELECT c.PaymentLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows, MIN(c.Payment) AS Payment
            FROM dbo.trPaymentLineCurrency c
            JOIN dbo.trPaymentLine p ON p.PaymentLineID=c.PaymentLineID
            JOIN DebitItems d ON d.DebitLineID=p.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            GROUP BY c.PaymentLineID,c.CurrencyCode
        ), InstallmentPaymentLines AS (
            SELECT d.DebitLineID, c.Payment,
                   CASE WHEN c.AmountRows IS NULL OR c.AmountRows<>1 OR c.Payment IS NULL OR c.Payment<0
                     OR (p.ReverseDebitLineID IS NOT NULL AND p.ReverseDebitLineID<>'00000000-0000-0000-0000-000000000000')
                     OR EXISTS (SELECT 1 FROM dbo.tpPaymentReturn r
                         WHERE r.PaymentHeaderID=h.PaymentHeaderID OR r.ReturnPaymentHeaderID=h.PaymentHeaderID)
                     THEN 1 ELSE 0 END AS NeedsReview
            FROM DebitItems d
            JOIN dbo.trPaymentLine p ON p.DebitLineID=d.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            LEFT JOIN PaymentAmounts c ON c.PaymentLineID=p.PaymentLineID AND c.CurrencyCode=d.CurrencyCode
        ), InstallmentPayments AS (
            SELECT DebitLineID,CONVERT(decimal(28,4),SUM(CONVERT(decimal(28,4),Payment))) AS PaidAmount,MAX(NeedsReview) AS NeedsReview
            FROM InstallmentPaymentLines GROUP BY DebitLineID
        ), InstallmentBalances AS (
            SELECT d.*, CASE WHEN COALESCE(p.NeedsReview,0)=0 THEN COALESCE(p.PaidAmount,0) END AS PaidAmount,
                   CASE WHEN d.OriginalAmount IS NULL OR COALESCE(p.NeedsReview,0)>0 OR d.CurrencyCode IS NULL OR d.CurrencyCode=N'' THEN NULL
                        WHEN d.OriginalAmount-COALESCE(p.PaidAmount,0)>0 THEN d.OriginalAmount-COALESCE(p.PaidAmount,0)
                        ELSE CONVERT(decimal(28,4),0) END AS RemainingAmount
            FROM DebitItems d LEFT JOIN InstallmentPayments p ON p.DebitLineID=d.DebitLineID
        ), OverdueInstallments AS (
            SELECT *, DATEDIFF(day,DueDate,CONVERT(date,GETDATE())) AS DaysOverdue
            FROM InstallmentBalances WHERE DueDate<CONVERT(date,GETDATE())
              AND (RemainingAmount>0 OR RemainingAmount IS NULL)
        ), OverdueSummary AS (
            SELECT CurrAccCode, MIN(DueDate) AS OldestDueDate, COUNT(*) AS InstallmentCount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 AND COUNT(RemainingAmount)=COUNT(*)
                        THEN SUM(RemainingAmount) END AS OverdueAmount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 THEN MIN(CurrencyCode) END AS CurrencyCode
            FROM OverdueInstallments GROUP BY CurrAccCode
        )
SELECT CompanyCode,CurrAccCode,OfficeCode,MIN(DueDate) AS OldestDueDate,COUNT(*) AS InstallmentCount,
    CASE WHEN COUNT(DISTINCT CurrencyCode)=1 AND COUNT(RemainingAmount)=COUNT(*) THEN SUM(RemainingAmount) END AS OverdueAmount,
    CASE WHEN COUNT(DISTINCT CurrencyCode)=1 THEN MIN(CurrencyCode) END AS CurrencyCode
FROM OverdueInstallments GROUP BY CompanyCode,CurrAccCode,OfficeCode;
GO
-- Ilk aktarim. Yeniden calistirmak mevcut kayitlari cogaltmaz.
EXEC app.usp_SyncFromEvDunyasi;
GO
SELECT N'Aktif ofis' AS Bilgi,COUNT(*) AS Adet FROM app.Office WHERE IsPresent=1
UNION ALL SELECT N'Aktif musteri',COUNT(*) FROM app.Customer WHERE IsPresent=1
UNION ALL SELECT N'Aktif iletisim',COUNT(*) FROM app.CustomerCommunication WHERE IsPresent=1
UNION ALL SELECT N'SMS icin uygun tekil musteri/telefon',COUNT(*) FROM app.vSmsRecipients;
SELECT TOP (10) * FROM app.SynchronizationRun ORDER BY RunID DESC;
GO
SET NOEXEC OFF;
'@
$scheduleSql = @'
-- ERSoftSMS-Kurulum.sql basariyla tamamlandiktan sonra calistirin.
-- SQL Server Agent ile musteri/ofis/iletisim aktarimini dakikada bir calistirir.
-- Finansal veriler canli gorunumlerdir; bu gorevi beklemeden guncellenir.
-- SQL Server Express'te SQL Server Agent yoktur; bu dosyayi kullanmayin.
-- Bu gorev SMS gondermez. Programa ERSoftSMS veri kaynagi ayrica baglanmalidir.
USE [msdb];
GO
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID(N'ERSoftSMS.app.usp_SyncFromEvDunyasi',N'P') IS NULL
    THROW 51010,N'Once ERSoftSMS-Kurulum.sql dosyasini hatasiz tamamlayin.',1;
IF CONVERT(nvarchar(100),SERVERPROPERTY('Edition')) LIKE N'%Express%'
    THROW 51011,N'Express surumunde SQL Server Agent yok. Uygulama veya Windows Gorev Zamanlayici gerekir.',1;

DECLARE @job uniqueidentifier,@schedule int,@step int;
BEGIN TRY
    BEGIN TRANSACTION;
    SELECT @job=job_id FROM dbo.sysjobs WHERE name=N'ERSoftSMS - EVDUNYASI Senkronizasyon';
    IF @job IS NULL
    BEGIN
        EXEC dbo.sp_add_job @job_name=N'ERSoftSMS - EVDUNYASI Senkronizasyon',@enabled=1,
            @description=N'ERSoftSMS musteri/ofis/iletisim aktarimi. Kaynak EVDUNYASI salt okunur; SMS gondermez.',
            @job_id=@job OUTPUT;
        EXEC dbo.sp_add_jobserver @job_id=@job,@server_name=N'(LOCAL)';
    END;

    SELECT @step=step_id FROM dbo.sysjobsteps WHERE job_id=@job AND step_name=N'ERSoftSMS aktarim';
    IF @step IS NULL
        EXEC dbo.sp_add_jobstep @job_id=@job,@step_name=N'ERSoftSMS aktarim',@subsystem=N'TSQL',
            @database_name=N'ERSoftSMS',@command=N'EXEC app.usp_SyncFromEvDunyasi;',
            @on_success_action=1,@on_fail_action=2,@retry_attempts=0;
    ELSE
        EXEC dbo.sp_update_jobstep @job_id=@job,@step_id=@step,@subsystem=N'TSQL',
            @database_name=N'ERSoftSMS',@command=N'EXEC app.usp_SyncFromEvDunyasi;',
            @on_success_action=1,@on_fail_action=2,@retry_attempts=0;
    SELECT @step=step_id FROM dbo.sysjobsteps WHERE job_id=@job AND step_name=N'ERSoftSMS aktarim';
    EXEC dbo.sp_update_job @job_id=@job,@enabled=1,@start_step_id=@step;

    -- Yalniz bu goreve ait zamanlama guncellenir; baska gorevlerin zamanlamasi degismez.
    SELECT @schedule=s.schedule_id FROM dbo.sysschedules s JOIN dbo.sysjobschedules j ON j.schedule_id=s.schedule_id
        WHERE j.job_id=@job AND s.name=N'ERSoftSMS her dakika';
    IF @schedule IS NULL
    BEGIN
        EXEC dbo.sp_add_schedule @schedule_name=N'ERSoftSMS her dakika',@enabled=1,@freq_type=4,@freq_interval=1,
            @freq_subday_type=4,@freq_subday_interval=1,@active_start_time=000000,@active_end_time=235959,
            @schedule_id=@schedule OUTPUT;
        EXEC dbo.sp_attach_schedule @job_id=@job,@schedule_id=@schedule;
    END
    ELSE
    BEGIN
        IF EXISTS(SELECT 1 FROM dbo.sysjobschedules WHERE schedule_id=@schedule AND job_id<>@job)
            THROW 51012,N'ERSoftSMS zamanlamasi baska gorevle paylasilmis; otomatik degistirilmedi.',1;
        EXEC dbo.sp_update_schedule @schedule_id=@schedule,@enabled=1,@freq_type=4,@freq_interval=1,
            @freq_subday_type=4,@freq_subday_interval=1,@active_start_time=000000,@active_end_time=235959;
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;

SELECT name,enabled FROM dbo.sysjobs WHERE job_id=@job;
-- Hizmet baslatilmaz: SQL Server Agent'in calisiyor oldugunu kontrol edin.
BEGIN TRY
    SELECT servicename,status_desc,startup_type_desc FROM sys.dm_server_services WHERE servicename LIKE N'SQL Server Agent%';
END TRY
BEGIN CATCH
    PRINT N'Hizmet durumunu okumaya yetki yok. SQL Server Configuration Manager uzerinden SQL Server Agent durumunu kontrol edin.';
END CATCH;
'@

$fastSql = @'
-- Uygulama tarafindan ERSoftSMS icinde uygulanir. Kaynak EVDUNYASI'na yazmaz.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF COL_LENGTH(N'app.Customer',N'IsLegalFollowUp') IS NULL ALTER TABLE app.Customer ADD IsLegalFollowUp bit NOT NULL CONSTRAINT DF_CustomerLegal DEFAULT(0);
IF COL_LENGTH(N'app.Customer',N'IsExecution') IS NULL ALTER TABLE app.Customer ADD IsExecution bit NOT NULL CONSTRAINT DF_CustomerExecution DEFAULT(0);
IF COL_LENGTH(N'app.Customer',N'CaseInfoVerified') IS NULL ALTER TABLE app.Customer ADD CaseInfoVerified bit NOT NULL CONSTRAINT DF_CustomerCaseVerified DEFAULT(0);
IF COL_LENGTH(N'app.Customer',N'CollectionStatusCode') IS NULL ALTER TABLE app.Customer ADD CollectionStatusCode int NOT NULL CONSTRAINT DF_CustomerCollectionStatus DEFAULT(0);
IF OBJECT_ID(N'app.CustomerFinance',N'U') IS NULL
CREATE TABLE app.CustomerFinance(
    CurrAccCode nvarchar(30) NOT NULL CONSTRAINT PK_CustomerFinance PRIMARY KEY,
    Debt decimal(28,4) NULL,
    BalanceVerified bit NOT NULL,
    LastPaymentDate datetime NULL,
    OldestDueDate date NULL,
    OverdueAmount decimal(28,4) NULL,
    OverdueCurrency nvarchar(10) NULL,
    InstallmentCount int NOT NULL,
    RefreshedAtUtc datetime2(3) NOT NULL
);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'app.CustomerFinance') AND name=N'IX_CustomerFinance_Due')
CREATE INDEX IX_CustomerFinance_Due ON app.CustomerFinance(OldestDueDate,CurrAccCode) INCLUDE(OverdueAmount,OverdueCurrency,InstallmentCount);
IF COL_LENGTH(N'app.CustomerFinance',N'RemainingInstallment') IS NULL ALTER TABLE app.CustomerFinance ADD RemainingInstallment decimal(28,4) NULL;
IF COL_LENGTH(N'app.CustomerFinance',N'Advance') IS NULL ALTER TABLE app.CustomerFinance ADD Advance decimal(28,4) NULL;
IF OBJECT_ID(N'app.OfficeFinance',N'U') IS NULL
CREATE TABLE app.OfficeFinance(CompanyCode numeric(4,0) NOT NULL,OfficeCode nvarchar(50) NOT NULL,
    RemainingInstallment decimal(28,4) NOT NULL,Advance decimal(28,4) NULL,RefreshedAtUtc datetime2(3) NOT NULL,
    CONSTRAINT PK_OfficeFinance PRIMARY KEY(CompanyCode,OfficeCode));
IF OBJECT_ID(N'app.FinanceRefreshRun',N'U') IS NULL
CREATE TABLE app.FinanceRefreshRun(
    RunID bigint IDENTITY PRIMARY KEY,StartedAtUtc datetime2(3) NOT NULL,FinishedAtUtc datetime2(3) NULL,
    Status nvarchar(20) NOT NULL,CustomerCount int NULL,ErrorMessage nvarchar(4000) NULL
);
IF OBJECT_ID(N'app.PaymentNotification',N'U') IS NULL
CREATE TABLE app.PaymentNotification(
    SourceScope char(64) NOT NULL,PaymentHeaderID uniqueidentifier NOT NULL,
    Status nvarchar(20) NOT NULL CONSTRAINT DF_PaymentNotificationStatus DEFAULT(N'Pending'),
    CreatedAtUtc datetime2(3) NOT NULL CONSTRAINT DF_PaymentNotificationCreated DEFAULT(SYSUTCDATETIME()),
    NextAttemptUtc datetime2(3) NOT NULL CONSTRAINT DF_PaymentNotificationNext DEFAULT(SYSUTCDATETIME()),
    LeaseToken uniqueidentifier NULL,LeaseUntilUtc datetime2(3) NULL,AttemptCount int NOT NULL CONSTRAINT DF_PaymentNotificationAttempt DEFAULT(0),
    CompletedAtUtc datetime2(3) NULL,Detail nvarchar(1000) NULL,
    CONSTRAINT PK_PaymentNotification PRIMARY KEY(SourceScope,PaymentHeaderID)
);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'app.PaymentNotification') AND name=N'IX_PaymentNotification_Ready')
CREATE INDEX IX_PaymentNotification_Ready ON app.PaymentNotification(SourceScope,Status,NextAttemptUtc) INCLUDE(LeaseUntilUtc,PaymentHeaderID);
GO
IF COL_LENGTH(N'app.PaymentNotification',N'EligibilityVersion') IS NULL
    ALTER TABLE app.PaymentNotification ADD EligibilityVersion int NOT NULL CONSTRAINT DF_PaymentEligibilityVersion DEFAULT(1);
GO
-- Only previously excluded receipts are reconsidered; sent/failed/uncertain requests are preserved.
UPDATE app.PaymentNotification SET Status=N'Pending',NextAttemptUtc=SYSUTCDATETIME(),CompletedAtUtc=NULL,
    Detail=N'Tahsilat türleri güncellendi; fiş yeniden değerlendirilecek.'
WHERE Status=N'Ignored' AND EligibilityVersion<2;
UPDATE app.PaymentNotification SET EligibilityVersion=2 WHERE EligibilityVersion<2;
GO
-- This legacy fallback is not a reliable rejection: never resend it automatically.
UPDATE app.PaymentNotification SET Status=N'Unknown',Detail=LEFT(N'Gönderim sonucu teyit edilemedi; telefona ulaştığı bilinen kayıt teslimat raporundan onaylanabilir. '+Detail,1000)
WHERE Status=N'Failed' AND (Detail LIKE N'%Mesaj iletilemedi lutfen tekrar deneyin.' OR Detail LIKE N'%Mesaj iletilemedi lütfen tekrar deneyin.');
GO
ALTER VIEW app.vSmsRecipients AS
WITH Ranked AS(
    SELECT c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode,c.OfficeCode,c.FullName,c.BirthDate,
        c.IsSendAdvertSMS,p.CommunicationID,p.NormalizedPhone,p.CanSendAdvert,p.SourceUpdatedAt,p.SynchronizedAt,
        ROW_NUMBER() OVER(PARTITION BY c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode,p.NormalizedPhone
            ORDER BY p.DefaultRank,p.SourceUpdatedAt DESC,p.CommunicationID) AS DuplicateRank
    FROM app.Customer c JOIN app.CustomerCommunication p ON p.CompanyCode=c.CompanyCode
        AND p.CurrAccTypeCode=c.CurrAccTypeCode AND p.CurrAccCode=c.CurrAccCode
    WHERE c.IsPresent=1 AND (c.IsBlocked=0 OR c.CaseInfoVerified=1 AND (c.IsLegalFollowUp=1 OR c.IsExecution=1))
      AND p.IsPresent=1 AND p.IsBlocked=0 AND p.TypeIsBlocked=0 AND (p.SourceCanSendSMS=1 OR p.CommunicationTypeCode IN(N'6',N'7',N'8')) AND p.NormalizedPhone IS NOT NULL
      AND (p.ConfirmationRequired=0 OR p.IsConfirmed=1)
      AND EXISTS(SELECT 1 FROM app.SynchronizationRun r WHERE r.Status=N'Succeeded'
          AND r.CompletedAt>=DATEADD(minute,-5,SYSUTCDATETIME())
          AND r.RunID=(SELECT MAX(RunID) FROM app.SynchronizationRun WHERE Status IN(N'Succeeded',N'Failed')))
)
SELECT CompanyCode,CurrAccTypeCode,CurrAccCode,OfficeCode,FullName,BirthDate,IsSendAdvertSMS,
    CommunicationID,NormalizedPhone,CanSendAdvert,SourceUpdatedAt,SynchronizedAt FROM Ranked WHERE DuplicateRank=1;
GO
IF OBJECT_ID(N'dbo.vRetailInstallmentSource',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vRetailInstallmentSource AS SELECT 1 AS Placeholder');
GO
DECLARE @retailOffice sysname=CASE WHEN COL_LENGTH(N'[__SOURCE__].dbo.RetailInstallments',N'PolicyOfficeCode') IS NOT NULL THEN N'PolicyOfficeCode' ELSE N'OfficeCode' END;
DECLARE @retailCompany sysname=CASE WHEN COL_LENGTH(N'[__SOURCE__].dbo.RetailInstallments',N'PolicyCompanyCode') IS NOT NULL THEN N'PolicyCompanyCode' ELSE N'CompanyCode' END;
IF COL_LENGTH(N'[__SOURCE__].dbo.RetailInstallments',@retailOffice) IS NULL OR COL_LENGTH(N'[__SOURCE__].dbo.RetailInstallments',@retailCompany) IS NULL
    THROW 51110,N'RetailInstallments kaynak ofis/sirket alanlari dogrulanamadi. Ofis toplamlari musteri kartindan tahmin edilmez.',1;
DECLARE @retailSourceSql nvarchar(max)=N'ALTER VIEW dbo.vRetailInstallmentSource AS SELECT CurrAccTypeCode,CurrAccCode,'+QUOTENAME(@retailCompany)+N' AS CompanyCode,'+QUOTENAME(@retailOffice)+N' AS OfficeCode,DocumentDate,RemainingAmount FROM [__SOURCE__].dbo.RetailInstallments;';
EXEC sys.sp_executesql @retailSourceSql;
GO
IF OBJECT_ID(N'dbo.vRetailOfficeBalance',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vRetailOfficeBalance AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.vRetailOfficeBalance AS
WITH Balance AS(
    SELECT r.CompanyCode,r.OfficeCode,r.CurrAccCode,SUM(CONVERT(decimal(28,4),r.RemainingAmount)) AS RemainingInstallment,CONVERT(decimal(28,4),0) AS Advance
    FROM dbo.vRetailInstallmentSource r
    WHERE r.CurrAccTypeCode=4 AND r.DocumentDate<=CONVERT(date,GETDATE()) AND r.RemainingAmount>0
    GROUP BY r.CompanyCode,r.OfficeCode,r.CurrAccCode
    UNION ALL
    SELECT c.CompanyCode,c.OfficeCode,c.CurrAccCode,CONVERT(decimal(28,4),0),SUM(CONVERT(decimal(28,4),c.Loc_Balance))
    FROM [__SOURCE__].dbo.CurrAccCredits c WHERE c.CurrAccTypeCode=4 AND c.DocumentDate<=CONVERT(date,GETDATE())
    GROUP BY c.CompanyCode,c.OfficeCode,c.CurrAccCode
)
SELECT COALESCE(b.CompanyCode,0) AS CompanyCode,COALESCE(b.OfficeCode,N'') COLLATE DATABASE_DEFAULT AS OfficeCode,
    SUM(b.RemainingInstallment) AS RemainingInstallment,SUM(b.Advance) AS Advance
FROM Balance b WHERE EXISTS(SELECT 1 FROM [__SOURCE__].dbo.cdCurrAcc c WHERE c.CurrAccTypeCode=4 AND c.CurrAccCode=b.CurrAccCode)
GROUP BY COALESCE(b.CompanyCode,0),COALESCE(b.OfficeCode,N'');
GO
IF OBJECT_ID(N'dbo.vRetailCustomerBalance',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vRetailCustomerBalance AS SELECT 1 AS Placeholder');
GO
-- Same balance contract as the supplied Nebim report. No company/office policy narrows this all-office snapshot.
ALTER VIEW dbo.vRetailCustomerBalance AS
WITH Balance AS(
    SELECT r.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,
        SUM(CONVERT(decimal(28,4),r.RemainingAmount)) AS RemainingInstallment,CONVERT(decimal(28,4),0) AS Advance
    FROM [__SOURCE__].dbo.RetailInstallments r
    WHERE r.CurrAccTypeCode=4 AND r.DocumentDate<=CONVERT(date,GETDATE()) AND r.RemainingAmount>0
    GROUP BY r.CurrAccCode
    UNION ALL
    SELECT c.CurrAccCode COLLATE DATABASE_DEFAULT,CONVERT(decimal(28,4),0),SUM(CONVERT(decimal(28,4),c.Loc_Balance))
    FROM [__SOURCE__].dbo.CurrAccCredits c
    WHERE c.CurrAccTypeCode=4 AND c.DocumentDate<=CONVERT(date,GETDATE())
    GROUP BY c.CurrAccCode
)
SELECT b.CurrAccCode,SUM(b.RemainingInstallment) AS RemainingInstallment,SUM(b.Advance) AS Advance,
    SUM(b.RemainingInstallment+b.Advance) AS Debt,CONVERT(int,1) AS Verified
FROM Balance b
WHERE EXISTS(SELECT 1 FROM [__SOURCE__].dbo.cdCurrAcc c WHERE c.CurrAccTypeCode=4 AND c.CurrAccCode COLLATE DATABASE_DEFAULT=b.CurrAccCode)
GROUP BY b.CurrAccCode;
GO
IF OBJECT_ID(N'app.usp_RefreshFinance',N'P') IS NULL EXEC(N'CREATE PROCEDURE app.usp_RefreshFinance AS RETURN 0;');
GO
ALTER PROCEDURE app.usp_RefreshFinance @Force bit=0
AS
BEGIN
    SET NOCOUNT ON; SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0 THROW 51100,N'Finans yenilemesini acik transaction disinda calistirin.',1;
    IF @Force=0 AND EXISTS(SELECT 1 FROM app.FinanceRefreshRun WHERE Status=N'Succeeded' AND FinishedAtUtc>=DATEADD(minute,-5,SYSUTCDATETIME())) RETURN;
    DECLARE @lock int,@run bigint,@now datetime2(3)=SYSUTCDATETIME();
    EXEC @lock=sys.sp_getapplock @Resource=N'ERSoftSMS.FinanceRefresh',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0;
    IF @lock<0 RETURN;
    BEGIN TRY
        INSERT app.FinanceRefreshRun(StartedAtUtc,Status) VALUES(@now,N'Running'); SET @run=SCOPE_IDENTITY();
        WITH DebitAmounts AS (
            SELECT c.DebitLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows,
                   MIN(c.Debit) AS Debit, MIN(c.Credit) AS Credit
            FROM dbo.trDebitLineCurrency c
            JOIN dbo.trDebitLine l ON l.DebitLineID=c.DebitLineID
            JOIN dbo.trDebitHeader h ON h.DebitHeaderID=l.DebitHeaderID
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
            GROUP BY c.DebitLineID,c.CurrencyCode
        ), DebitItems AS (
            SELECT l.DebitLineID, h.CurrAccCode, h.CompanyCode, h.OfficeCode, h.DebitNumber,
                   h.DocumentNumber, h.DocumentDate, h.DocumentTime, h.Description, l.LineDescription,
                   l.DueDate, COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode) AS CurrencyCode,
                   CASE WHEN c.AmountRows=1 THEN CONVERT(decimal(28,4),c.Debit-c.Credit) END AS OriginalAmount
            FROM dbo.trDebitHeader h
            JOIN dbo.trDebitLine l ON l.DebitHeaderID=h.DebitHeaderID
            LEFT JOIN DebitAmounts c ON c.DebitLineID=l.DebitLineID
              AND c.CurrencyCode=COALESCE(NULLIF(l.DocCurrencyCode,N''),NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode)
            WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1 AND l.DueDate<CONVERT(date,GETDATE())
        ), PaymentAmounts AS (
            SELECT c.PaymentLineID, c.CurrencyCode, COUNT_BIG(*) AS AmountRows, MIN(c.Payment) AS Payment
            FROM dbo.trPaymentLineCurrency c
            JOIN dbo.trPaymentLine p ON p.PaymentLineID=c.PaymentLineID
            JOIN DebitItems d ON d.DebitLineID=p.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            GROUP BY c.PaymentLineID,c.CurrencyCode
        ), InstallmentPaymentLines AS (
            SELECT d.DebitLineID, c.Payment,
                   CASE WHEN c.AmountRows IS NULL OR c.AmountRows<>1 OR c.Payment IS NULL OR c.Payment<0
                     OR (p.ReverseDebitLineID IS NOT NULL AND p.ReverseDebitLineID<>'00000000-0000-0000-0000-000000000000')
                     OR EXISTS (SELECT 1 FROM dbo.tpPaymentReturn r
                         WHERE r.PaymentHeaderID=h.PaymentHeaderID OR r.ReturnPaymentHeaderID=h.PaymentHeaderID)
                     THEN 1 ELSE 0 END AS NeedsReview
            FROM DebitItems d
            JOIN dbo.trPaymentLine p ON p.DebitLineID=d.DebitLineID
            JOIN dbo.trPaymentHeader h ON h.PaymentHeaderID=p.PaymentHeaderID AND h.IsCompleted=1
            LEFT JOIN PaymentAmounts c ON c.PaymentLineID=p.PaymentLineID AND c.CurrencyCode=d.CurrencyCode
        ), InstallmentPayments AS (
            SELECT DebitLineID,CONVERT(decimal(28,4),SUM(CONVERT(decimal(28,4),Payment))) AS PaidAmount,MAX(NeedsReview) AS NeedsReview
            FROM InstallmentPaymentLines GROUP BY DebitLineID
        ), InstallmentBalances AS (
            SELECT d.*, CASE WHEN COALESCE(p.NeedsReview,0)=0 THEN COALESCE(p.PaidAmount,0) END AS PaidAmount,
                   CASE WHEN d.OriginalAmount IS NULL OR COALESCE(p.NeedsReview,0)>0 OR d.CurrencyCode IS NULL OR d.CurrencyCode=N'' THEN NULL
                        WHEN d.OriginalAmount-COALESCE(p.PaidAmount,0)>0 THEN d.OriginalAmount-COALESCE(p.PaidAmount,0)
                        ELSE CONVERT(decimal(28,4),0) END AS RemainingAmount
            FROM DebitItems d LEFT JOIN InstallmentPayments p ON p.DebitLineID=d.DebitLineID
        ), OverdueInstallments AS (
            SELECT *, DATEDIFF(day,DueDate,CONVERT(date,GETDATE())) AS DaysOverdue
            FROM InstallmentBalances WHERE DueDate<CONVERT(date,GETDATE())
              AND (RemainingAmount>0 OR RemainingAmount IS NULL)
        ), OverdueSummary AS (
            SELECT CurrAccCode, MIN(DueDate) AS OldestDueDate, COUNT(*) AS InstallmentCount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 AND COUNT(RemainingAmount)=COUNT(*)
                        THEN SUM(RemainingAmount) END AS OverdueAmount,
                   CASE WHEN COUNT(DISTINCT CurrencyCode)=1 THEN MIN(CurrencyCode) END AS CurrencyCode
            FROM OverdueInstallments GROUP BY CurrAccCode
        ),
        AccountBalances AS(
            SELECT CurrAccCode,RemainingInstallment,Advance,Debt,Verified FROM dbo.vRetailCustomerBalance
        ), PaymentDates AS(
            SELECT h.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,MAX(h.DocumentDate) AS LastPaymentDate
            FROM dbo.trPaymentHeader h WHERE h.CurrAccTypeCode=4 AND h.IsCompleted=1
                AND NOT EXISTS(SELECT 1 FROM dbo.tpPaymentReturn r WHERE r.PaymentHeaderID=h.PaymentHeaderID OR r.ReturnPaymentHeaderID=h.PaymentHeaderID)
                AND EXISTS(SELECT 1 FROM dbo.trPaymentLine l JOIN dbo.trPaymentLineCurrency r ON r.PaymentLineID=l.PaymentLineID
                    AND r.CurrencyCode=COALESCE(NULLIF(h.DocCurrencyCode,N''),h.LocalCurrencyCode)
                    WHERE l.PaymentHeaderID=h.PaymentHeaderID AND l.PaymentTypeCode IN(1,2,3,4,70) AND r.Payment>0)
            GROUP BY h.CurrAccCode
        )
        SELECT c.CurrAccCode,CASE WHEN COALESCE(b.Verified,1)=1 THEN COALESCE(b.Debt,0) END AS Debt,
            CONVERT(bit,COALESCE(b.Verified,1)) AS BalanceVerified,p.LastPaymentDate,
            i.OldestDueDate,CASE WHEN i.CurrAccCode IS NULL THEN CONVERT(decimal(28,4),0) ELSE i.OverdueAmount END AS OverdueAmount,
            i.CurrencyCode COLLATE DATABASE_DEFAULT AS OverdueCurrency,COALESCE(i.InstallmentCount,0) AS InstallmentCount,
            COALESCE(b.RemainingInstallment,0) AS RemainingInstallment,COALESCE(b.Advance,0) AS Advance
        INTO #Finance FROM app.Customer c LEFT JOIN AccountBalances b ON b.CurrAccCode=c.CurrAccCode
        LEFT JOIN OverdueSummary i ON i.CurrAccCode COLLATE DATABASE_DEFAULT=c.CurrAccCode
        LEFT JOIN PaymentDates p ON p.CurrAccCode=c.CurrAccCode WHERE c.IsPresent=1;
        CREATE UNIQUE CLUSTERED INDEX IX_StageFinance ON #Finance(CurrAccCode);
        SELECT CompanyCode,OfficeCode,RemainingInstallment,Advance INTO #OfficeFinance FROM dbo.vRetailOfficeBalance;
        BEGIN TRANSACTION;
        UPDATE t SET Debt=s.Debt,BalanceVerified=s.BalanceVerified,LastPaymentDate=s.LastPaymentDate,
            OldestDueDate=s.OldestDueDate,OverdueAmount=s.OverdueAmount,OverdueCurrency=s.OverdueCurrency,
            InstallmentCount=s.InstallmentCount,RefreshedAtUtc=@now,RemainingInstallment=s.RemainingInstallment,Advance=s.Advance
        FROM app.CustomerFinance t JOIN #Finance s ON s.CurrAccCode=t.CurrAccCode;
        INSERT app.CustomerFinance(CurrAccCode,Debt,BalanceVerified,LastPaymentDate,OldestDueDate,OverdueAmount,OverdueCurrency,InstallmentCount,RefreshedAtUtc,RemainingInstallment,Advance)
            SELECT s.CurrAccCode,s.Debt,s.BalanceVerified,s.LastPaymentDate,s.OldestDueDate,
            s.OverdueAmount,s.OverdueCurrency,s.InstallmentCount,@now,s.RemainingInstallment,s.Advance FROM #Finance s
            WHERE NOT EXISTS(SELECT 1 FROM app.CustomerFinance t WHERE t.CurrAccCode=s.CurrAccCode);
        DELETE t FROM app.CustomerFinance t WHERE NOT EXISTS(SELECT 1 FROM #Finance s WHERE s.CurrAccCode=t.CurrAccCode);
        UPDATE t SET RemainingInstallment=s.RemainingInstallment,Advance=s.Advance,RefreshedAtUtc=@now
        FROM app.OfficeFinance t JOIN #OfficeFinance s ON s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode;
        INSERT app.OfficeFinance(CompanyCode,OfficeCode,RemainingInstallment,Advance,RefreshedAtUtc)
        SELECT s.CompanyCode,s.OfficeCode,s.RemainingInstallment,s.Advance,@now FROM #OfficeFinance s
        WHERE NOT EXISTS(SELECT 1 FROM app.OfficeFinance t WHERE t.CompanyCode=s.CompanyCode AND t.OfficeCode=s.OfficeCode);
        DELETE t FROM app.OfficeFinance t WHERE NOT EXISTS(SELECT 1 FROM #OfficeFinance s WHERE s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode);
        UPDATE app.FinanceRefreshRun SET Status=N'Succeeded',FinishedAtUtc=SYSUTCDATETIME(),CustomerCount=(SELECT COUNT(*) FROM #Finance) WHERE RunID=@run;
        COMMIT TRANSACTION;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.FinanceRefresh',@LockOwner=N'Session';
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        UPDATE app.FinanceRefreshRun SET Status=N'Failed',FinishedAtUtc=SYSUTCDATETIME(),ErrorMessage=ERROR_MESSAGE() WHERE RunID=@run;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.FinanceRefresh',@LockOwner=N'Session';
        THROW;
    END CATCH;
END;
GO
IF OBJECT_ID(N'dbo.vCurrentCollectionState',N'V') IS NULL EXEC(N'CREATE VIEW dbo.vCurrentCollectionState AS SELECT 1 AS Placeholder');
GO
ALTER VIEW dbo.vCurrentCollectionState AS
SELECT c.CurrAccCode,
    CONVERT(bit,CASE WHEN s.RowsCount>1 OR s.Code NOT IN(0,1,2,3,4) THEN 0 ELSE 1 END) AS CaseInfoVerified,
    CASE WHEN s.RowsCount>1 THEN -1 WHEN lastCase.BadDebtTransTypeCode=2 OR lastResult.BadDebtResultCode IN(1,2,4,6) THEN 0 ELSE COALESCE(s.Code,0) END AS CollectionStatusCode,
    CONVERT(bit,CASE WHEN s.RowsCount<=1 AND s.Code=2 AND COALESCE(lastCase.BadDebtTransTypeCode,0)<>2
        AND COALESCE(lastResult.BadDebtResultCode,0) NOT IN(1,2,4,6) THEN 1 ELSE 0 END) AS IsLegalFollowUp,
    CONVERT(bit,CASE WHEN s.RowsCount<=1 AND s.Code=4 AND COALESCE(lastCase.BadDebtTransTypeCode,0)<>2
        AND COALESCE(lastResult.BadDebtResultCode,0) NOT IN(1,2,4,6) THEN 1 ELSE 0 END) AS IsExecution
FROM app.Customer c
OUTER APPLY(SELECT COUNT_BIG(*) AS RowsCount,MIN(p.DebtStatusTypeCode) AS Code FROM [__SOURCE__].dbo.prCurrAccBadDebtStatus p
    WHERE p.CurrAccTypeCode=4 AND p.CurrAccCode COLLATE DATABASE_DEFAULT=c.CurrAccCode) s
OUTER APPLY(SELECT TOP(1) h.BadDebtTransTypeCode,l.BadDebtTransLineID FROM [__SOURCE__].dbo.trBadDebtTransHeader h
    JOIN [__SOURCE__].dbo.trBadDebtTransLine l ON l.BadDebtTransHeaderID=h.BadDebtTransHeaderID
    WHERE h.IsCompleted=1 AND l.CurrAccTypeCode=4 AND s.Code IN(2,4) AND l.CurrAccCode COLLATE DATABASE_DEFAULT=c.CurrAccCode
    ORDER BY h.OperationDate DESC,h.OperationTime DESC,h.CreatedDate DESC,h.BadDebtTransHeaderID DESC,l.BadDebtTransLineID DESC) lastCase
OUTER APPLY(SELECT TOP(1) r.BadDebtResultCode FROM [__SOURCE__].dbo.trBadDebtTransLineResult r
    WHERE r.BadDebtTransLineID=lastCase.BadDebtTransLineID AND r.IsCompleted=1
    ORDER BY r.ResultDate DESC,r.LastUpdatedDate DESC,r.CreatedDate DESC,r.BadDebtResultCode) lastResult
WHERE c.IsPresent=1;
GO
IF OBJECT_ID(N'app.usp_RefreshCollectionState',N'P') IS NULL EXEC(N'CREATE PROCEDURE app.usp_RefreshCollectionState AS RETURN 0;');
GO
ALTER PROCEDURE app.usp_RefreshCollectionState AS
BEGIN
    SET NOCOUNT ON;
    UPDATE c SET IsLegalFollowUp=s.IsLegalFollowUp,IsExecution=s.IsExecution,CaseInfoVerified=s.CaseInfoVerified,
        CollectionStatusCode=s.CollectionStatusCode
    FROM app.Customer c JOIN dbo.vCurrentCollectionState s ON s.CurrAccCode=c.CurrAccCode
    WHERE c.IsLegalFollowUp<>s.IsLegalFollowUp OR c.IsExecution<>s.IsExecution OR c.CaseInfoVerified<>s.CaseInfoVerified
        OR c.CollectionStatusCode<>s.CollectionStatusCode;
END;
GO
'@
$syncSql = @'
ALTER PROCEDURE app.usp_SyncFromEvDunyasi
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0 THROW 51000,N'Senkronizasyonu acik bir transaction disinda calistirin.',1;
    DECLARE @lock int,@run bigint,@now datetime2(3)=SYSUTCDATETIME();
    EXEC @lock=sys.sp_getapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockMode=N'Exclusive',@LockOwner=N'Session',@LockTimeout=0;
    IF @lock<0 THROW 51001,N'Baska bir ERSoftSMS senkronizasyonu halen calisiyor.',1;
    BEGIN TRY
        INSERT app.SynchronizationRun(StartedAt,Status,ExecutedBy) VALUES(@now,N'Running',ORIGINAL_LOGIN());
        SET @run=SCOPE_IDENTITY();

        -- Kaynakla ayni sirket/cari anahtarlari; Turkce aciklama, yoksa kod kullanilir.
        SELECT o.CompanyCode,o.OfficeCode COLLATE DATABASE_DEFAULT AS OfficeCode,
            COALESCE(d.Description,o.OfficeCode) COLLATE DATABASE_DEFAULT AS OfficeDescription,
            o.IsBlocked,o.LastUpdatedDate AS SourceUpdatedAt
        INTO #Offices
        FROM [EVDUNYASI].dbo.cdOffice o
        OUTER APPLY (SELECT MIN(NULLIF(x.OfficeDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdOfficeDesc x WHERE x.OfficeCode=o.OfficeCode AND x.LangCode=N'TR') d;
        CREATE UNIQUE CLUSTERED INDEX IX_StageOffice ON #Offices(CompanyCode,OfficeCode);

        SELECT c.CompanyCode,c.CurrAccTypeCode,c.CurrAccCode COLLATE DATABASE_DEFAULT AS CurrAccCode,
            c.OfficeCode COLLATE DATABASE_DEFAULT AS OfficeCode,
            COALESCE(NULLIF(CASE WHEN c.IsIndividualAcc=1 THEN c.FullName ELSE d.Description END,N''),
                d.Description,NULLIF(c.FullName,N''),c.CurrAccCode) COLLATE DATABASE_DEFAULT AS FullName,
            b.BirthDate,c.CurrencyCode COLLATE DATABASE_DEFAULT AS CurrencyCode,c.IsBlocked,c.IsSendAdvertSMS,
            c.LastUpdatedDate AS SourceUpdatedAt
        INTO #Customers
        FROM [EVDUNYASI].dbo.cdCurrAcc c
        OUTER APPLY (SELECT MIN(NULLIF(x.CurrAccDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdCurrAccDesc x WHERE x.CurrAccTypeCode=c.CurrAccTypeCode
                AND x.CurrAccCode=c.CurrAccCode AND x.LangCode=N'TR') d
        OUTER APPLY (SELECT CASE WHEN COUNT(DISTINCT x.BirthDate)=1 THEN MIN(x.BirthDate) END AS BirthDate
            FROM [EVDUNYASI].dbo.prCurrAccPersonalInfo x WHERE x.CurrAccTypeCode=c.CurrAccTypeCode
                AND x.CurrAccCode=c.CurrAccCode AND (x.ContactID IS NULL OR x.ContactID='00000000-0000-0000-0000-000000000000')
                AND x.BirthDate>CONVERT(date,'19000101',112) AND x.BirthDate<=CONVERT(date,GETDATE())) b
        WHERE c.CurrAccTypeCode=4;
        CREATE UNIQUE CLUSTERED INDEX IX_StageCustomer ON #Customers(CompanyCode,CurrAccTypeCode,CurrAccCode);

        -- Yalniz carinin kendi iletisimleri: kisi/kefil/alt cari telefonlari musteriye karistirilmaz.
        -- Tip numarasi yerine kaynagin CanSendSMS/IsBlocked/ConfirmationRequired alanlari korunur.
        SELECT c.CompanyCode,p.CommunicationID,c.CurrAccTypeCode,c.CurrAccCode,
            p.CommunicationTypeCode COLLATE DATABASE_DEFAULT AS CommunicationTypeCode,
            COALESCE(d.Description,p.CommunicationTypeCode) COLLATE DATABASE_DEFAULT AS TypeDescription,
            p.CommAddress COLLATE DATABASE_DEFAULT AS RawAddress,app.fn_NormalizeTurkishMobile(p.CommAddress) AS NormalizedPhone,
            CONVERT(bit,COALESCE(t.CanSendSMS,0)) AS SourceCanSendSMS,
            CONVERT(bit,COALESCE(t.IsBlocked,1)) AS TypeIsBlocked,
            CONVERT(bit,COALESCE(t.CommunicationConfirmationRequired,1)) AS ConfirmationRequired,
            p.IsConfirmed,p.IsBlocked,p.CanSendAdvert,
            CASE WHEN EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z
                WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                  AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                  AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                  AND (z.CommunicationID=p.CommunicationID OR z.PersonalMobileID=p.CommunicationID)) THEN 1
                WHEN EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z
                WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                  AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                  AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                  AND z.BusinessMobileID=p.CommunicationID) THEN 2 ELSE 3 END AS DefaultRank,
            p.LastUpdatedDate AS SourceUpdatedAt
        INTO #Communications
        FROM [EVDUNYASI].dbo.prCurrAccCommunication p
        JOIN #Customers c ON c.CurrAccTypeCode=p.CurrAccTypeCode AND c.CurrAccCode=p.CurrAccCode COLLATE DATABASE_DEFAULT
        LEFT JOIN [EVDUNYASI].dbo.cdCommunicationType t ON t.CommunicationTypeCode=p.CommunicationTypeCode
        OUTER APPLY (SELECT MIN(NULLIF(x.CommunicationTypeDescription,N'')) AS Description
            FROM [EVDUNYASI].dbo.cdCommunicationTypeDesc x WHERE x.CommunicationTypeCode=p.CommunicationTypeCode AND x.LangCode=N'TR') d
        WHERE (p.ContactID IS NULL OR p.ContactID='00000000-0000-0000-0000-000000000000'
            OR EXISTS(SELECT 1 FROM [EVDUNYASI].dbo.prCurrAccDefault z WHERE z.CurrAccTypeCode=p.CurrAccTypeCode AND z.CurrAccCode=p.CurrAccCode
                AND (z.ContactID IS NULL OR z.ContactID='00000000-0000-0000-0000-000000000000')
                AND (z.SubCurrAccID IS NULL OR z.SubCurrAccID='00000000-0000-0000-0000-000000000000')
                AND (z.CommunicationID=p.CommunicationID OR z.PersonalMobileID=p.CommunicationID OR z.BusinessMobileID=p.CommunicationID)))
          AND (p.SubCurrAccID IS NULL OR p.SubCurrAccID='00000000-0000-0000-0000-000000000000');
        CREATE UNIQUE CLUSTERED INDEX IX_StageCommunication ON #Communications(CompanyCode,CommunicationID);

        -- Markaya ve kanala ait ham izin bayraklari saklanir; SMS bayragina yeni bir anlam atanmaz.
        SELECT c.CompanyCode,p.CommunicationID,p.CompanyBrandCode COLLATE DATABASE_DEFAULT AS CompanyBrandCode,
            CONVERT(bit,MIN(CONVERT(int,p.CanSendAdvert))) AS CanSendAdvert,
            CONVERT(bit,MIN(CONVERT(int,p.SMS))) AS SMS,CONVERT(bit,MIN(CONVERT(int,p.Call))) AS Call,
            CONVERT(bit,MIN(CONVERT(int,p.Email))) AS Email,MAX(p.LastUpdatedDate) AS SourceUpdatedAt
        INTO #Permissions
        FROM [EVDUNYASI].dbo.prCurrAccOptInOptOutStatus p
        JOIN #Communications c ON c.CommunicationID=p.CommunicationID
        GROUP BY c.CompanyCode,p.CommunicationID,p.CompanyBrandCode COLLATE DATABASE_DEFAULT;
        CREATE UNIQUE CLUSTERED INDEX IX_StagePermission ON #Permissions(CompanyCode,CommunicationID,CompanyBrandCode);

        -- Hedef tablolarin tamami tek transaction ile gorunur olur; silinenler pasif isaretlenir.
        BEGIN TRANSACTION;
        UPDATE t SET OfficeDescription=s.OfficeDescription,IsBlocked=s.IsBlocked,IsPresent=1,
            SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.Office t JOIN #Offices s ON s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode WHERE EXISTS(SELECT s.OfficeDescription,s.IsBlocked,CONVERT(bit,1),s.SourceUpdatedAt EXCEPT SELECT t.OfficeDescription,t.IsBlocked,t.IsPresent,t.SourceUpdatedAt);
        INSERT app.Office(CompanyCode,OfficeCode,OfficeDescription,IsBlocked,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.OfficeCode,s.OfficeDescription,s.IsBlocked,1,s.SourceUpdatedAt,@now
        FROM #Offices s WHERE NOT EXISTS(SELECT 1 FROM app.Office t WHERE t.CompanyCode=s.CompanyCode AND t.OfficeCode=s.OfficeCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.Office t
        WHERE t.IsPresent=1 AND NOT EXISTS(SELECT 1 FROM #Offices s WHERE s.CompanyCode=t.CompanyCode AND s.OfficeCode=t.OfficeCode);

        UPDATE t SET OfficeCode=s.OfficeCode,FullName=s.FullName,BirthDate=s.BirthDate,CurrencyCode=s.CurrencyCode,
            IsBlocked=s.IsBlocked,IsSendAdvertSMS=s.IsSendAdvertSMS,IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.Customer t JOIN #Customers s ON s.CompanyCode=t.CompanyCode AND s.CurrAccTypeCode=t.CurrAccTypeCode AND s.CurrAccCode=t.CurrAccCode WHERE EXISTS(SELECT s.OfficeCode,s.FullName,s.BirthDate,s.CurrencyCode,s.IsBlocked,s.IsSendAdvertSMS,CONVERT(bit,1),s.SourceUpdatedAt EXCEPT SELECT t.OfficeCode,t.FullName,t.BirthDate,t.CurrencyCode,t.IsBlocked,t.IsSendAdvertSMS,t.IsPresent,t.SourceUpdatedAt);
        INSERT app.Customer(CompanyCode,CurrAccTypeCode,CurrAccCode,OfficeCode,FullName,BirthDate,CurrencyCode,IsBlocked,IsSendAdvertSMS,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CurrAccTypeCode,s.CurrAccCode,s.OfficeCode,s.FullName,s.BirthDate,s.CurrencyCode,
            s.IsBlocked,s.IsSendAdvertSMS,1,s.SourceUpdatedAt,@now FROM #Customers s WHERE NOT EXISTS(SELECT 1 FROM app.Customer t
            WHERE t.CompanyCode=s.CompanyCode AND t.CurrAccTypeCode=s.CurrAccTypeCode AND t.CurrAccCode=s.CurrAccCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.Customer t WHERE t.IsPresent=1 AND NOT EXISTS(SELECT 1 FROM #Customers s
            WHERE s.CompanyCode=t.CompanyCode AND s.CurrAccTypeCode=t.CurrAccTypeCode AND s.CurrAccCode=t.CurrAccCode);

        UPDATE t SET CurrAccTypeCode=s.CurrAccTypeCode,CurrAccCode=s.CurrAccCode,CommunicationTypeCode=s.CommunicationTypeCode,
            TypeDescription=s.TypeDescription,RawAddress=s.RawAddress,NormalizedPhone=s.NormalizedPhone,
            SourceCanSendSMS=s.SourceCanSendSMS,TypeIsBlocked=s.TypeIsBlocked,ConfirmationRequired=s.ConfirmationRequired,
            IsConfirmed=s.IsConfirmed,IsBlocked=s.IsBlocked,CanSendAdvert=s.CanSendAdvert,DefaultRank=s.DefaultRank,
            IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.CustomerCommunication t JOIN #Communications s ON s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID WHERE EXISTS(SELECT s.CurrAccTypeCode,s.CurrAccCode,s.CommunicationTypeCode,s.TypeDescription,s.RawAddress,s.NormalizedPhone,s.SourceCanSendSMS,s.TypeIsBlocked,s.ConfirmationRequired,s.IsConfirmed,s.IsBlocked,s.CanSendAdvert,s.DefaultRank,CONVERT(bit,1),s.SourceUpdatedAt EXCEPT SELECT t.CurrAccTypeCode,t.CurrAccCode,t.CommunicationTypeCode,t.TypeDescription,t.RawAddress,t.NormalizedPhone,t.SourceCanSendSMS,t.TypeIsBlocked,t.ConfirmationRequired,t.IsConfirmed,t.IsBlocked,t.CanSendAdvert,t.DefaultRank,t.IsPresent,t.SourceUpdatedAt);
        INSERT app.CustomerCommunication(CompanyCode,CommunicationID,CurrAccTypeCode,CurrAccCode,CommunicationTypeCode,TypeDescription,RawAddress,NormalizedPhone,SourceCanSendSMS,TypeIsBlocked,ConfirmationRequired,IsConfirmed,IsBlocked,CanSendAdvert,DefaultRank,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CommunicationID,s.CurrAccTypeCode,s.CurrAccCode,s.CommunicationTypeCode,
            s.TypeDescription,s.RawAddress,s.NormalizedPhone,s.SourceCanSendSMS,s.TypeIsBlocked,s.ConfirmationRequired,
            s.IsConfirmed,s.IsBlocked,s.CanSendAdvert,s.DefaultRank,1,s.SourceUpdatedAt,@now
        FROM #Communications s WHERE NOT EXISTS(SELECT 1 FROM app.CustomerCommunication t
            WHERE t.CompanyCode=s.CompanyCode AND t.CommunicationID=s.CommunicationID);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.CustomerCommunication t WHERE t.IsPresent=1
            AND NOT EXISTS(SELECT 1 FROM #Communications s WHERE s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID);

        UPDATE t SET CanSendAdvert=s.CanSendAdvert,SMS=s.SMS,Call=s.Call,Email=s.Email,
            IsPresent=1,SourceUpdatedAt=s.SourceUpdatedAt,SynchronizedAt=@now
        FROM app.CommunicationPermission t JOIN #Permissions s ON s.CompanyCode=t.CompanyCode
            AND s.CommunicationID=t.CommunicationID AND s.CompanyBrandCode=t.CompanyBrandCode WHERE EXISTS(SELECT s.CanSendAdvert,s.SMS,s.Call,s.Email,CONVERT(bit,1),s.SourceUpdatedAt EXCEPT SELECT t.CanSendAdvert,t.SMS,t.Call,t.Email,t.IsPresent,t.SourceUpdatedAt);
        INSERT app.CommunicationPermission(CompanyCode,CommunicationID,CompanyBrandCode,CanSendAdvert,SMS,Call,Email,IsPresent,SourceUpdatedAt,SynchronizedAt) SELECT s.CompanyCode,s.CommunicationID,s.CompanyBrandCode,s.CanSendAdvert,
            s.SMS,s.Call,s.Email,1,s.SourceUpdatedAt,@now FROM #Permissions s WHERE NOT EXISTS(SELECT 1 FROM app.CommunicationPermission t
                WHERE t.CompanyCode=s.CompanyCode AND t.CommunicationID=s.CommunicationID AND t.CompanyBrandCode=s.CompanyBrandCode);
        UPDATE t SET IsPresent=0,SynchronizedAt=@now FROM app.CommunicationPermission t WHERE t.IsPresent=1
            AND NOT EXISTS(SELECT 1 FROM #Permissions s WHERE s.CompanyCode=t.CompanyCode AND s.CommunicationID=t.CommunicationID
                AND s.CompanyBrandCode=t.CompanyBrandCode);

        UPDATE app.SynchronizationRun SET Status=N'Succeeded',CompletedAt=SYSUTCDATETIME(),
            OfficeCount=(SELECT COUNT(*) FROM #Offices),CustomerCount=(SELECT COUNT(*) FROM #Customers),
            CommunicationCount=(SELECT COUNT(*) FROM #Communications),PermissionCount=(SELECT COUNT(*) FROM #Permissions)
        WHERE RunID=@run;
        COMMIT TRANSACTION;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockOwner=N'Session';
        SELECT * FROM app.SynchronizationRun WHERE RunID=@run;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
        UPDATE app.SynchronizationRun SET Status=N'Failed',CompletedAt=SYSUTCDATETIME(),ErrorNumber=ERROR_NUMBER(),ErrorMessage=ERROR_MESSAGE()
        WHERE RunID=@run;
        EXEC sys.sp_releaseapplock @Resource=N'ERSoftSMS.SyncFromEvDunyasi',@LockOwner=N'Session';
        THROW;
    END CATCH;
END;
GO
'@

function Convert-DatabaseNames([string]$Sql) {
    # Parametreler yalniz harf/rakam/alt cizgiden olusur; SQL degiskeni/enjeksiyon yoktur.
    # Hedef adi uygulamaya ait ERSoftSMS onekiyle sinirlidir.
    return $Sql.Replace('ERSoftSMS',$TargetDatabase).Replace('EVDUNYASI',$SourceDatabase)
}

function Invoke-DatabaseQuery([System.Data.SqlClient.SqlConnection]$Connection,[string]$Sql) {
    $command=$Connection.CreateCommand()
    $command.CommandText=$Sql
    $command.CommandTimeout=$CommandTimeout
    $adapter=New-Object System.Data.SqlClient.SqlDataAdapter
    $adapter.SelectCommand=$command
    $data=New-Object System.Data.DataSet
    try {
        [void]$adapter.Fill($data)
        return ,$data
    } catch {
        $data.Dispose()
        throw
    } finally {
        $adapter.Dispose()
        $command.Dispose()
    }
}

function Invoke-DatabaseScript([System.Data.SqlClient.SqlConnection]$Connection,[string]$Sql,[string]$Activity) {
    $batches=@([regex]::Split($Sql,'(?im)^\s*GO\s*(?:--[^\r\n]*)?$') | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    for($batchIndex=0;$batchIndex -lt $batches.Count;$batchIndex++) {
        Write-Progress -Activity $Activity -Status ('Adim {0}/{1}' -f ($batchIndex+1),$batches.Count) -PercentComplete ([int](100*$batchIndex/$batches.Count))
        try {
            $data=Invoke-DatabaseQuery $Connection $batches[$batchIndex]
            try { foreach($table in $data.Tables) { $table | Format-Table -AutoSize | Out-Host } }
            finally { $data.Dispose() }
        } catch {
            throw ('{0}, adim {1}/{2}: {3}' -f $Activity,($batchIndex+1),$batches.Count,$_.Exception.Message)
        }
    }
    Write-Progress -Activity $Activity -Completed
}

$connection=$null
try {
    Add-Type -AssemblyName System.Data
    if ([string]::IsNullOrWhiteSpace($ServerInstance)) {
        $ServerInstance=Read-Host 'SSMS baglantisindaki sunucu adi (bu sunucunun varsayilan instance''i icin Enter)'
        if ([string]::IsNullOrWhiteSpace($ServerInstance)) { $ServerInstance='.' }
    }
    if ($SourceDatabase -eq $TargetDatabase -or $SourceDatabase -match '^(master|model|msdb|tempdb)$') {
        throw 'Kaynak veritabani ayri bir Nebim veritabani olmalidir.'
    }
    if ($TargetDatabase.Contains('EVDUNYASI')) { throw 'Hedef adinda EVDUNYASI ifadesini kullanmayin.' }
    if ($VerifyOnly -and $AutomaticSync) { throw '-VerifyOnly ve -AutomaticSync birlikte kullanilamaz.' }
    if (-not [string]::IsNullOrWhiteSpace($SqlUser) -and $null -eq $Credential) {
        $Credential=Get-Credential -UserName $SqlUser -Message 'SQL Server parolasi (betige veya dosyaya kaydedilmez)'
        if ($null -eq $Credential) { throw 'SQL Server girisi iptal edildi.' }
    }
    $builder=New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $builder['Data Source']=$ServerInstance
    $builder['Initial Catalog']='master'
    $builder['Application Name']='ERSoftSMS Database Installer'
    $builder['Connect Timeout']=15
    $builder['Encrypt']=$true
    $builder['TrustServerCertificate']=[bool]$TrustServerCertificate
    $builder['Persist Security Info']=$false
    if ($null -ne $Credential) {
        $builder['Integrated Security']=$false
        $builder['User ID']=$Credential.UserName
        $builder['Password']=$Credential.GetNetworkCredential().Password
    } else { $builder['Integrated Security']=$true }
    $connection=[System.Data.SqlClient.SqlConnection]::new($builder.get_ConnectionString())
    $builder.Clear()
    Write-Host ('SQL Server baglantisi: {0}' -f $ServerInstance)
    $connection.Open()

    $preflight=Invoke-DatabaseQuery $connection (Convert-DatabaseNames @'
SELECT DB_ID(N'EVDUNYASI') AS SourceID,HAS_DBACCESS(N'EVDUNYASI') AS SourceAccess,
    DB_ID(N'ERSoftSMS') AS TargetID,CONVERT(nvarchar(100),SERVERPROPERTY('Edition')) AS Edition;
'@)
    try {
        $row=$preflight.Tables[0].Rows[0]
        if ($row.SourceID -is [DBNull] -or $row.SourceAccess -ne 1) {
            throw ('{0} bu SQL Server''da bulunamadi veya okuma yetkisi yok. SSMS''te kullandiginiz sunucu adini ve SQL hesabini kontrol edin.' -f $SourceDatabase)
        }
        if ($VerifyOnly -and $row.TargetID -is [DBNull]) { throw ('{0} henuz olusturulmamis.' -f $TargetDatabase) }
        if ($AutomaticSync -and $row.Edition -like '*Express*') { throw 'SQL Server Express, Agent gorevlerini desteklemez. Ilk kurulum icin -AutomaticSync olmadan calistirin.' }
    } finally { $preflight.Dispose() }

    if (-not $VerifyOnly) {
        Write-Host ('{0} kurulumu ve ilk aktarim basliyor. Kaynak: {1}' -f $TargetDatabase,$SourceDatabase)
        Invoke-DatabaseScript $connection (Convert-DatabaseNames $setupSql) 'ERSoftSMS kurulumu'
        Invoke-DatabaseScript $connection ((Convert-DatabaseNames $fastSql).Replace('[__SOURCE__]','['+$SourceDatabase+']')) 'Hizli veri altyapisi'
        Invoke-DatabaseScript $connection (Convert-DatabaseNames $syncSql) 'Senkronizasyon iyilestirmesi'
        Invoke-DatabaseScript $connection 'EXEC app.usp_RefreshCollectionState;' 'Takip durumlari'
    }

    # Varsayilan baglanti master'dir; USE komutu ile dogru hedefe gecilir.
    $result=Invoke-DatabaseQuery $connection (Convert-DatabaseNames @'
USE [ERSoftSMS];
SELECT TOP(1) RunID,Status,CompletedAt,CustomerCount,CommunicationCount,ErrorMessage
FROM app.SynchronizationRun ORDER BY RunID DESC;
SELECT N'Aktif musteri' AS Bilgi,COUNT(*) AS Adet FROM app.Customer WHERE IsPresent=1
UNION ALL SELECT N'Aktif ofis',COUNT(*) FROM app.Office WHERE IsPresent=1
UNION ALL SELECT N'Aktif iletisim',COUNT(*) FROM app.CustomerCommunication WHERE IsPresent=1
UNION ALL SELECT N'SMS icin uygun musteri/telefon',COUNT(*) FROM app.vSmsRecipients;
'@)
    try {
        if ($result.Tables.Count -lt 2 -or $result.Tables[0].Rows.Count -ne 1 -or $result.Tables[0].Rows[0].Status -ne 'Succeeded') {
            throw 'Son senkronizasyon basarili degil. app.SynchronizationRun tablosundaki ErrorMessage alanini kontrol edin.'
        }
        foreach($table in $result.Tables) { $table | Format-Table -AutoSize | Out-Host }
    } finally { $result.Dispose() }

    if ($AutomaticSync) {
        Write-Host 'SQL Server Agent gorevi kuruluyor: dakikada bir aktarim.'
        Invoke-DatabaseScript $connection (Convert-DatabaseNames $scheduleSql) 'Otomatik senkronizasyon'
    }
    Write-Host ('BASARILI: {0}. Sunucu: {1}' -f $TargetDatabase,$ServerInstance) -ForegroundColor Green
    if ($VerifyOnly) { Write-Host 'Yalniz kontrol yapildi; kurulum veya senkronizasyon calistirilmadi.' }
    elseif (-not $AutomaticSync) { Write-Host 'Ilk aktarim tamamlandi. Dakikalik yenileme icin SQL Server Agent calisirken -AutomaticSync secenegiyle tekrar calistirin.' }
    Write-Host 'Programda ERSoftSMS veritabanini ve Windows hesabini secin. Veritabanini Otomatik Ayarla dugmesi baglantiyi kaydeder.'
    exit 0
} catch {
    [Console]::Error.WriteLine(('BASARISIZ: {0}' -f $_.Exception.Message))
    [Console]::Error.WriteLine('Sonraki SQL adimlari calistirilmadi. Sorunu duzelttikten sonra ayni betigi tekrar calistirabilirsiniz.')
    exit 1
} finally {
    Write-Progress -Activity 'ERSoftSMS kurulumu' -Completed
    Write-Progress -Activity 'Otomatik senkronizasyon' -Completed
    if ($null -ne $connection) { $connection.Dispose() }
}
