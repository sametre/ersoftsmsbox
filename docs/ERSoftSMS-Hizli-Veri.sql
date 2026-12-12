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
