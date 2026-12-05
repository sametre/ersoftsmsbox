-- SSMS'te Nebim veritabanini secerek calistirin. Yalnizca SELECT okumalari yapar.
-- Cari kodunu bos birakmak secili donemdeki tum carileri getirir.
DECLARE @Cari nvarchar(50) = N'';
DECLARE @Baslangic date = DATEADD(day, -7, CONVERT(date, GETDATE()));
DECLARE @Bitis date = DATEADD(day, 1, CONVERT(date, GETDATE()));

-- Cari borc/alacak hareketleri: fark hareketin etkisidir, toplam hesap bakiyesi degildir.
SELECT TOP (200) b.CurrAccBookID, b.CurrAccCode, b.OfficeCode, b.DocumentDate, b.DocumentTime,
       b.DocumentNumber, b.ApplicationCode, b.ApplicationID, b.LineDescription,
       c.CurrencyCode, c.Debit, c.Credit, c.Debit - c.Credit AS HareketFarki
FROM dbo.trCurrAccBook AS b
LEFT JOIN dbo.trCurrAccBookCurrency AS c ON c.CurrAccBookID = b.CurrAccBookID
 AND c.CurrencyCode = COALESCE(NULLIF(b.DocCurrencyCode, N''), b.LocalCurrencyCode)
WHERE b.CurrAccTypeCode = 4 AND (@Cari = N'' OR b.CurrAccCode = @Cari)
  AND b.DocumentDate >= @Baslangic AND b.DocumentDate < @Bitis
ORDER BY b.DocumentDate DESC, b.DocumentTime DESC, b.CurrAccBookID;

-- Gercek odeme fisinin satirlari. Uygulama ayni PaymentHeaderID'yi tek fis olarak toplar.
SELECT TOP (200) h.PaymentHeaderID, l.PaymentLineID, h.CurrAccCode, h.OfficeCode,
       h.PaymentNumber, h.DocumentNumber, h.DocumentDate, h.DocumentTime, h.CreatedDate,
       h.IsCompleted, l.PaymentTypeCode, d.PaymentTypeDescription,
       c.CurrencyCode, c.Payment,
       CASE WHEN EXISTS (SELECT 1 FROM dbo.tpPaymentReturn AS r
         WHERE r.PaymentHeaderID = h.PaymentHeaderID OR r.ReturnPaymentHeaderID = h.PaymentHeaderID)
         THEN 1 ELSE 0 END AS IadeBaglantisi,
       l.ReverseDebitLineID
FROM dbo.trPaymentHeader AS h
JOIN dbo.trPaymentLine AS l ON l.PaymentHeaderID = h.PaymentHeaderID
LEFT JOIN dbo.trPaymentLineCurrency AS c ON c.PaymentLineID = l.PaymentLineID
 AND c.CurrencyCode = COALESCE(NULLIF(h.DocCurrencyCode, N''), h.LocalCurrencyCode)
LEFT JOIN dbo.bsPaymentTypeDesc AS d ON d.PaymentTypeCode = l.PaymentTypeCode AND d.LangCode = N'TR'
WHERE h.CurrAccTypeCode = 4 AND (@Cari = N'' OR h.CurrAccCode = @Cari)
  AND h.DocumentDate >= @Baslangic AND h.DocumentDate < @Bitis
ORDER BY h.CreatedDate DESC, h.PaymentHeaderID, l.SortOrder;
