using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl paymentTrackingPanel=new(){Name="paymentTrackingPanel",Dock=DockStyle.Fill,Visible=false,BorderStyle=BorderStyles.NoBorder};
    private readonly DateEdit paymentTrackingFrom=new(){Name="paymentTrackingFrom",Width=130,EditValue=DateTime.Today.AddDays(-7)};
    private readonly DateEdit paymentTrackingTo=new(){Name="paymentTrackingTo",Width=130,EditValue=DateTime.Today};
    private readonly TextEdit paymentTrackingSearch=new(){Name="paymentTrackingSearch",Width=220};
    private readonly SimpleButton paymentTrackingRefresh=new(){Name="paymentTrackingRefresh",Text="Yenile"};
    private readonly LabelControl paymentTrackingStatus=new(){Name="paymentTrackingStatus",Dock=DockStyle.Bottom,AutoSizeMode=LabelAutoSizeMode.Vertical};
    private readonly GridControl paymentTrackingGrid=new(){Name="paymentTrackingGrid",Dock=DockStyle.Fill};
    private readonly GridView paymentTrackingView=new();
    private readonly MemoEdit paymentTrackingDetail=new(){Name="paymentTrackingDetail",Dock=DockStyle.Bottom,Height=90};
    private bool paymentTrackingBusy;
    private CancellationTokenSource? paymentTrackingOperation;
    private List<PaymentTrackingRow> paymentTrackingRows=[];
    private GridPager paymentTrackingPager=null!;
    internal Task PaymentTrackingCompletion { get; private set; }=Task.CompletedTask;

    private Control CreatePaymentTrackingPanel()
    {
        ConfigureReportDate(paymentTrackingFrom,"paymentTrackingFrom");ConfigureReportDate(paymentTrackingTo,"paymentTrackingTo");
        Disposed+=(_,_)=>paymentTrackingOperation?.Cancel();
        paymentTrackingSearch.Properties.NullValuePrompt="Cari kodu veya belge numarası";paymentTrackingSearch.Properties.MaxLength=100;
        paymentTrackingRefresh.Click+=(_,_)=>PaymentTrackingCompletion=LoadPaymentTrackingAsync();
        paymentTrackingGrid.MainView=paymentTrackingView;paymentTrackingGrid.ViewCollection.Add(paymentTrackingView);
        paymentTrackingView.OptionsBehavior.Editable=false;paymentTrackingView.OptionsView.ShowGroupPanel=false;paymentTrackingView.OptionsView.ColumnAutoWidth=false;
        SpreadsheetGridStyle.Apply(paymentTrackingView);
        foreach(var field in new[]{(nameof(PaymentTrackingRow.Date),"Ödeme tarihi",150),(nameof(PaymentTrackingRow.CustomerCode),"Cari kodu",110),
            (nameof(PaymentTrackingRow.Document),"Belge",150),(nameof(PaymentTrackingRow.PaymentTypes),"Ödeme türleri",200),
            (nameof(PaymentTrackingRow.State),"SMS durumu",150),(nameof(PaymentTrackingRow.Detail),"Açıklama",480),
            (nameof(PaymentTrackingRow.OfficeCode),"Ofis kodu",140),
            (nameof(PaymentTrackingRow.Attempts),"Kontrol sayısı",90),(nameof(PaymentTrackingRow.ProcessedUtc),"İşlem zamanı (UTC)",150)})
        {var column=paymentTrackingView.Columns.AddVisible(field.Item1,field.Item2);column.Width=field.Item3;}
        paymentTrackingView.Columns[nameof(PaymentTrackingRow.Date)].DisplayFormat.FormatType=DevExpress.Utils.FormatType.DateTime;
        paymentTrackingView.Columns[nameof(PaymentTrackingRow.Date)].DisplayFormat.FormatString="dd.MM.yyyy HH:mm:ss";
        paymentTrackingDetail.Properties.ReadOnly=true;
        paymentTrackingView.FocusedRowChanged+=(_,_)=>paymentTrackingDetail.Text=(paymentTrackingView.GetFocusedRow() as PaymentTrackingRow)?.Detail??"";
        SimpleButton report=new(){Text="Müşterinin teslimat raporu"},settings=new(){Text="Otomatik teşekkür ayarları"};
        settings.Click+=(_,_)=>ShowModule("ApplicationSettings");
        report.Click+=(_,_)=>
        {
            if(paymentTrackingView.GetFocusedRow() is not PaymentTrackingRow row)return;
            deliverySearch.Text=row.CustomerCode;ShowModule("DeliveryReports");DeliveryReportCompletion=LoadDeliveryReportAsync();
        };
        FlowLayoutPanel toolbar=new(){Dock=DockStyle.Top,AutoSize=true,WrapContents=true};
        foreach(SimpleButton button in new[]{paymentTrackingRefresh,report,settings}){button.AutoSize=true;button.MinimumSize=new Size(70,28);}
        toolbar.Controls.AddRange([paymentTrackingFrom,paymentTrackingTo,paymentTrackingSearch,paymentTrackingRefresh,report,settings]);
        paymentTrackingPager=new(paymentTrackingGrid,"paymentTracking"){ ShowAll=true, Unit="ödeme"};
        paymentTrackingPanel.Controls.Add(paymentTrackingPager.Host);paymentTrackingPanel.Controls.Add(paymentTrackingDetail);
        paymentTrackingPanel.Controls.Add(paymentTrackingStatus);paymentTrackingPanel.Controls.Add(toolbar);
        var timer=new System.Windows.Forms.Timer(components!){Interval=30_000};
        timer.Tick+=(_,_)=>{if(paymentTrackingPanel.Visible&&!paymentTrackingBusy)PaymentTrackingCompletion=LoadPaymentTrackingAsync();};timer.Start();
        return paymentTrackingPanel;
    }
    private void ShowPaymentTracking()
    {
        ShowDeliveryReports();deliveryTabs.SelectedTabPageIndex=3;paymentTrackingPanel.Visible=true;
        PaymentTrackingCompletion=LoadPaymentTrackingAsync();
    }
    private async Task LoadPaymentTrackingAsync()
    {
        if(IsDisposed)return;
        if(connectedDatabase is not {} database||screenSettings is not {} source)
        {paymentTrackingStatus.Text="Ödeme takibi için Ofis Yönetimi > Veritabanı Ayarları ekranından ERSoftSMS veritabanına bağlanın.";return;}
        ReportDateRange range;
        try{range=ReadReportRange(deliveryFrom,deliveryTo);}catch(ArgumentException error){paymentTrackingStatus.Text=error.Message;return;}
        paymentTrackingOperation?.Cancel();
        paymentTrackingBusy=true;paymentTrackingRefresh.Enabled=false;
        using CancellationTokenSource token=new(TimeSpan.FromSeconds(50));
        paymentTrackingOperation=token;
        try
        {
            var settings=await reminderStore.LoadAsync(token.Token);
            string scope=AutomationDatabaseScope(database with{Database=source.SourceDatabase});
            await paymentQueue.ReconcileConfirmedAsync(database,scope,await repository.ReadConfirmedPaymentsAsync(scope,token.Token),token.Token);
            var rows=await paymentQueue.ReadRecentAsync(database,scope,range.From,range.To,"",settings.PaymentThanksEnabled,settings.PaymentThanksSince,token.Token);
            if(IsDisposed||connectedDatabase!=database||token.IsCancellationRequested||paymentTrackingOperation!=token)return;
            var ledger=SmsHistory.Threads(await repository.ReadReportEntriesAsync(token.Token)).Select(thread=>thread.Result)
                .Where(entry=>entry.IsNetGsmSms&&entry.Scope==scope&&entry.PaymentEventId.Length>0)
                .GroupBy(entry=>entry.PaymentEventId).ToDictionary(group=>group.Key,group=>group.OrderByDescending(entry=>entry.Time).First());
            paymentTrackingRows=rows.Select(row=>ledger.TryGetValue(source.SourceDatabase.Trim().ToUpperInvariant()+":"+row.PaymentId.ToString("N"),out var entry)
                ? row with{State=entry.ReportStatus switch{SmsLogStatus.Sent=>"Gönderildi",SmsLogStatus.Pending=>"Teslimat bekleniyor",SmsLogStatus.Failed=>"İletilemedi",SmsLogStatus.Unknown=>"Sonuç belirsiz",_=>row.State},Detail=entry.DeliveryText+" · "+entry.Detail}
                :row).ToList();BindPaymentTrackingRows();
            paymentTrackingStatus.Text=$"{rows.Count:n0} ödeme · {range} · Otomatik teşekkür: "+(settings.PaymentThanksEnabled?"açık":"kapalı")
                +$" · Takip başlangıcı: {settings.PaymentThanksSince:dd.MM.yyyy HH:mm:ss} · Her 30 saniyede yenilenir.";
        }
        catch(Exception e) when(e is Microsoft.Data.SqlClient.SqlException or IOException or UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException or ArgumentException)
        {if(!IsDisposed&&paymentTrackingOperation==token)paymentTrackingStatus.Text="Ödeme takibi okunamadı. SQL bağlantısını ve güncel sürümün kurulduğunu kontrol edin.";}
        finally{if(paymentTrackingOperation==token){paymentTrackingOperation=null;paymentTrackingBusy=false;if(!IsDisposed)paymentTrackingRefresh.Enabled=true;}}
    }

    private void BindPaymentTrackingRows()
    {
        if(paymentTrackingPager is null)return;
        string office=SelectedOfficeCode(deliveryOffice);SearchQuery search=SearchQuery.Parse(deliverySearch.Text);
        SmsLogStatus[] statuses=(deliveryStatus.SelectedItem as DeliveryStatusFilter)?.Statuses??[];
        SmsLogStatus Status(PaymentTrackingRow row)=>row.State switch{"Servise iletildi" or "Gönderildi"=>SmsLogStatus.Sent,"Teslimat bekleniyor"=>SmsLogStatus.Pending,"Başarısız" or "İletilemedi"=>SmsLogStatus.Failed,"Sonuç belirsiz"=>SmsLogStatus.Unknown,_=>SmsLogStatus.NotSent};
        var rows=paymentTrackingRows.Where(row=>(office.Length==0||row.OfficeCode==office)&&statuses.Contains(Status(row))
            &&search.Matches($"{row.CustomerCode} {row.Document} {row.PaymentTypes} {row.State} {row.Detail}","")).ToList();
        paymentTrackingPager.Bind(rows);
        if(deliveryTabs.SelectedTabPageIndex==3)
        {
            deliveryTotalTile.Text=$"Ödeme{Environment.NewLine}{rows.Count:n0}";
            deliverySentTile.Text=$"Gönderildi{Environment.NewLine}{rows.Count(row=>Status(row)==SmsLogStatus.Sent):n0}";
            deliveryFailedTile.Text=$"Başarısız{Environment.NewLine}{rows.Count(row=>Status(row)==SmsLogStatus.Failed):n0}";
            deliveryUnknownTile.Text=$"Bekleyen / belirsiz{Environment.NewLine}{rows.Count(row=>Status(row) is SmsLogStatus.Unknown or SmsLogStatus.Pending):n0}";
            deliveryNotSentTile.Text=$"Gönderilmedi / bekliyor{Environment.NewLine}{rows.Count(row=>Status(row)==SmsLogStatus.NotSent):n0}";
        }
    }

    private void ExportPaymentTrackingExcel()
    {
        var rows=paymentTrackingPager.Rows<PaymentTrackingRow>();
        using SaveFileDialog dialog=new(){Filter="Excel çalışma kitabı (*.xlsx)|*.xlsx",FileName="Odeme_Takibi.xlsx"};
        if(dialog.ShowDialog(this)!=DialogResult.OK)return;
        try{ExcelReportWriter.Write(dialog.FileName,new ExcelReportSheet("Ödemeler",["Tarih","Ofis","Cari kodu","Belge","Ödeme türü","Durum","Açıklama","Kontrol sayısı"],
            rows.Select(row=>new object?[]{row.Date,row.OfficeCode,row.CustomerCode,row.Document,row.PaymentTypes,row.State,row.Detail,row.Attempts})));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or ArgumentException){paymentTrackingStatus.Text="Excel dosyası yazılamadı.";}
    }
}
