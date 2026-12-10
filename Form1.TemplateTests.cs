using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl templateTestsPanel=new(){Name="templateTestsPanel",Dock=DockStyle.Fill,Visible=false,BorderStyle=BorderStyles.NoBorder};
    private readonly TextEdit templateTestPhone=new(){Name="templateTestPhone",Text=TemplateTestCatalog.DefaultPhone,Width=160};
    private readonly SimpleButton templateTestSend=new(){Name="templateTestSend",Text="Seçili şablonları test gönder"};
    private readonly LabelControl templateTestStatus=new(){Name="templateTestStatus",AutoSizeMode=LabelAutoSizeMode.Vertical,Dock=DockStyle.Bottom};
    private readonly GridControl templateTestGrid=new(){Name="templateTestGrid",Dock=DockStyle.Fill};
    private readonly GridView templateTestView=new();
    private readonly MemoEdit templateTestPreview=new(){Name="templateTestPreview",Dock=DockStyle.Bottom,Height=145};
    private IReadOnlyList<TemplateTestItem> templateTestItems=[];
    private bool templateTestsBusy;
    internal Task TemplateTestsCompletion { get; private set; }=Task.CompletedTask;

    private Control CreateTemplateTestsPanel()
    {
        SimpleButton refresh=new(){Text="Şablonları yenile"},all=new(){Text="Tümünü seç",Name="templateTestAll"},none=new(){Text="Seçimi kaldır"},
            stop=new(){Text="Durdur"},report=new(){Text="Teslimat raporları"};
        refresh.Click+=(_,_)=>TemplateTestsCompletion=LoadTemplateTestsAsync();
        all.Click+=(_,_)=>{if(templateTestsBusy)return;foreach(var row in templateTestItems)row.Selected=row.Valid;templateTestGrid.RefreshDataSource();};
        none.Click+=(_,_)=>{if(templateTestsBusy)return;foreach(var row in templateTestItems)row.Selected=false;templateTestGrid.RefreshDataSource();};
        stop.Click+=(_,_)=>{if(templateTestsBusy)smsSendOperation?.Cancel();};report.Click+=(_,_)=>ShowModule("DeliveryReports");
        templateTestSend.Click+=(_,_)=>TemplateTestsCompletion=SendTemplateTestsAsync();
        templateTestGrid.MainView=templateTestView;templateTestGrid.ViewCollection.Add(templateTestView);
        templateTestView.OptionsBehavior.Editable=true;templateTestView.OptionsView.ShowGroupPanel=false;templateTestView.OptionsView.ColumnAutoWidth=false;
        SpreadsheetGridStyle.Apply(templateTestView);
        var check=templateTestView.Columns.AddVisible(nameof(TemplateTestItem.Selected),"Seç");check.Width=45;
        foreach(var field in new[]{(nameof(TemplateTestItem.Name),"Şablon",260),(nameof(TemplateTestItem.Status),"Sonuç",160),(nameof(TemplateTestItem.Detail),"Servis yanıtı / açıklama",500)})
        {var column=templateTestView.Columns.AddVisible(field.Item1,field.Item2);column.Width=field.Item3;column.OptionsColumn.AllowEdit=false;}
        templateTestView.FocusedRowChanged+=(_,_)=>templateTestPreview.Text=(templateTestView.GetFocusedRow() as TemplateTestItem)?.Preview??"";
        templateTestPreview.Properties.ReadOnly=true;
        FlowLayoutPanel toolbar=new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        foreach(SimpleButton button in new[]{refresh,all,none,templateTestSend,stop,report})
        {button.AutoSize=true;button.MinimumSize=new Size(70,28);}
        toolbar.Controls.AddRange([new LabelControl{Text="Test telefonu:"},templateTestPhone,refresh,all,none,templateTestSend,stop,report]);
        templateTestsPanel.Controls.Add(templateTestGrid);templateTestsPanel.Controls.Add(templateTestPreview);templateTestsPanel.Controls.Add(templateTestStatus);templateTestsPanel.Controls.Add(toolbar);
        return templateTestsPanel;
    }
    private void ShowTemplateTests()
    {
        SelectRibbonPage("SmsPage");ActivateWorkspace(templateTestsPanel);sectionTitle.Text="Şablon Testi";
        sectionDescription.Text="Örnek müşteriyle hazırlanır. Seçilen her şablon yalnız yazdığınız test numarasına gerçek SMS olarak gönderilir.";
        TemplateTestsCompletion=LoadTemplateTestsAsync();
    }
    private async Task LoadTemplateTestsAsync()
    {
        if(templateTestsBusy)return;templateTestsBusy=true;templateTestSend.Enabled=false;
        try
        {
            var category=await templateStore.LoadAsync();var custom=await customTemplateStore.LoadAsync();
            if(IsDisposed)return;templateTestItems=TemplateTestCatalog.Build(category,custom,ReminderPlanner.Now);
            templateTestGrid.DataSource=templateTestItems.ToList();
            templateTestStatus.Text=$"{templateTestItems.Count} şablon · Önce şablonları seçin. Servise iletilmesi, telefona teslim edildiği anlamına gelmez.";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
        {if(!IsDisposed)templateTestStatus.Text="Şablonlar okunamadı: "+e.Message;}
        finally{templateTestsBusy=false;if(!IsDisposed)templateTestSend.Enabled=true;}
    }
    private async Task SendTemplateTestsAsync()
    {
        if(templateTestsBusy)return;
        templateTestView.PostEditor();templateTestView.UpdateCurrentRow();
        IReadOnlyList<SmsOutgoing> outgoing;
        try{outgoing=TemplateTestCatalog.Messages(templateTestItems,templateTestPhone.Text,Guid.NewGuid().ToString("N")[..8]);}
        catch(ArgumentException e){templateTestStatus.Text=e.Message;return;}
        if(outgoing.Count==0){templateTestStatus.Text="Test edilecek en az bir hazır şablon seçin.";return;}
        if(outgoing.Count>SmsSendService.MaxBatchSize){templateTestStatus.Text="Bir seferde en fazla 500 şablon seçin.";return;}
        templateTestsBusy=true;templateTestSend.Enabled=templateTestGrid.Enabled=templateTestPhone.Enabled=false;
        try
        {
            var result=await RunSmsSendAsync(outgoing,[],"Şablon Testi",text=>{if(!IsDisposed)templateTestStatus.Text=text;},stopOnFirstServiceFailure:true);
            if(result is null||IsDisposed)return;
            foreach(var row in templateTestItems.Where(row=>row.Selected&&row.Valid))
            {
                var entry=result.Entries.LastOrDefault(e=>e.PlanName=="Şablon testi: "+row.Name);
                if(entry is null)continue;row.Status=entry.Status==SmsLogStatus.Sent?"Servise iletildi":entry.StatusText;row.Detail=entry.Detail;
            }
            templateTestGrid.RefreshDataSource();
            templateTestStatus.Text+=" Sonuçlar Raporlar > Teslimat Raporları ekranında Test SMS türüyle kaydedildi.";
        }
        finally{templateTestsBusy=false;if(!IsDisposed)templateTestSend.Enabled=templateTestGrid.Enabled=templateTestPhone.Enabled=true;}
    }
}
