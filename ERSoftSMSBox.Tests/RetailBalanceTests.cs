using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,NonParallelizable]
public class RetailBalanceTests
{
    [Test]
    public async Task ArabayatagiUsesTheInstallmentsPolicyOfficeAndKeepsThe82MillionTotal()
    {
        await using SqlDatabaseFixture db=new();await db.Start();
        await db.Execute($"""
            DELETE [{db.Source}].dbo.RetailInstallments;
            INSERT [{db.Source}].dbo.cdOffice VALUES(1,N'ARB',0,GETDATE()),(1,N'ODN',0,GETDATE());
            INSERT [{db.Source}].dbo.cdOfficeDesc VALUES(N'ARB',N'TR',N'Arabayatağı'),(N'ODN',N'TR',N'Diğer Ofis');
            ALTER TABLE [{db.Source}].dbo.RetailInstallments ADD PolicyCompanyCode numeric(4,0) NULL,PolicyOfficeCode nvarchar(5) NULL;
            """);
        await db.Execute($"""
            INSERT [{db.Source}].dbo.RetailInstallments(CurrAccTypeCode,CurrAccCode,CompanyCode,OfficeCode,DocumentDate,RemainingAmount,PolicyCompanyCode,PolicyOfficeCode)
            VALUES(4,N'C1',2,N'01',GETDATE(),60000000,1,N'ARB'),(4,N'C1',3,N'01',GETDATE(),22000000,1,N'ODN');
            """);
        ErSoftRepository repository=new(new SmsLogStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))));
        await repository.SynchronizeAsync(db.Settings,default,true);
        await ErSoftDatabaseSetup.UpgradeAsync(db.Settings,default,true);
        var offices=await repository.ReadOfficesAsync(db.Settings,default);
        Assert.That(offices.Sum(row=>row.TotalDebt),Is.EqualTo(82000000m));
        Assert.That(offices.Single(row=>row.OfficeCode=="ARB").TotalDebt,Is.EqualTo(60000000m));
        Assert.That(offices.Single(row=>row.OfficeCode=="ARB").OfficeDescription,Is.EqualTo("Arabayatağı"));
        Assert.That(offices.Single(row=>row.OfficeCode=="ODN").TotalDebt,Is.EqualTo(22000000m));
        Assert.That(offices.Single(row=>row.OfficeCode=="01").TotalDebt,Is.Zero,"card office must not receive another office's installments");
    }

    [Test]
    public async Task RemainingInstallmentsAre82MillionEvenWhenNetBalanceIs48Million()
    {
        await using SqlDatabaseFixture db = new(); await db.Start();
        await db.Execute($"""
            DELETE [{db.Source}].dbo.RetailInstallments;
            INSERT [{db.Source}].dbo.RetailInstallments VALUES
                (4,N'C1',2,N'01',CONVERT(date,GETDATE()),50000000),
                (4,N'C1',3,N'02',CONVERT(date,GETDATE()),32000000),
                (4,N'C1',1,N'01',CONVERT(date,GETDATE()),-100),
                (4,N'C1',1,N'01',DATEADD(day,1,GETDATE()),999999),
                (1,N'VENDOR',1,N'01',CONVERT(date,GETDATE()),999999),
                (4,N'MISSING',1,N'01',CONVERT(date,GETDATE()),999999);
            INSERT [{db.Source}].dbo.CurrAccCredits VALUES(4,N'C1',3,N'02',CONVERT(date,GETDATE()),-34000000);
            UPDATE [{db.Source}].dbo.trCurrAccBookCurrency SET Debit=48000000,Credit=0;
            """);
        ErSoftRepository repository = new(new SmsLogStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))));
        await repository.RefreshFinanceAsync(db.Settings,default,true);
        var customers = await repository.ReadCustomersAsync(db.Settings,new("","",MessageCategory.Find("AllCustomers"),false,db.Source,IncludeBlocked:true),default,true);
        SmsRecipient customer = customers.Items.Single(row=>row.CustomerCode=="C1");
        Assert.That(customer.RemainingInstallment,Is.EqualTo(82000000m));
        Assert.That(customer.DisplayDebt,Is.EqualTo(82000000m));
        Assert.That(customer.Debt,Is.EqualTo(48000000m));
        Assert.That(customer.DisplayAdvance,Is.EqualTo(34000000m));
        Assert.That(SmsDraftService.Render(customer with{UseOverdueAmount=false},"{Borc}"),Is.EqualTo("82.000.000,00"));
        Assert.That((await repository.ReadOfficesAsync(db.Settings,default)).Sum(office=>office.TotalDebt),Is.EqualTo(82000000m));
        Assert.That(await repository.ReadCurrentBalanceAsync(db.Settings,"C1",default),Is.EqualTo(48000000m));
        Assert.That(await db.Scalar("SELECT SchemaVersion FROM app.SchemaInfo WHERE Id=1"),Is.EqualTo(33));
        await ErSoftDatabaseSetup.UpgradeAsync(db.Settings,default);
        Assert.That(await db.Scalar("SELECT RemainingInstallment FROM app.CustomerFinance WHERE CurrAccCode=N'C1'"),Is.EqualTo(82000000m));
    }

    [Test]
    public async Task BlockedOfficesCustomersAndCustomersWithoutAnOfficeMasterAreIncludedOnce()
    {
        await using SqlDatabaseFixture db = new(); await db.Start();
        await db.Execute($"""
            INSERT [{db.Source}].dbo.cdOffice VALUES(1,N'03',1,GETDATE());
            INSERT [{db.Source}].dbo.cdCurrAcc VALUES
                (1,4,N'C3',N'99',1,N'Ofissiz',N'TRY',0,1,GETDATE()),
                (1,4,N'C4',N'03',1,N'Kapali ofis',N'TRY',0,1,GETDATE());
            INSERT [{db.Source}].dbo.RetailInstallments VALUES
                (4,N'C2',1,N'01',GETDATE(),20),(4,N'C3',1,N'99',GETDATE(),30),(4,N'C4',1,N'03',GETDATE(),40);
            INSERT [{db.Source}].dbo.CurrAccCredits VALUES(4,N'C2',1,N'01',GETDATE(),-150);
            """);
        ErSoftRepository repository = new(new SmsLogStore(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))));
        await repository.SynchronizeAsync(db.Settings,default,true);
        await repository.RefreshFinanceAsync(db.Settings,default,true);
        var offices = await repository.ReadOfficesAsync(db.Settings,default);
        Assert.That(offices.Select(office=>office.OfficeCode),Is.EquivalentTo(new[]{"01","03","99"}));
        Assert.That(offices.Sum(office=>office.CustomerCount),Is.EqualTo(4));
        Assert.That(offices.Sum(office=>office.TotalDebt),Is.EqualTo(4740m));
        var page = await repository.ReadCustomerPageAsync(db.Settings,new("","",MessageCategory.Find("AllCustomers"),false,db.Source,IncludeBlocked:true),new(1,int.MaxValue),default);
        Assert.That(page.TotalCount,Is.EqualTo(4));
        SmsRecipient blocked = page.Items.Single(row=>row.CustomerCode=="C2");
        Assert.That(blocked.DisplayDebt,Is.EqualTo(20m));
        Assert.That(blocked.Debt,Is.EqualTo(-130m));
        Assert.That(blocked.Phone,Is.Empty,"displaying a blocked customer must not make their phone eligible for SMS");
        Assert.That(page.Items.Sum(row=>row.DisplayDebt),Is.EqualTo(offices.Sum(row=>row.TotalDebt)));
    }

    [Test]
    public void NegativeBalancesAreNeverShownAsDebtOrConvertedIntoCampaignEligibility()
    {
        SmsRecipient credit = CampaignTests.Eligible() with { Debt=-150,RemainingInstallment=0,Advance=-150 };
        Assert.That(credit.DisplayDebt,Is.Zero);
        Assert.That(credit.DisplayAdvance,Is.EqualTo(150));
        Assert.That(credit.CampaignEligible,Is.False);
        Assert.That((credit with{Debt=0,RemainingInstallment=100,Advance=-100}).CampaignEligible,Is.False);
        Assert.That(SmsDraftService.Render(credit,"{Borc}"),Is.EqualTo("0,00"));
        Assert.That((credit with{BalanceVerified=false}).DisplayDebt,Is.Null);
    }
}
