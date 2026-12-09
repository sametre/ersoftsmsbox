using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,NonParallelizable,Apartment(ApartmentState.STA)]
public class ErSoftConnectionTests
{
    [Test]
    public void NativeMigrationKeepsPlanIdentityDisabledStateAndPreviousSendRepeatProtection()
    {
        DatabaseSettings database=new("SERVER","ERSoftSMS",PreviousDatabase:"EskiKaynak");
        string oldScope=Form1.AutomationDatabaseScope(database with {Database="EskiKaynak"});
        AutomaticSmsPlan old=new(){Name="Önceki plan",DatabaseScope=oldScope,Template="Merhaba {AdSoyad}",Enabled=false};
        var moved=Form1.RebindLegacyPlans([old],database).Single();
        Assert.That(moved.Id,Is.EqualTo(old.Id));Assert.That(moved.Enabled,Is.False);
        Assert.That(moved.DatabaseScope,Is.EqualTo(Form1.AutomationDatabaseScope(database)));
        SmsLogEntry sent=new(Guid.NewGuid(),DateTime.Now,"batch","Eyfelsoft","C1","Test","01","Merkez","905321234567","Merhaba",SmsLogStatus.Sent,"OK",Scope:oldScope,PlanId:old.Id);
        var normalized=Form1.NormalizeLegacyAutomationHistory([sent],database);
        Assert.That(normalized.Single().Scope,Is.EqualTo(moved.DatabaseScope));Assert.That(sent.Scope,Is.EqualTo(oldScope));
        Assert.That(Form1.RebindLegacyPlans([moved],database).Single(),Is.EqualTo(moved));
    }
    [Test]
    public async Task NewWindowsProfileIsEncryptedAndSqlCredentialsAreNotPersisted()
    {
        string path=Path.Combine(Path.GetTempPath(),"ERSoftConnectionTests",Guid.NewGuid().ToString("N"),"database.dat");
        DatabaseSettingsStore store=new(path);
        var defaults=await store.LoadAsync(CancellationToken.None);
        Assert.That(defaults.Database,Is.EqualTo("ERSoftSMS"));Assert.That(defaults.WindowsAuthentication,Is.True);
        await store.SaveAsync(defaults with {Server="TEST-SERVER",UserName="unused",Password="must-not-be-saved"},CancellationToken.None);
        Assert.That(Encoding.UTF8.GetString(File.ReadAllBytes(path)),Does.Not.Contain("TEST-SERVER").And.Not.Contain("must-not-be-saved"));
        var loaded=await store.LoadAsync(CancellationToken.None);
        Assert.That(loaded.Server,Is.EqualTo("TEST-SERVER"));Assert.That(loaded.UserName,Is.Empty);Assert.That(loaded.Password,Is.Empty);
        byte[] legacy=JsonSerializer.SerializeToUtf8Bytes(new DatabaseSettings("OLD-SERVER","EskiKaynak","old-user","old-secret",false));
        File.WriteAllBytes(path,ProtectedData.Protect(legacy,null,DataProtectionScope.CurrentUser));
        var migrated=await store.LoadAsync(CancellationToken.None);
        Assert.That(migrated.Server,Is.EqualTo("OLD-SERVER"));Assert.That(migrated.Database,Is.EqualTo("ERSoftSMS"));
        Assert.That(migrated.WindowsAuthentication,Is.True);Assert.That(migrated.Password,Is.Empty);
        File.Delete(path);
    }
    [Test]
    public void DatabasePageOffersNativeSetupAndWindowsAuthenticationByDefault()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftConnectionUi",Guid.NewGuid().ToString("N"));
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient());
        form.UseDatabaseStore(new DatabaseSettingsStore(Path.Combine(directory,"database.dat")));
        form.Show();form.Ribbon.Items["DatabaseSettings"].PerformClick();UiTestPump.DoEvents();
        T Find<T>(string name) where T:System.Windows.Forms.Control=>(T)form.Controls.Find(name,true).Single();
        Assert.That(Find<TextEdit>("DatabaseName").Text,Is.EqualTo("ERSoftSMS"));
        Assert.That(Find<CheckEdit>("DatabaseAuthentication").Checked,Is.True);
        Assert.That(Find<SimpleButton>("databaseAutoSetup").Text,Is.EqualTo("Veritabanını Otomatik Ayarla"));
        Assert.That(Find<TextEdit>("DatabasePassword").Enabled,Is.False);
        using System.Drawing.Bitmap bitmap=new(form.Width,form.Height);
        form.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,form.Width,form.Height));
        bitmap.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"ersoft-database-setup.png"));
    }
}
