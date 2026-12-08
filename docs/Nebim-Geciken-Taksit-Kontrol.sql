-- Nebim veritabaninda SSMS ile calistirilir. Salt okunur SELECT sorgusudur.
-- Genel borc degil: vadesi gecmis taksit - o taksite bagli tamamlanmis tahsilatlar.
-- Cari kodunu girerek daraltabilirsiniz. Bos birakilirsa ilk 200 geciken taksit listelenir.
DECLARE @Cari nvarchar(50)=N'';
WITH
        DebitAmounts AS (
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
SELECT TOP (200) CurrAccCode,OfficeCode,DebitNumber,DocumentNumber,DebitLineID,
       DueDate,DaysOverdue,CurrencyCode,OriginalAmount AS TaksitTutari,
       PaidAmount AS BagliTahsilat,RemainingAmount AS GecikenKalanTutar,
       CASE WHEN RemainingAmount IS NULL THEN N'Tutar dogrulanamadi: iade/ters kayit veya eksik doviz satiri' ELSE N'Geciken taksit' END AS Durum
FROM OverdueInstallments WHERE @Cari=N'' OR CurrAccCode=@Cari
ORDER BY DueDate,CurrAccCode,OfficeCode,DebitLineID;