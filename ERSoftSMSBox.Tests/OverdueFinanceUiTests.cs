using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;
using NUnit.Framework;

namespace ERSoftSMSBox.Tests;

[TestFixture,Apartment(ApartmentState.STA),NonParallelizable]
public class OverdueFinanceUiTests
{
    private static T Find<T>(Control root,string name) where T:Control=>(T)root.Controls.Find(name,true).Single();
    [Test] public void OverdueViewShowsInstallmentPaymentAndRemainingWithoutTotalBalance()
    {
        string directory=Path.Combine(Path.GetTempPath(),"ERSoftOverdueUi",Guid.NewGuid().ToString("N"));
        using Form1 form=new(new EyfelSoftProvider(directory),new HttpClient(),new SmsLogStore(Path.Combine(directory,"log")));
        form.UseTemplateStores(new MessageTemplateStore(Path.Combine(directory,"templates.json")),new CustomTemplateStore(Path.Combine(directory,"custom.json")));
        form.UseAutomaticDatabase(new("test","BBSoft"));
        form.AutomaticCustomerReader=(_,_,_)=>Task.FromResult(new Page<SmsRecipient>([new("C1","Test müşteri","01","Merkez","05321234567",5000,null)],false));
        form.FinanceInstallmentReader=(_,_,filter,_)=>
        {
            Assert.That(filter.From,Is.Null); Assert.That(filter.To,Is.Null);
            return Task.FromResult(new Page<OverdueInstallment>([new(Guid.NewGuid(),DateTime.Today.AddDays(-30),"C1","01","D1","Taksit",DateTime.Today.AddDays(-10),10,"TRY",1000,350,650)],false));
        };
        form.Show(); form.Ribbon.Items["AccountMovements"].PerformClick();
        Find<TextEdit>(form,"financeDatabase").Text="NebimV3";
        Find<ComboBoxEdit>(form,"financeKind").SelectedIndex=2;
        Find<SimpleButton>(form,"financeList").PerformClick();
        Stopwatch timer=Stopwatch.StartNew();
        while(!form.FinanceCompletion.IsCompleted) {if(timer.Elapsed.TotalSeconds>15) Assert.Fail("Finance timed out");UiTestPump.DoEvents();Thread.Sleep(5);}
        form.FinanceCompletion.GetAwaiter().GetResult(); UiTestPump.DoEvents();
        GridView view=(GridView)Find<GridControl>(form,"financeGrid").MainView;
        Assert.That(view.DataRowCount,Is.EqualTo(1));
        FinanceDisplayRow row=(FinanceDisplayRow)view.GetRow(0);
        Assert.That(row.OverdueAmount,Is.EqualTo(650)); Assert.That(row.InstallmentAmount,Is.EqualTo(1000)); Assert.That(row.CollectedAmount,Is.EqualTo(350));
        Assert.That(view.Columns[nameof(FinanceDisplayRow.Debit)].Visible,Is.False);
        Assert.That(view.Columns[nameof(FinanceDisplayRow.OverdueAmount)].Visible,Is.True);
        Assert.That(Find<SimpleButton>(form,"financeReminder").Visible,Is.True);
        using Bitmap bitmap=new(form.Width,form.Height); form.DrawToBitmap(bitmap,new Rectangle(0,0,form.Width,form.Height));
        bitmap.Save(Path.Combine(TestContext.CurrentContext.TestDirectory,"overdue-installments.png"));
    }
}
