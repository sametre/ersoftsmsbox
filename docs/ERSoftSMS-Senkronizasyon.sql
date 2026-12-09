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
