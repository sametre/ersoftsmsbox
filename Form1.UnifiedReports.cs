using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly ComboBoxEdit deliveryOffice=new(){Name="deliveryOffice"};
    private readonly GridControl deliveryOfficesGrid=new(){Name="deliveryOfficesGrid",Dock=DockStyle.Fill};
    private readonly GridView deliveryOfficesView=new();
    private GridPager deliveryOfficesPager=null!;
    private System.Windows.Forms.Timer? reportFilterTimer;
    private bool reportOfficeLoading;
    private bool settingReportPreset;
    private readonly SimpleButton deliveryReset=new(){Name="deliveryReset",Text="Filtreleri temizle"};
    private readonly ComboBoxEdit deliveryDatePreset=new(){Name="deliveryDatePreset"};
    private readonly SimpleButton deliveryActionsButton=new(){Name="deliveryActionsButton",Text="Diğer işlemler",AutoSize=true};
    private void AttachUnifiedPaymentReport()
    {
        var tab=new DevExpress.XtraTab.XtraTabPage{Text="Ödeme takibi"};
        tab.Controls.Add(paymentTrackingPanel);paymentTrackingPanel.Visible=true;
        deliveryTabs.TabPages.Add(tab);
        paymentTrackingFrom.Visible=paymentTrackingTo.Visible=paymentTrackingSearch.Visible=false;
        deliveryTabs.SelectedPageChanged+=(_,_)=>
        {
            paymentTrackingPanel.Visible=true;
            if(deliveryDetail.Parent is {} detail)detail.Visible=deliveryTabs.SelectedTabPageIndex<2;
            if(deliveryTabs.SelectedTabPageIndex==3)PaymentTrackingCompletion=LoadPaymentTrackingAsync();
        };
    }

    private void ScheduleReportRefresh()
    {
        if(IsDisposed||!deliveryPanel.Visible)return;
        if(reportFilterTimer is null)
        {
            reportFilterTimer=new System.Windows.Forms.Timer(components!){Interval=350};
            reportFilterTimer.Tick+=(_,_)=>{reportFilterTimer.Stop();if(!IsDisposed&&deliveryPanel.Visible)DeliveryReportCompletion=LoadDeliveryReportAsync();};
        }
        reportFilterTimer.Stop();reportFilterTimer.Start();
    }

    private Control CreateOfficeReportTab()
    {
        ConfigureGrid(deliveryOfficesGrid,deliveryOfficesView,"deliveryOfficesGrid",allowGroup:false);
        foreach(var item in new[]{("OfficeCode","Ofis kodu",115),("Office","Ofis",250),("Total","Toplam SMS",125),("Sent","Gönderildi",150),("Pending","Teslimat bekliyor",155),
            ("Failed","Başarısız",125),("Unknown","Belirsiz",125),("NotSent","Gönderilmedi",145),("NotDelivered","İletilemeyen / belirsiz",180),("SuccessRate","İletim oranı",140)})
        {
            var column=deliveryOfficesView.Columns.AddVisible(item.Item1,item.Item2);column.Width=item.Item3;column.MinWidth=item.Item3;
            if(item.Item1 is not ("Office" or "OfficeCode")){column.DisplayFormat.FormatType=DevExpress.Utils.FormatType.Numeric;column.DisplayFormat.FormatString=item.Item1=="SuccessRate"?"p1":"n0";}
        }
        deliveryOfficesPager=new(deliveryOfficesGrid,"deliveryOffices"){ ShowAll=true, Unit="ofis"};
        deliveryOfficesView.DoubleClick+=(_,_)=>
        {
            if(deliveryOfficesView.GetFocusedRow() is not OfficeMessageReport row)return;
            var office=deliveryOffice.Properties.Items.OfType<OfficeOption>().FirstOrDefault(o=>o.Code==row.OfficeCode);
            if(office is not null)deliveryOffice.SelectedItem=office;
            deliveryTabs.SelectedTabPageIndex=0;
        };
        return deliveryOfficesPager.Host;
    }

    private void ConfigureUnifiedReportFilters()
    {
        deliveryActionsButton.Click+=(_,_)=>deliveryGrid.ContextMenuStrip?.Show(deliveryActionsButton,new Point(0,deliveryActionsButton.Height));
        deliveryOffice.Properties.TextEditStyle=TextEditStyles.DisableTextEditor;
        deliveryOffice.Properties.Items.Add(new OfficeOption("","Tüm ofisler"));deliveryOffice.SelectedIndex=0;
        deliveryOffice.SelectedIndexChanged+=(_,_)=>{if(!reportOfficeLoading)BindDeliveryRows();};
        deliveryDatePreset.Properties.TextEditStyle=TextEditStyles.DisableTextEditor;
        deliveryDatePreset.Properties.Items.AddRange(new object[]{"Özel tarih aralığı","Bugün","Dün","Son 7 gün","Son 30 gün","Bu ay","Tüm tarihler"});
        deliveryDatePreset.SelectedIndex=4;
        deliveryDatePreset.SelectedIndexChanged+=(_,_)=>
        {
            DateTime today=ReminderPlanner.Now.Date;
            (DateTime? From,DateTime? To) range=deliveryDatePreset.SelectedIndex switch
            {
                1=>(today,today),2=>(today.AddDays(-1),today.AddDays(-1)),3=>(today.AddDays(-6),today),
                4=>(today.AddDays(-29),today),5=>(new DateTime(today.Year,today.Month,1),today),6=>(null,null),_ => (null,null)
            };
            if(deliveryDatePreset.SelectedIndex==0)return;
            settingReportPreset=true;
            try{deliveryFrom.EditValue=range.From;deliveryTo.EditValue=range.To;}
            finally{settingReportPreset=false;}
            ScheduleReportRefresh();
        };
        deliveryReset.AutoSize=true;
        deliveryReset.Click+=(_,_)=>
        {
            deliverySearch.Text="";deliveryStatus.SelectedIndex=0;deliveryOffice.SelectedIndex=0;
            deliveryView.ActiveFilterCriteria=null;deliveryOfficesView.ActiveFilterCriteria=null;
            deliveryDatePreset.SelectedIndex=6;ScheduleReportRefresh();
        };
    }

    private void RefreshReportOfficeChoices()
    {
        string selected=SelectedOfficeCode(deliveryOffice);
        var choices=deliveryRows.Select(r=>new OfficeOption(r.Result.OfficeCode,r.OfficeDescription))
            .Concat(officeSummaries.Select(o=>new OfficeOption(o.OfficeCode,o.OfficeDescription)))
            .Where(o=>o.Code.Length>0).GroupBy(o=>o.Code).Select(g=>g.First()).OrderBy(o=>o.Description).ToArray();
        reportOfficeLoading=true;
        try
        {
            deliveryOffice.Properties.Items.Clear();deliveryOffice.Properties.Items.Add(new OfficeOption("","Tüm ofisler"));
            deliveryOffice.Properties.Items.AddRange(choices);
            deliveryOffice.SelectedItem=deliveryOffice.Properties.Items.OfType<OfficeOption>().FirstOrDefault(o=>o.Code==selected)??deliveryOffice.Properties.Items[0];
        }
        finally{reportOfficeLoading=false;}
    }

    internal static List<OfficeMessageReport> BuildOfficeMessageReport(IEnumerable<DeliveryReportRow> rows)
        =>rows.GroupBy(r=>r.Result.OfficeCode).Select(group=>new OfficeMessageReport(group.Key,
            group.First().OfficeDescription,group.Count(),group.Count(r=>r.Status==SmsLogStatus.Sent),group.Count(r=>r.Status==SmsLogStatus.Failed),
            group.Count(r=>r.Status==SmsLogStatus.Unknown),group.Count(r=>r.Status==SmsLogStatus.NotSent),group.Count(r=>r.Status==SmsLogStatus.Pending))).OrderBy(r=>r.Office).ToList();

    private void ExportUnifiedExcel()
    {
        if(deliveryTabs.SelectedTabPageIndex==3){ExportPaymentTrackingExcel();return;}
        if(deliveryTabs.SelectedTabPageIndex==1){ExportRunExcel();return;}
        var rows=VisibleDeliveryRows();
        if(rows.Count==0){deliveryResult.Text="Seçili filtrelerde aktarılacak mesaj yok.";return;}
        using SaveFileDialog dialog=new(){Title="SMS raporunu Excel'e aktar",Filter="Excel çalışma kitabı (*.xlsx)|*.xlsx",FileName=$"SMS_Raporu_{ReminderPlanner.Now:yyyyMMdd}.xlsx"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try
        {
            WriteUnifiedExcel(dialog.FileName,rows);
            deliveryResult.Text=$"{rows.Count:n0} mesaj ve ofis özeti tüm sayfalardan Excel'e aktarıldı.";
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException)
        {deliveryResult.Text="Excel dosyası yazılamadı. Dosyanın Excel'de açık olmadığını kontrol edin.";}
    }

    internal static void WriteUnifiedExcel(string path,IReadOnlyList<DeliveryReportRow> rows)
        =>ExcelReportWriter.Write(path,
            new("Mesajlar",["Tarih","Durum","İletim bilgisi","Ofis kodu","Ofis","Cari kodu","Ad soyad","Telefon","Kaynak","Ödeme tutarı","Para birimi","Geciken taksit","Taksit para birimi","Mesaj","Açıklama","Plan","Belge","Servis kayıt no"],
                rows.Select(row=>new object?[]{row.Time,row.StatusText,row.DeliveryText,row.Result.OfficeCode,row.OfficeDescription,row.CustomerCode,row.FullName,row.Phone,row.SourceText,row.PaymentAmount,row.PaymentCurrency,row.OverdueAmount,row.OverdueCurrency,row.Message,row.Detail,row.PlanName,row.PaymentDocument,row.ProviderMessageId})),
            new("Ofis Özeti",["Ofis kodu","Ofis","Toplam SMS","Gönderildi","Başarısız","Belirsiz","Gönderilmedi","İletilemeyen / belirsiz","Teslimat bekliyor"],
                BuildOfficeMessageReport(rows).Select(row=>new object?[]{row.OfficeCode,row.Office,row.Total,row.Sent,row.Failed,row.Unknown,row.NotSent,row.NotDelivered,row.Pending})));

    private List<ReminderRun> RunsForOffice(string office)
    {
        List<ReminderRun> scoped=[];
        foreach(var run in deliveryRuns)
        {
            var ids=(run.AttemptIds??[]).ToHashSet();
            var matches=deliveryReportHistory.Where(entry=>entry.OfficeCode==office&&(run.AttemptsTracked||ids.Count>0?ids.Contains(entry.Id):
                AutomaticSmsPlanner.IsAutomatic(entry.Source)&&entry.Time>=run.Started&&entry.Time<=run.Finished&&(run.PlanId.HasValue?entry.PlanId==run.PlanId:entry.Source=="AutomaticDue")))
                .DistinctBy(entry=>entry.Id).ToArray();
            if(matches.Length==0)continue;
            var projection=run with{Eligible=matches.Length,Scanned=matches.Length,Excluded=0,Sent=0,Failed=0,Unknown=0,NotSent=0,Pending=0,
                AttemptIds=matches.Select(entry=>entry.Id).ToArray(),AttemptsTracked=true,Detail="Seçili ofisin kayıtlı SMS sonuçları. "+run.Detail};
            scoped.Add(AutomaticRunReport.Reconcile([projection],deliveryReportHistory).Single());
        }
        return scoped;
    }

    private void ExportRunExcel()
    {
        var rows=deliveryRunsPager.Rows<ReminderRun>();
        using SaveFileDialog dialog=new(){Filter="Excel çalışma kitabı (*.xlsx)|*.xlsx",FileName="Otomatik_Calismalar.xlsx"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{ExcelReportWriter.Write(dialog.FileName,new ExcelReportSheet("Otomatik Çalışmalar",["Başlangıç","Bitiş","Plan","Durum","Gönderilen","Başarısız","Belirsiz","Gönderilmedi","Planlanan","Kontrol","Açıklama","Teslimat bekliyor"],
            rows.Select(row=>new object?[]{row.Started,row.Finished,row.PlanName,row.Status,row.Sent,row.Failed,row.Unknown,row.NotSent,row.Eligible,row.Scanned,row.Detail,row.Pending})));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){deliveryResult.Text="Excel dosyası yazılamadı.";}
    }
}
