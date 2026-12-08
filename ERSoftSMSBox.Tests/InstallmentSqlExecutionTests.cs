using System.Data;
using ERSoftSMSBox.Data;
using Microsoft.Data.SqlClient;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture]
public class InstallmentSqlExecutionTests
{
    [TestCase(false,5000)] [TestCase(false,0)] [TestCase(true,5000)]
    public async Task RealSqlAllocationsExcludePaidFutureAndIncompletePaymentsAndNeverMixCurrencies(bool returned,decimal totalDebt)
    {
        string? connectionString=Environment.GetEnvironmentVariable("ERSOFT_TEST_SQL_CONNECTION");
        if(string.IsNullOrWhiteSpace(connectionString)) Assert.Ignore("Set ERSOFT_TEST_SQL_CONNECTION to run the temporary-table SQL fixture.");
        await using SqlConnection connection=new(connectionString); await connection.OpenAsync();
        string setup="""
            SET NOCOUNT ON;
            DECLARE @today date=CONVERT(date,GETDATE()),@debit uniqueidentifier=NEWID(),@payment uniqueidentifier=NEWID(),@pending uniqueidentifier=NEWID();
            DECLARE @late uniqueidentifier='11111111-1111-1111-1111-111111111111',@paid uniqueidentifier=NEWID(),@future uniqueidentifier=NEWID(),@dueToday uniqueidentifier=NEWID();
            DECLARE @p1 uniqueidentifier=NEWID(),@p2 uniqueidentifier=NEWID(),@p3 uniqueidentifier=NEWID(),@p4 uniqueidentifier=NEWID();
            CREATE TABLE #trDebitHeader(DebitHeaderID uniqueidentifier,CurrAccCode nvarchar(50),CompanyCode numeric,OfficeCode nvarchar(50),DebitNumber nvarchar(50),DocumentNumber nvarchar(50),DocumentDate date,DocumentTime time,Description nvarchar(50),DocCurrencyCode nvarchar(10),LocalCurrencyCode nvarchar(10),CurrAccTypeCode tinyint,IsCompleted bit);
            CREATE TABLE #trDebitLine(DebitLineID uniqueidentifier,DebitHeaderID uniqueidentifier,DueDate date,LineDescription nvarchar(50),DocCurrencyCode nvarchar(10));
            CREATE TABLE #trDebitLineCurrency(DebitLineID uniqueidentifier,CurrencyCode nvarchar(10),Debit money,Credit money);
            CREATE TABLE #trPaymentHeader(PaymentHeaderID uniqueidentifier,IsCompleted bit);
            CREATE TABLE #trPaymentLine(PaymentLineID uniqueidentifier,PaymentHeaderID uniqueidentifier,DebitLineID uniqueidentifier,ReverseDebitLineID uniqueidentifier);
            CREATE TABLE #trPaymentLineCurrency(PaymentLineID uniqueidentifier,CurrencyCode nvarchar(10),Payment money);
            CREATE TABLE #tpPaymentReturn(PaymentHeaderID uniqueidentifier,ReturnPaymentHeaderID uniqueidentifier);
            INSERT #trDebitHeader VALUES(@debit,N'C1',1,N'01',N'D1',N'DEBIT-1',DATEADD(day,-30,@today),'12:00',N'Test',N'TRY',N'TRY',4,1);
            INSERT #trDebitLine VALUES(@late,@debit,DATEADD(day,-10,@today),N'Late',N'TRY'),(@paid,@debit,DATEADD(day,-20,@today),N'Paid',N'TRY'),(@future,@debit,DATEADD(day,10,@today),N'Future',N'TRY'),(@dueToday,@debit,@today,N'Today',N'TRY');
            INSERT #trDebitLineCurrency VALUES(@late,N'TRY',1000,0),(@late,N'USD',25,0),(@paid,N'TRY',500,0),(@future,N'TRY',3000,0),(@dueToday,N'TRY',50,0);
            INSERT #trPaymentHeader VALUES(@payment,1),(@pending,0);
            INSERT #trPaymentLine VALUES(@p1,@payment,@late,NULL),(@p2,@payment,@late,NULL),(@p3,@payment,@paid,NULL),(@p4,@pending,@late,NULL);
            INSERT #trPaymentLineCurrency VALUES(@p1,N'TRY',250),(@p1,N'USD',5),(@p2,N'TRY',100),(@p3,N'TRY',500),(@p4,N'TRY',650);
            IF @Returned=1 INSERT #tpPaymentReturn VALUES(@payment,NEWID());
            CREATE TABLE #MusteriAdSoyad(CurrAccCode nvarchar(50),FirstLastName nvarchar(100),OfficeCode nvarchar(50),OfficeDescription nvarchar(100),SSMMesaj nvarchar(20),PaymentDate datetime);
            CREATE TABLE #MusteriTelefonNo(CurrAccCode nvarchar(50),TelefonNo nvarchar(50));
            CREATE TABLE #MusteriKalanBorc(CurrAccCode nvarchar(50),Debit decimal(18,2));
            CREATE TABLE #MusteriSonOdemeTarihi(RetailCustomerCode nvarchar(50),QuitPaymentDate datetime,VadeTarihi date,SonOdemeTarihi date);
            CREATE TABLE #GonderilenMusteriler(CurrAccCode nvarchar(50),MaxSentDate datetime);
            CREATE TABLE #GonderilenSSMler(CurrAccCode nvarchar(50));
            CREATE TABLE #AvukatlikKarti(CurrAccCode nvarchar(50));
            INSERT #MusteriAdSoyad VALUES(N'C1',N'Test customer',N'01',N'Merkez',NULL,NULL);
            INSERT #MusteriTelefonNo VALUES(N'C1',N'05321234567');
            INSERT #MusteriKalanBorc VALUES(N'C1',@TotalDebt);
            INSERT #MusteriSonOdemeTarihi VALUES(N'C1',DATEADD(day,-90,@today),DATEADD(day,90,@today),DATEADD(day,-1,@today));
            """;
        string finance=NebimFinanceRepository.InstallmentsSql.Replace("dbo.","#",StringComparison.Ordinal);
        string customers=BBSoftRepository.GetQueriesForValidation().Single(query=>query.Name=="CustomersWithInstallments").Sql
            .Replace("[NebimV3].dbo.","#",StringComparison.Ordinal).Replace("dbo.","#",StringComparison.Ordinal);
        using SqlCommand command=new(setup+finance+Environment.NewLine+customers,connection);
        command.Parameters.Add("@Returned",SqlDbType.Bit).Value=returned;
        command.Parameters.Add("@TotalDebt",SqlDbType.Money).Value=totalDebt;
        BBSoftRepository.AddSearchParameters(command,"");
        foreach(string name in new[]{"RequirePhone","DueOnly"}) command.Parameters.Add("@"+name,SqlDbType.Bit).Value=true;
        foreach(string name in new[]{"MissingPhone","IncludeLegal"}) command.Parameters.Add("@"+name,SqlDbType.Bit).Value=false;
        command.Parameters.Add("@MinDays",SqlDbType.Int).Value=1;
        command.Parameters.Add("@MaxDays",SqlDbType.Int).Value=100;
        command.Parameters.Add("@Take",SqlDbType.Int).Value=2000;
        command.Parameters.Add("@Customer",SqlDbType.NVarChar,50).Value="C1";
        command.Parameters.Add("@Office",SqlDbType.NVarChar,50).Value="";
        command.Parameters.Add("@From",SqlDbType.Date).Value=DBNull.Value;
        command.Parameters.Add("@To",SqlDbType.Date).Value=DBNull.Value;
        await using SqlDataReader reader=await command.ExecuteReaderAsync();
        bool found=false;
        while(await reader.ReadAsync())
        {
            Assert.That(reader.GetInt32(reader.GetOrdinal("DaysOverdue")),Is.GreaterThan(0));
            Guid id=reader.GetGuid(0);
            if(id!=Guid.Parse("11111111-1111-1111-1111-111111111111")) { Assert.That(returned,Is.True,"Fully paid installment must not be overdue");continue; }
            found=true;
            Assert.That(reader.GetDecimal(reader.GetOrdinal("OriginalAmount")),Is.EqualTo(1000m));
            if(returned) Assert.That(reader.IsDBNull(reader.GetOrdinal("RemainingAmount")),Is.True);
            else
            {
                Assert.That(reader.GetDecimal(reader.GetOrdinal("PaidAmount")),Is.EqualTo(350m));
                Assert.That(reader.GetDecimal(reader.GetOrdinal("RemainingAmount")),Is.EqualTo(650m));
                Assert.That(reader.GetInt32(reader.GetOrdinal("DaysOverdue")),Is.EqualTo(10));
            }
        }
        Assert.That(found,Is.True);
        Assert.That(await reader.NextResultAsync(),Is.True);
        Assert.That(await reader.ReadAsync(),Is.EqualTo(!returned));
        if(!returned)
        {
            Assert.That(reader.GetDecimal(reader.GetOrdinal("Debt")),Is.EqualTo(totalDebt));
            Assert.That(reader.GetDecimal(reader.GetOrdinal("OverdueAmount")),Is.EqualTo(650m));
            Assert.That(reader.GetInt32(reader.GetOrdinal("DaysOverdue")),Is.EqualTo(10));
        }
    }
}
