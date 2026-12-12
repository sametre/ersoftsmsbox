-- Yalniz rastgele adli test veritabaninda kullanilir. Gercek musteri verisi yoktur.
CREATE TABLE dbo.cdOffice(CompanyCode numeric(4,0),OfficeCode nvarchar(5),IsBlocked bit,LastUpdatedDate datetime);
CREATE TABLE dbo.cdOfficeDesc(OfficeCode nvarchar(5),LangCode nvarchar(5),OfficeDescription nvarchar(100));
CREATE TABLE dbo.cdCurrAcc(CompanyCode numeric(4,0),CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),OfficeCode nvarchar(5),IsIndividualAcc bit,FullName nvarchar(182),CurrencyCode nvarchar(10),IsBlocked bit,IsSendAdvertSMS bit,LastUpdatedDate datetime);
CREATE TABLE dbo.cdCurrAccDesc(CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),LangCode nvarchar(5),CurrAccDescription nvarchar(200));
CREATE TABLE dbo.prCurrAccPersonalInfo(PersonalInfoID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),ContactID uniqueidentifier,BirthDate date);
CREATE TABLE dbo.cdCommunicationType(CommunicationTypeCode nvarchar(20),CanSendSMS bit,IsBlocked bit,CommunicationConfirmationRequired bit);
CREATE TABLE dbo.cdCommunicationTypeDesc(CommunicationTypeCode nvarchar(20),LangCode nvarchar(5),CommunicationTypeDescription nvarchar(100));
CREATE TABLE dbo.prCurrAccDefault(CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),ContactID uniqueidentifier,SubCurrAccID uniqueidentifier,CommunicationID uniqueidentifier,PersonalMobileID uniqueidentifier,BusinessMobileID uniqueidentifier);
CREATE TABLE dbo.prCurrAccCommunication(CommunicationID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),SubCurrAccID uniqueidentifier,ContactID uniqueidentifier,CommunicationTypeCode nvarchar(20),CommAddress nvarchar(100),IsConfirmed bit,IsBlocked bit,CanSendAdvert bit,LastUpdatedDate datetime);
CREATE TABLE dbo.prCurrAccOptInOptOutStatus(CommunicationID uniqueidentifier,CompanyBrandCode nvarchar(10),CanSendAdvert bit,SMS bit,Call bit,Email bit,LastUpdatedDate datetime);
CREATE TABLE dbo.trDebitHeader(DebitHeaderID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),CompanyCode numeric(4,0),OfficeCode nvarchar(5),DebitNumber nvarchar(50),DocumentNumber nvarchar(50),DocumentDate date,DocumentTime time,Description nvarchar(200),DocCurrencyCode nvarchar(10),LocalCurrencyCode nvarchar(10),IsCompleted bit,CreatedDate datetime,LastUpdatedDate datetime);
CREATE TABLE dbo.trDebitLine(DebitLineID uniqueidentifier,DebitHeaderID uniqueidentifier,SortOrder int,DueDate date,LineDescription nvarchar(200),DocCurrencyCode nvarchar(10),CreatedDate datetime,LastUpdatedDate datetime);
CREATE TABLE dbo.trDebitLineCurrency(DebitLineID uniqueidentifier,CurrencyCode nvarchar(10),Debit money,Credit money);
CREATE TABLE dbo.trPaymentHeader(PaymentHeaderID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),CompanyCode numeric(4,0),OfficeCode nvarchar(5),PaymentNumber nvarchar(50),DocumentNumber nvarchar(50),DocumentDate date,DocumentTime time,Description nvarchar(200),DocCurrencyCode nvarchar(10),LocalCurrencyCode nvarchar(10),IsCompleted bit,CreatedDate datetime,LastUpdatedDate datetime);
CREATE TABLE dbo.trPaymentLine(PaymentLineID uniqueidentifier,PaymentHeaderID uniqueidentifier,SortOrder int,PaymentTypeCode tinyint,DebitLineID uniqueidentifier,ReverseDebitLineID uniqueidentifier,CreatedDate datetime,LastUpdatedDate datetime);
CREATE TABLE dbo.trPaymentLineCurrency(PaymentLineID uniqueidentifier,CurrencyCode nvarchar(10),Payment money);
CREATE TABLE dbo.tpPaymentReturn(PaymentHeaderID uniqueidentifier,ReturnPaymentHeaderID uniqueidentifier);
CREATE TABLE dbo.trCurrAccBook(CurrAccBookID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),CompanyCode numeric(4,0),OfficeCode nvarchar(5),DocumentDate date,DocumentTime time,DocumentNumber nvarchar(50),ApplicationCode nvarchar(10),ApplicationID uniqueidentifier,LineDescription nvarchar(200),Description nvarchar(200),DocCurrencyCode nvarchar(10),LocalCurrencyCode nvarchar(10),CreatedDate datetime,LastUpdatedDate datetime);
CREATE TABLE dbo.trCurrAccBookCurrency(CurrAccBookID uniqueidentifier,CurrencyCode nvarchar(10),Debit money,Credit money);
CREATE TABLE dbo.RetailInstallments(CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),CompanyCode numeric(4,0),OfficeCode nvarchar(5),DocumentDate date,RemainingAmount decimal(28,4));
CREATE TABLE dbo.CurrAccCredits(CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),CompanyCode numeric(4,0),OfficeCode nvarchar(5),DocumentDate date,Loc_Balance decimal(28,4));
CREATE TABLE dbo.bsPaymentTypeDesc(PaymentTypeCode tinyint,LangCode nvarchar(5),PaymentTypeDescription nvarchar(100));
CREATE TABLE dbo.prCurrAccBadDebtStatus(CurrAccTypeCode tinyint,CurrAccCode nvarchar(30),DebtStatusTypeCode tinyint);
CREATE TABLE dbo.trBadDebtTransHeader(BadDebtTransHeaderID uniqueidentifier,BadDebtTransTypeCode tinyint,OperationDate date,OperationTime time,CreatedDate datetime,IsCompleted bit);
CREATE TABLE dbo.trBadDebtTransLine(BadDebtTransLineID uniqueidentifier,BadDebtTransHeaderID uniqueidentifier,CurrAccTypeCode tinyint,CurrAccCode nvarchar(30));
CREATE TABLE dbo.trBadDebtTransLineResult(BadDebtTransLineID uniqueidentifier,BadDebtResultCode tinyint,ResultDate date,LastUpdatedDate datetime,CreatedDate datetime,IsCompleted bit);

DECLARE @p uniqueidentifier='11111111-1111-1111-1111-111111111111',@duplicate uniqueidentifier='22222222-2222-2222-2222-222222222222';
INSERT dbo.cdOffice VALUES(1,N'01',0,GETDATE());
INSERT dbo.cdOfficeDesc VALUES(N'01',N'TR',N'Merkez');
INSERT dbo.cdCurrAcc VALUES(1,4,N'C1',N'01',1,N'Test Musteri',N'TRY',0,1,GETDATE()),(1,4,N'C2',N'01',1,N'Engelli',N'TRY',1,0,GETDATE()),(1,1,N'VENDOR',N'01',1,N'Tedarikci',N'TRY',0,0,GETDATE());
INSERT dbo.prCurrAccPersonalInfo VALUES(NEWID(),4,N'C1',NULL,'19900101'),(NEWID(),4,N'C1',NEWID(),'19800101');
INSERT dbo.cdCommunicationType VALUES(N'7',1,0,0),(N'8',1,0,0),(N'3',0,0,0),(N'6',1,0,1);
INSERT dbo.cdCommunicationTypeDesc VALUES(N'7',N'TR',N'Ozel Cep'),(N'8',N'TR',N'Ikinci Cep'),(N'3',N'TR',N'E-posta'),(N'6',N'TR',N'Is Cep');
INSERT dbo.prCurrAccCommunication VALUES
(@p,4,N'C1',NULL,NULL,N'7',N'+90 (532) 123-45-67',1,0,1,GETDATE()),
(@duplicate,4,N'C1',NULL,NULL,N'8',N'05321234567',1,0,1,GETDATE()),
(NEWID(),4,N'C1',NULL,NEWID(),N'7',N'05331234567',1,0,1,GETDATE()),
(NEWID(),4,N'C1',NULL,NULL,N'3',N'user@example.com',1,0,1,GETDATE()),
(NEWID(),4,N'C2',NULL,NULL,N'7',N'05341234567',1,0,1,GETDATE()),
(NEWID(),4,N'C1',NULL,NULL,N'6',N'05351234567',0,0,1,GETDATE());
INSERT dbo.prCurrAccDefault VALUES(4,N'C1',NULL,NULL,@p,@p,NULL);
INSERT dbo.prCurrAccOptInOptOutStatus VALUES(@p,N'BRAND',0,1,0,0,GETDATE());
DECLARE @d uniqueidentifier='33333333-3333-3333-3333-333333333333',@l uniqueidentifier='44444444-4444-4444-4444-444444444444';
INSERT dbo.trDebitHeader VALUES(@d,4,N'C1',2,N'01',N'D1',N'DOC1',GETDATE(),'12:00',N'Taksit',N'TRY',N'TRY',1,GETDATE(),GETDATE());
INSERT dbo.trDebitLine VALUES(@l,@d,1,DATEADD(day,-10,GETDATE()),N'Geciken',N'TRY',GETDATE(),GETDATE()),(NEWID(),@d,2,DATEADD(day,10,GETDATE()),N'Gelecek',N'TRY',GETDATE(),GETDATE());
INSERT dbo.trDebitLineCurrency SELECT DebitLineID,N'TRY',CASE WHEN SortOrder=1 THEN 1000 ELSE 4000 END,0 FROM dbo.trDebitLine;
DECLARE @h uniqueidentifier='55555555-5555-5555-5555-555555555555',@pl uniqueidentifier='66666666-6666-6666-6666-666666666666';
INSERT dbo.trPaymentHeader VALUES(@h,4,N'C1',3,N'01',N'P1',N'PAY1',GETDATE(),'12:00',N'Tahsilat',N'TRY',N'TRY',1,GETDATE(),GETDATE());
INSERT dbo.trPaymentLine VALUES(@pl,@h,1,1,@l,NULL,GETDATE(),GETDATE());
INSERT dbo.trPaymentLineCurrency VALUES(@pl,N'TRY',350),(@pl,N'USD',5);
DECLARE @book uniqueidentifier=NEWID();
INSERT dbo.trCurrAccBook VALUES(@book,4,N'C1',2,N'01',GETDATE(),'12:00',N'BOOK1',N'TEST',NEWID(),N'Cari',N'Test',N'TRY',N'TRY',GETDATE(),GETDATE());
INSERT dbo.trCurrAccBookCurrency VALUES(@book,N'TRY',5000,350);
INSERT dbo.RetailInstallments VALUES(4,N'C1',2,N'01',CONVERT(date,GETDATE()),650),(4,N'C1',2,N'01',CONVERT(date,GETDATE()),4000);
