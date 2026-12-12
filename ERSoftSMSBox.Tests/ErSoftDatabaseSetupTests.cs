using System.Text.RegularExpressions;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,NonParallelizable]
public class ErSoftDatabaseSetupTests
{
    private static string Root
    {
        get
        {
            for(DirectoryInfo? path=new(Directory.GetCurrentDirectory());path is not null;path=path.Parent)
                if(File.Exists(Path.Combine(path.FullName,"ERSoftSMSBox.csproj"))) return path.FullName;
            throw new DirectoryNotFoundException("Repository root not found");
        }
    }
    [TestCase("ERSoftSMS-Kurulum.sql")]
    [TestCase("ERSoftSMS-Otomatik-Senkronizasyon.sql")]
    [TestCase("ERSoftSMS-Hizli-Veri.sql")]
    [TestCase("ERSoftSMS-Senkronizasyon.sql")]
    public void DeploymentScriptHasValidSqlSyntax(string file)
    {
        new TSql160Parser(true).Parse(new StringReader(File.ReadAllText(Path.Combine(Root,"docs",file))),out var errors);
        Assert.That(errors,Is.Empty,string.Join(Environment.NewLine,errors.Select(e=>$"{e.Line}: {e.Message}")));
    }
    [Test]
    public void StandalonePowerShellContainsTheExactReviewedSqlFiles()
    {
        string script=File.ReadAllText(Path.Combine(Root,"ERSoftSMS-Kur.ps1"));
        foreach(var payload in new[]{(Variable:"setupSql",File:"ERSoftSMS-Kurulum.sql"),(Variable:"scheduleSql",File:"ERSoftSMS-Otomatik-Senkronizasyon.sql"),
            (Variable:"fastSql",File:"ERSoftSMS-Hizli-Veri.sql"),(Variable:"syncSql",File:"ERSoftSMS-Senkronizasyon.sql")})
        {
            Match match=Regex.Match(script,@"^\$"+payload.Variable+@" = @'\r?\n(.*?)\r?\n'@",RegexOptions.Multiline|RegexOptions.Singleline);
            Assert.That(match.Success,Is.True,payload.Variable);
            Assert.That(match.Groups[1].Value.ReplaceLineEndings("\n").TrimEnd(),
                Is.EqualTo(File.ReadAllText(Path.Combine(Root,"docs",payload.File)).ReplaceLineEndings("\n").TrimEnd()));
        }
    }
    [Test]
    public async Task NativeWindowsPowerShellInstallsRerunsVerifiesAndStopsBeforeCreatingTargetWhenSourceIsMissing()
    {
        string? connectionString=Environment.GetEnvironmentVariable("ERSOFT_TEST_SQL_CONNECTION");
        if(string.IsNullOrWhiteSpace(connectionString)) Assert.Ignore("Set ERSOFT_TEST_SQL_CONNECTION for isolated test databases.");
        SqlConnectionStringBuilder builder=new(connectionString);
        if(!builder.IntegratedSecurity) Assert.Ignore("Native Windows-auth installer fixture requires integrated SQL authentication.");
        string suffix=Guid.NewGuid().ToString("N"),source="EVDUNYASI_PSFixture_"+suffix,target="ERSoftSMS_PSFixture_"+suffix,
            missingSource="EVDUNYASI_Missing_"+suffix,missingTarget="ERSoftSMS_Missing_"+suffix;
        await using SqlConnection connection=new(new SqlConnectionStringBuilder(connectionString){InitialCatalog="master"}.ConnectionString);
        await connection.OpenAsync();
        async Task Execute(string sql) { using SqlCommand command=new(sql,connection){CommandTimeout=60};await command.ExecuteNonQueryAsync(); }
        async Task<object?> Scalar(string sql) { using SqlCommand command=new(sql,connection){CommandTimeout=60};return await command.ExecuteScalarAsync(); }
        async Task<(int ExitCode,string Output)> Run(string from,string to,bool verify=false)
        {
            ProcessStartInfo start=new("powershell.exe"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string argument in new[]{"-NoProfile","-NonInteractive","-ExecutionPolicy","Bypass","-File",Path.Combine(Root,"ERSoftSMS-Kur.ps1"),
                "-ServerInstance",builder.DataSource,"-SourceDatabase",from,"-TargetDatabase",to,"-TrustServerCertificate"}) start.ArgumentList.Add(argument);
            if(verify) start.ArgumentList.Add("-VerifyOnly");
            using Process process=Process.Start(start)!;
            Task<string> output=process.StandardOutput.ReadToEndAsync(),error=process.StandardError.ReadToEndAsync();
            using CancellationTokenSource timeout=new(TimeSpan.FromSeconds(90));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch { if(!process.HasExited)process.Kill(true); throw; }
            return(process.ExitCode,await output+Environment.NewLine+await error);
        }
        try
        {
            await Execute($"CREATE DATABASE [{source}] COLLATE Latin1_General_100_CS_AS;");
            await Execute($"USE [{source}]; "+File.ReadAllText(Path.Combine(Root,"ERSoftSMSBox.Tests","Fixtures","ERSoftSMS-Kaynak.sql")));
            var first=await Run(source,target); Assert.That(first.ExitCode,Is.Zero,first.Output);
            Assert.That(first.Output,Does.Contain("BASARILI:").And.Contain("Succeeded"));
            Assert.That(await Scalar($"SELECT COUNT(*) FROM [{target}].app.Customer"),Is.EqualTo(2));
            Assert.That(await Scalar($"SELECT RemainingAmount FROM [{target}].dbo.vOverdueInstallments"),Is.EqualTo(650m));
            var check=await Run(source,target,true); Assert.That(check.ExitCode,Is.Zero,check.Output);
            Assert.That(await Scalar($"SELECT COUNT(*) FROM [{target}].app.SynchronizationRun"),Is.EqualTo(1),"verify mode must not synchronize");
            var again=await Run(source,target);Assert.That(again.ExitCode,Is.Zero,again.Output);
            Assert.That(await Scalar($"SELECT COUNT(*) FROM [{target}].app.Customer"),Is.EqualTo(2));
            Assert.That(await Scalar($"SELECT COUNT(*) FROM [{target}].app.SynchronizationRun"),Is.EqualTo(2));
            var missing=await Run(missingSource,missingTarget);Assert.That(missing.ExitCode,Is.EqualTo(1),missing.Output);
            Assert.That(await Scalar($"SELECT DB_ID(N'{missingTarget}')"),Is.EqualTo(DBNull.Value));
            Assert.That(await Scalar($"SELECT COUNT(*) FROM [{source}].dbo.cdCurrAcc"),Is.EqualTo(3),"source records remain intact");
        }
        finally
        {
            await Execute("USE [master];");
            foreach(string database in new[]{target,source,missingTarget})
            {
                if(!Regex.IsMatch(database,@"\A(?:EVDUNYASI|ERSoftSMS)_(?:PSFixture|Missing)_[0-9a-f]{32}\z"))throw new InvalidOperationException("Invalid test cleanup database");
                await Execute($"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END;");
            }
        }
    }
    [Test]
    public async Task RealSqlSetupIsIdempotentSyncPreservesHistoryAndFinancialViewsReadNewPaymentsImmediately()
    {
        string? connectionString=Environment.GetEnvironmentVariable("ERSOFT_TEST_SQL_CONNECTION");
        if(string.IsNullOrWhiteSpace(connectionString)) Assert.Ignore("Set ERSOFT_TEST_SQL_CONNECTION for isolated test databases.");
        string suffix=Guid.NewGuid().ToString("N"),source="EVDUNYASI_Fixture_Source_"+suffix,target="ERSoftSMS_Fixture_Target_"+suffix;
        await using SqlConnection connection=new(new SqlConnectionStringBuilder(connectionString){InitialCatalog="master"}.ConnectionString);
        await connection.OpenAsync();
        async Task Execute(string sql)
        {
            using SqlCommand command=new(sql,connection){CommandTimeout=60}; await command.ExecuteNonQueryAsync();
        }
        async Task<object?> Scalar(string sql)
        {
            using SqlCommand command=new(sql,connection){CommandTimeout=60}; return await command.ExecuteScalarAsync();
        }
        async Task Setup()
        {
            await ErSoftDatabaseSetup.SetupAsync(new DatabaseSettings(new SqlConnectionStringBuilder(connectionString).DataSource,target),source,CancellationToken.None);
            await Execute($"USE [{target}];");
        }
        try
        {
            await Execute($"CREATE DATABASE [{source}] COLLATE Latin1_General_100_CS_AS;");
            await Execute($"USE [{source}]; "+File.ReadAllText(Path.Combine(Root,"ERSoftSMSBox.Tests","Fixtures","ERSoftSMS-Kaynak.sql")));
            await Setup();
            ErSoftRepository native=new(new SmsLogStore(Path.Combine(Path.GetTempPath(),"ERSoftNativeLogs",suffix)));
            DatabaseSettings settings=new(new SqlConnectionStringBuilder(connectionString).DataSource,target);
            var screen=await native.ReadScreenSettingsAsync(settings,CancellationToken.None);
            await native.RefreshCollectionStateAsync(settings,CancellationToken.None);
            await native.RefreshFinanceAsync(settings,CancellationToken.None,true);
            Assert.That(screen.NebimDatabase,Is.EqualTo(target));
            Assert.That(await Scalar("SELECT OBJECT_ID(N'dbo.EkranTanimlama')"),Is.EqualTo(DBNull.Value),"native connection must not require unrelated source tables");
            var offices=await native.ReadOfficesAsync(settings,CancellationToken.None);
            Assert.That(offices.Single().CustomerCount,Is.EqualTo(2),"office totals include blocked customers as well as SMS recipients");
            Assert.That(offices.Single().TotalDebt,Is.EqualTo(4650));
            var all=await native.ReadCustomerPageAsync(settings,new("","",MessageCategory.Find("AllCustomers"),false,target),new(1,50),CancellationToken.None);
            Assert.That(all.TotalCount,Is.EqualTo(1));Assert.That(all.Items.Single().Debt,Is.EqualTo(4650));
            Assert.That(all.Items.Single().LastPaymentDate,Is.EqualTo(DateTime.Today),"customer's collection in a different company must remain visible");
            var due=await native.ReadCustomersAsync(settings,new("","",MessageCategory.Find("Overdue"),true,target),CancellationToken.None,true);
            Assert.That(due.Items.Single().OverdueAmount,Is.EqualTo(650));
            Assert.That(SmsDraftService.Render(due.Items.Single(),"{Borc}"),Is.EqualTo("650,00"));
            Assert.That((await native.ReadPhonesAsync(settings,"","",CancellationToken.None)).Items.Single().Phone,Is.EqualTo("905321234567"));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.Customer"),Is.EqualTo(2));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.CustomerCommunication"),Is.EqualTo(5));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.vSmsRecipients"),Is.EqualTo(1),"duplicate phones, contact phone, blocked customer and unconfirmed phone must not become recipients");
            Assert.That(await Scalar("SELECT CommunicationID FROM app.vSmsRecipients"),Is.EqualTo(Guid.Parse("11111111-1111-1111-1111-111111111111")));
            Assert.That(await Scalar("SELECT BirthDate FROM app.Customer WHERE CurrAccCode=N'C1'"),Is.EqualTo(new DateTime(1990,1,1)));
            Assert.That(await Scalar("SELECT CanSendAdvert FROM app.CommunicationPermission"),Is.False,"source permission retained");
            Assert.That(await Scalar("SELECT RemainingAmount FROM dbo.vOverdueInstallments"),Is.EqualTo(650m));
            Assert.That(await Scalar("SELECT OverdueAmount FROM dbo.vOverdueCustomerSummary"),Is.EqualTo(650m));
            await Setup();
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.Customer"),Is.EqualTo(2));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.SynchronizationRun WHERE Status=N'Succeeded'"),Is.EqualTo(2));
            // New collection is visible immediately, without synchronizing any cached table.
            await Execute($"UPDATE [{source}].dbo.trPaymentLineCurrency SET Payment=1000 WHERE CurrencyCode=N'TRY';");
            Assert.That(await Scalar("SELECT COUNT(*) FROM dbo.vOverdueInstallments"),Is.EqualTo(0));
            await Execute($"UPDATE [{source}].dbo.trPaymentLineCurrency SET Payment=350 WHERE CurrencyCode=N'TRY'; INSERT [{source}].dbo.tpPaymentReturn SELECT PaymentHeaderID,NEWID() FROM [{source}].dbo.trPaymentHeader;");
            Assert.That(await Scalar("SELECT RemainingAmount FROM dbo.vOverdueInstallments"),Is.EqualTo(DBNull.Value),"return cannot be mistaken for a new collectible amount");
            // Invalid source keys fail before changing any cached customer data.
            await Execute($"INSERT [{source}].dbo.cdCurrAcc SELECT * FROM [{source}].dbo.cdCurrAcc WHERE CurrAccCode=N'C1';");
            Assert.ThrowsAsync<SqlException>(async()=>await Execute("EXEC app.usp_SyncFromEvDunyasi"));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.Customer"),Is.EqualTo(2));
            Assert.That(await Scalar("SELECT TOP(1) Status FROM app.SynchronizationRun ORDER BY RunID DESC"),Is.EqualTo("Failed"));
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.vSmsRecipients"),Is.EqualTo(0),"failed synchronization must not expose older recipients as fresh");
            await Execute($"DELETE TOP(1) FROM [{source}].dbo.cdCurrAcc WHERE CurrAccCode=N'C1'; DELETE [{source}].dbo.prCurrAccCommunication WHERE CommunicationID='11111111-1111-1111-1111-111111111111'; EXEC app.usp_SyncFromEvDunyasi;");
            Assert.That(await Scalar("SELECT IsPresent FROM app.CustomerCommunication WHERE CommunicationID='11111111-1111-1111-1111-111111111111'"),Is.False);
            Assert.That(await Scalar("SELECT IsPresent FROM app.CommunicationPermission"),Is.False);
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.vSmsRecipients"),Is.EqualTo(1),"remaining duplicate becomes selected after deleted default is disabled");
            await Execute("UPDATE app.SynchronizationRun SET CompletedAt=DATEADD(minute,-10,SYSUTCDATETIME()) WHERE Status=N'Succeeded';");
            Assert.That(await Scalar("SELECT COUNT(*) FROM app.vSmsRecipients"),Is.EqualTo(0),"stale cache is excluded");
        }
        finally
        {
            await Execute("USE [master];");
            foreach(string database in new[]{target,source})
            {
                if(!Regex.IsMatch(database,@"\A(?:EVDUNYASI_Fixture_Source_|ERSoftSMS_Fixture_Target_)[0-9a-f]{32}\z")) throw new InvalidOperationException("Invalid cleanup database");
                await Execute($"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END;");
            }
        }
    }
}
