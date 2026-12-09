using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;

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
    internal Task PaymentTrackingCompletion { get; private set; }=Task.CompletedTask;

    private Control CreatePaymentTrackingPanel()
    {
        paymentTrackingSearch.Properties.NullValuePrompt="Cari kodu veya belge numarası";paymentTrackingSearch.Properties.MaxLength=100;
        paymentTrackingRefresh.Click+=(_,_)=>PaymentTrackingCompletion=LoadPaymentTrackingAsync();
        paymentTrackingGrid.MainView=paymentTrackingView;paymentTrackingGrid.ViewCollection.Add(paymentTrackingView);
        paymentTrackingView.OptionsBehavior.Editable=false;paymentTrackingView.OptionsView.ShowGroupPanel=false;paymentTrackingView.OptionsView.ColumnAutoWidth=false;
        foreach(var field in new[]{(nameof(PaymentTrackingRow.Date),"Ödeme tarihi",150),(nameof(PaymentTrackingRow.CustomerCode),"Cari kodu",110),
            (nameof(PaymentTrackingRow.Document),"Belge",150),(nameof(PaymentTrackingRow.PaymentTypes),"Ödeme türleri",200),
            (nameof(PaymentTrackingRow.State),"SMS durumu",150),(nameof(PaymentTrackingRow.Detail),"Açıklama",480),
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
        paymentTrackingPanel.Controls.Add(paymentTrackingGrid);paymentTrackingPanel.Controls.Add(paymentTrackingDetail);
        paymentTrackingPanel.Controls.Add(paymentTrackingStatus);paymentTrackingPanel.Controls.Add(toolbar);
        var timer=new System.Windows.Forms.Timer(components!){Interval=30_000};
        timer.Tick+=(_,_)=>{if(paymentTrackingPanel.Visible&&!paymentTrackingBusy)PaymentTrackingCompletion=LoadPaymentTrackingAsync();};timer.Start();
        return paymentTrackingPanel;
    }
    private void ShowPaymentTracking()
    {
        SelectRibbonPage("ReportsPage");ActivateWorkspace(paymentTrackingPanel);sectionTitle.Text="Ödeme SMS Takibi";
        sectionDescription.Text="Nebim ödeme fişi, kuyruk durumu ve gönderilmeme nedeni. Servise iletildi bilgisi telefona teslim onayı değildir.";
        PaymentTrackingCompletion=LoadPaymentTrackingAsync();
    }
    private async Task LoadPaymentTrackingAsync()
    {
        if(paymentTrackingBusy||IsDisposed)return;
        if(connectedDatabase is not {} database||screenSettings is not {} source)
        {paymentTrackingStatus.Text="Ödeme takibi için Ofis Yönetimi > Veritabanı Ayarları ekranından ERSoftSMS veritabanına bağlanın.";return;}
        if(paymentTrackingFrom.EditValue is not DateTime from||paymentTrackingTo.EditValue is not DateTime to)
        {paymentTrackingStatus.Text="Başlangıç ve bitiş tarihini seçin.";return;}
        paymentTrackingBusy=true;paymentTrackingRefresh.Enabled=false;
        using CancellationTokenSource token=new(TimeSpan.FromSeconds(50));
        try
        {
            var settings=await reminderStore.LoadAsync(token.Token);
            string scope=AutomationDatabaseScope(database with{Database=source.SourceDatabase});
            await paymentQueue.ReconcileConfirmedAsync(database,scope,await repository.ReadConfirmedPaymentsAsync(scope,token.Token),token.Token);
            var rows=await paymentQueue.ReadRecentAsync(database,scope,from,to,paymentTrackingSearch.Text,settings.PaymentThanksEnabled,settings.PaymentThanksSince,token.Token);
            if(IsDisposed||connectedDatabase!=database)return;
            paymentTrackingGrid.DataSource=rows.ToList();
            paymentTrackingStatus.Text=$"{rows.Count} ödeme (en yeni 200 kayıt) · Otomatik teşekkür: "+(settings.PaymentThanksEnabled?"açık":"kapalı")
                +$" · Takip başlangıcı: {settings.PaymentThanksSince:dd.MM.yyyy HH:mm:ss} · Her 30 saniyede yenilenir.";
        }
        catch(Exception e) when(e is Microsoft.Data.SqlClient.SqlException or IOException or UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException or ArgumentException)
        {if(!IsDisposed)paymentTrackingStatus.Text="Ödeme takibi okunamadı. SQL bağlantısını ve güncel sürümün kurulduğunu kontrol edin.";}
        finally{paymentTrackingBusy=false;if(!IsDisposed)paymentTrackingRefresh.Enabled=true;}
    }
}
