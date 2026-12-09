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
