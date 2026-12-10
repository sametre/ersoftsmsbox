using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using ERSoftSMSBox.Updates;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,Apartment(ApartmentState.STA),NonParallelizable]
public class AutomaticUpdateTests
{
    private string directory="";
    private DateTime now;
    private int checks,downloads,applied;
    private static T Find<T>(Control root,string name) where T:Control=>(T)root.Controls.Find(name,true).Single();
    private static void Complete(Task task)
    {
        Stopwatch timer=Stopwatch.StartNew();
        while (!task.IsCompleted) { if(timer.Elapsed.TotalSeconds>15) Assert.Fail("Update operation timed out"); UiTestPump.DoEvents(); Thread.Sleep(5); }
        task.GetAwaiter().GetResult(); UiTestPump.DoEvents();
    }
    [SetUp] public void Setup() { directory=Path.Combine(Path.GetTempPath(),"ERSoftAutoUpdateTests",Guid.NewGuid().ToString("N")); now=new DateTime(2026,12,8,15,0,0,DateTimeKind.Utc); checks=downloads=applied=0; }
    private Form1 Open()
    {
        Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),new SmsLogStore(Path.Combine(directory,"log")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory,"templates.json")),new CustomTemplateStore(Path.Combine(directory,"custom.json")));
        form.UpdateClock=()=>now;
        form.UpdateCheckOverride=_=> { checks++; return Task.FromResult<VersionInfo?>(new("99.0.0","","Test notes",0)); };
        form.UpdateDownloadOverride=(path,_,progress,_)=> { downloads++; File.WriteAllText(path,"verified test download"); progress.Report(100); return Task.FromResult(new string('A',64)); };
        form.UpdateApplyOverride=(_,_,_)=> { applied++; return Task.CompletedTask; };
        form.ConfirmSmsOverride=_=>throw new AssertionException("Automatic updates must not ask for SMS confirmation");
        form.Show(); Complete(form.TemplatesCompletion);
        return form;
    }
    [Test] public void NewReleaseNotifiesDownloadsAndAppliesOnceAfterCountdownWithoutConfirmation()
    {
        using Form1 form=Open(); Complete(form.CheckAndDownloadUpdateAsync());
        Assert.That(form.UpdateRestartPending,Is.True);
        UpdateNotificationForm notice=Application.OpenForms.OfType<UpdateNotificationForm>().Single();
        Assert.That(Find<LabelControl>(notice,"updateNotificationTitle").Text,Does.Contain("Güncelleme var").And.Contain("99.0.0"));
        using(System.Drawing.Bitmap bitmap=new(notice.Width,notice.Height))
        {
            notice.DrawToBitmap(bitmap,new System.Drawing.Rectangle(0,0,notice.Width,notice.Height));
            bitmap.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"automatic-update-notice.png"));
        }
        form.Ribbon.Items["BulkSms"].PerformClick(); // Navigation must not cancel the background download/install.
        now=now.AddSeconds(14); Complete(form.AutomaticUpdateTickAsync()); Assert.That(applied,Is.Zero);
        now=now.AddSeconds(2); Complete(form.AutomaticUpdateTickAsync()); Complete(form.AutomaticUpdateTickAsync());
        Assert.That(applied,Is.EqualTo(1)); Assert.That(checks,Is.EqualTo(1)); Assert.That(downloads,Is.EqualTo(1));
    }
    [Test] public void ExistingSmsFinishesBeforeRestartAndNewSmsTestsAreBlocked()
    {
        using Form1 form=Open(); FieldInfo sending=typeof(Form1).GetField("smsSending",BindingFlags.Instance|BindingFlags.NonPublic)!;
        sending.SetValue(form,true); Complete(form.CheckAndDownloadUpdateAsync()); now=now.AddMinutes(2);
        Complete(form.AutomaticUpdateTickAsync()); Assert.That(applied,Is.Zero);
        Assert.That(Find<SimpleButton>(form,"apiTestSend").Enabled,Is.False);
        sending.SetValue(form,false); Complete(form.AutomaticUpdateTickAsync()); now=now.AddSeconds(16); Complete(form.AutomaticUpdateTickAsync());
        Assert.That(applied,Is.EqualTo(1));
    }
    [Test] public void DirtySettingsWaitUntilSavedRatherThanLosingEdits()
    {
        using Form1 form=Open(); FieldInfo dirty=typeof(Form1).GetField("apiSettingsDirty",BindingFlags.Instance|BindingFlags.NonPublic)!;
        dirty.SetValue(form,true); Complete(form.CheckAndDownloadUpdateAsync()); now=now.AddMinutes(1); Complete(form.AutomaticUpdateTickAsync());
        Assert.That(applied,Is.Zero); Assert.That(Find<LabelControl>(form,"updateStatus").Text,Does.Contain("Kaydedilmemiş"));
        dirty.SetValue(form,false); Complete(form.AutomaticUpdateTickAsync()); now=now.AddSeconds(16); Complete(form.AutomaticUpdateTickAsync()); Assert.That(applied,Is.EqualTo(1));
    }
    [Test] public void FailedOrUnverifiedDownloadLeavesAppRunningAndRetriesAfterFiveMinutes()
    {
        using Form1 form=Open(); form.UpdateDownloadOverride=(_,_,_,_)=>throw new InvalidDataException("checksum failed");
        Complete(form.CheckAndDownloadUpdateAsync()); Assert.That(form.UpdateRestartPending,Is.False); Assert.That(form.Enabled,Is.True);
        now=now.AddMinutes(4); Complete(form.AutomaticUpdateTickAsync()); Assert.That(checks,Is.EqualTo(1));
        now=now.AddMinutes(2); Complete(form.AutomaticUpdateTickAsync()); Assert.That(checks,Is.EqualTo(2)); Assert.That(applied,Is.Zero);
    }
    [Test] public void UnsavedAutomaticMessageWindowDefersRestart()
    {
        using Form1 form = Open();
        form.Ribbon.Items["AutomaticMessages"].PerformClick();
        AutomaticMessagesForm dialog = form.OwnedForms.OfType<AutomaticMessagesForm>().Single();
        Stopwatch timer = Stopwatch.StartNew();
        while (!Find<Button>(dialog, "automationSave").Enabled)
        {
            if (timer.Elapsed.TotalSeconds > 10) Assert.Fail("Automatic message settings did not load");
            UiTestPump.DoEvents(); Thread.Sleep(5);
        }
        Find<TextBox>(dialog, "automationCampaignText").Text = "Yeni kampanya metni";
        Complete(form.CheckAndDownloadUpdateAsync()); now = now.AddMinutes(1);
        Complete(form.AutomaticUpdateTickAsync()); Assert.That(applied, Is.Zero);
        Assert.That(Find<LabelControl>(form, "updateStatus").Text, Does.Contain("Kaydedilmemiş"));
        dialog.Dispose(); Complete(form.AutomaticUpdateTickAsync()); now = now.AddSeconds(16);
        Complete(form.AutomaticUpdateTickAsync()); Assert.That(applied, Is.EqualTo(1));
    }
    [Test] public void PostponeResumesAppAndWaitsFifteenMinutes()
    {
        using Form1 form=Open(); Complete(form.CheckAndDownloadUpdateAsync());
        Find<SimpleButton>(Application.OpenForms.OfType<UpdateNotificationForm>().Single(),"updateNotificationLater").PerformClick();
        Assert.That(form.UpdateRestartPending,Is.False); now=now.AddMinutes(14); Complete(form.AutomaticUpdateTickAsync()); Assert.That(checks,Is.EqualTo(1));
        now=now.AddMinutes(2); Complete(form.AutomaticUpdateTickAsync()); Assert.That(checks,Is.EqualTo(2));
    }
    [Test] public void CurrentVersionNeverDownloadsOrRestarts()
    {
        using Form1 form=Open(); form.UpdateCheckOverride=_=>Task.FromResult<VersionInfo?>(new(AppVersion.Current,"","",0));
        Complete(form.CheckAndDownloadUpdateAsync()); Assert.That(downloads,Is.Zero); Assert.That(applied,Is.Zero);
    }
    [Test] public void MessageDraftsAreEncryptedAndRestoredAfterUpdate()
    {
        using(Form1 original=Open())
        {
            Find<MemoEdit>(original,"BulkSmsMessage").Text="Saklanacak mesaj ğüşi";
            Find<TextEdit>(original,"NewSmsManualPhone").Text="05321234567";
            Complete(original.SaveUpdateDraftsAsync(AppVersion.Current));
            Assert.That(System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory,"update-drafts.dat"))),Does.Not.Contain("Saklanacak"));
        }
        using Form1 restored=Open(); Complete(restored.RestoreUpdateDraftsAsync());
        Assert.That(Find<MemoEdit>(restored,"BulkSmsMessage").Text,Is.EqualTo("Saklanacak mesaj ğüşi"));
        Assert.That(Find<TextEdit>(restored,"NewSmsManualPhone").Text,Is.EqualTo("05321234567"));
    }
}
