using System.Net;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,Apartment(ApartmentState.STA),NonParallelizable]
public class TemplateTestScreenTests
{
    private static T Find<T>(Form1 form,string name) where T:Control=>(T)form.Controls.Find(name,true).Single();
    private static void Complete(Task task)
    {
        Stopwatch watch=Stopwatch.StartNew();
        while(!task.IsCompleted){if(watch.Elapsed.TotalSeconds>45)Assert.Fail("UI send timed out");UiTestPump.DoEvents();Thread.Sleep(5);}
        task.GetAwaiter().GetResult();UiTestPump.DoEvents();
    }
    [TestCase(false)] [TestCase(true)]
    public void EveryTemplateRendersAndSendsOnlyToTheTestPhoneWithLocalReportsAndNoDatabase(bool rejected)
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftTemplateTests",Guid.NewGuid().ToString("N"));
        var categories=new MessageTemplateStore(Path.Combine(directory,"templates.json"));
        var custom=new CustomTemplateStore(Path.Combine(directory,"custom.json"));
        Complete(custom.SaveAsync([new("Özel ödeme","Ödemeniz {OdemeTutari} {ParaBirimi}")]));
        Assert.That(TemplateTestCatalog.Build(new Dictionary<string,string>(),[new("Hatalı","Geçersiz {AlanYok}")],DateTime.Now)
            .Single(row=>row.Name=="Özel: Hatalı").Valid,Is.False);
        var logs=new SmsLogStore(Path.Combine(directory,"logs"));
        using var handler=new SmsSendServiceTests.ScriptedHandler(_=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(rejected?"Mesaj iletilemedi lutfen tekrar deneyin.":"Mesaj basari ile iletildi.")});
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(handler),logs);
        form.UseTemplateStores(categories,custom);form.ConfirmSmsOverride=_=>true;form.Show();
        form.Ribbon.Items["TemplateTests"].PerformClick();Complete(form.TemplateTestsCompletion);
        Assert.That(Find<TextEdit>(form,"templateTestPhone").Text,Is.EqualTo("05446567243"));
        Find<SimpleButton>(form,"templateTestAll").PerformClick();Find<SimpleButton>(form,"templateTestSend").PerformClick();Complete(form.TemplateTestsCompletion);
        var entries=logs.ReadAsync(null,null).GetAwaiter().GetResult().Entries;
        if(rejected)
        {
            Assert.That(handler.Requests,Has.Count.EqualTo(1));Assert.That(entries.Count(e=>e.Status==SmsLogStatus.Unknown),Is.EqualTo(1));
            Assert.That(entries.Count(e=>e.Status==SmsLogStatus.NotSent),Is.EqualTo(entries.Count-1));return;
        }
        Assert.That(entries.Count,Is.GreaterThan(20));Assert.That(entries.All(e=>e.Phone=="905446567243"&&e.Source=="Test"&&e.Status==SmsLogStatus.Sent),Is.True);
        Assert.That(entries.All(e=>e.PaymentEventId.Length==0&&e.OverdueAmount is null&&e.CustomerCode.Length==0),Is.True,"test samples do not enter real payment/due validation");
        Assert.That(entries.All(e=>e.Message.StartsWith("[TEST - ÖRNEK VERİ]")),Is.True);
        Assert.That(entries.Single(e=>e.PlanName.EndsWith("Özel: Özel ödeme")).Message,Does.Contain("350,00"));
        Assert.That(entries.Any(e=>e.PlanName.Contains("Hatalı")),Is.False);
        Assert.That(handler.Requests.Count,Is.EqualTo(entries.Count));
        using Bitmap image=new(form.Width,form.Height);form.DrawToBitmap(image,new Rectangle(0,0,form.Width,form.Height));
        image.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"template-tests.png"));
        form.Ribbon.Items["PaymentTracking"].PerformClick();Complete(form.PaymentTrackingCompletion);
        Assert.That(Find<LabelControl>(form,"paymentTrackingStatus").Text,Does.Contain("bağlanın"));
        Assert.That(Find<Control>(form,"templateTestsPanel").Visible,Is.False);
    }
}
