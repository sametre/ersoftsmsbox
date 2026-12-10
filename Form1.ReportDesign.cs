using System.Globalization;
using DevExpress.XtraEditors;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private static void ConfigureReportDate(DateEdit edit,string name)
    {
        edit.Name=name;edit.Properties.EditMask="dd.MM.yyyy";edit.Properties.UseMaskAsDisplayFormat=true;
        edit.Properties.Mask.Culture=CultureInfo.GetCultureInfo("tr-TR");
        edit.ParseEditValue+=(_,args)=>
        {
            if(args.Value is string text&&DateTime.TryParseExact(text.Trim(),["dd.MM.yyyy","d.M.yyyy","dd/MM/yyyy","d/M/yyyy","yyyy-MM-dd"],CultureInfo.GetCultureInfo("tr-TR"),DateTimeStyles.None,out DateTime parsed))
            {args.Value=parsed.Date;args.Handled=true;}
        };
        edit.Properties.DisplayFormat.FormatType=edit.Properties.EditFormat.FormatType=DevExpress.Utils.FormatType.DateTime;
        edit.Properties.DisplayFormat.FormatString=edit.Properties.EditFormat.FormatString="dd.MM.yyyy";
        edit.Width=Math.Max(edit.Width,145);
        edit.Properties.AllowNullInput=DevExpress.Utils.DefaultBoolean.True;
    }
    private static ReportDateRange ReadReportRange(DateEdit from,DateEdit to)
    {
        DateTime? Read(DateEdit edit)
        {
            string text=edit.Text.Trim();
            if(text.Length==0)return null;
            if(DateTime.TryParseExact(text,["dd.MM.yyyy","d.M.yyyy","dd/MM/yyyy","d/M/yyyy","yyyy-MM-dd"],CultureInfo.GetCultureInfo("tr-TR"),DateTimeStyles.None,out DateTime date))return date.Date;
            throw new ArgumentException("Geçerli bir tarih yazın (gg.aa.yyyy).");
        }
        var range=new ReportDateRange(Read(from),Read(to));range.Validate();return range;
    }
    private static void StyleReportGrid(GridView view)
    {
        view.OptionsView.ShowGroupPanel=false;view.OptionsView.ShowAutoFilterRow=true;
        view.OptionsView.EnableAppearanceEvenRow=true;view.OptionsView.ColumnAutoWidth=false;
        view.OptionsFind.AllowFindPanel=false;view.OptionsFind.AlwaysVisible=false;
        view.RowHeight=30;view.ColumnPanelRowHeight=34;
        view.Appearance.HeaderPanel.FontStyleDelta=FontStyle.Bold;
        view.Appearance.EvenRow.BackColor=Color.FromArgb(247,249,252);
        view.Appearance.FocusedRow.BackColor=Color.FromArgb(225,237,253);
        view.OptionsSelection.EnableAppearanceFocusedCell=false;
        SpreadsheetGridStyle.Apply(view);
    }
    private static Control ReportDetail(MemoEdit detail,string title)
    {
        GroupControl group=new(){Name=detail.Name+"Group",Text=title,Dock=DockStyle.Bottom,Height=90};
        detail.Dock=DockStyle.Fill;detail.Properties.ReadOnly=true;detail.Properties.ScrollBars=ScrollBars.Vertical;
        group.Controls.Add(detail);return group;
    }
    private static void ArrangeReportColumns(GridView view,(string Field,int Width)[] columns)
    {
        foreach(DevExpress.XtraGrid.Columns.GridColumn column in view.Columns){column.Visible=false;column.Summary.Clear();}
        for(int i=0;i<columns.Length;i++)
        {
            var column=view.Columns[columns[i].Field];if(column is null)continue;
            column.Visible=true;column.VisibleIndex=i;column.Width=columns[i].Width;column.MinWidth=70;
            if(i<2)column.Fixed=DevExpress.XtraGrid.Columns.FixedStyle.Left;
        }
        for(int i=0;i<columns.Length;i++)if(view.Columns[columns[i].Field] is {} column)column.VisibleIndex=i;
        view.OptionsView.ShowFooter=false;
    }
    private void DeliveryDatesChanged()
    {
        deliveryLoaded=false;deliveryOperation?.Cancel();
        paymentTrackingOperation?.Cancel();
        if(!settingReportPreset&&deliveryDatePreset.SelectedIndex!=0)deliveryDatePreset.SelectedIndex=0;
        if(deliveryPanel.Visible)ScheduleReportRefresh();
    }
    private void ShowDeliveryDetail()
    {
        if(deliveryTabs.SelectedTabPageIndex==1&&deliveryRunsView.GetFocusedRow() is ReminderRun run)
            deliveryDetail.Text=$"{run.PlanName} · {run.Started:dd.MM.yyyy HH:mm:ss} – {run.Finished:HH:mm:ss}"+Environment.NewLine
                +$"Saat aralığı: {run.Window} · Kontrol: {run.Scanned} · Planlanan: {run.Eligible} · Kapsam dışı: {run.Excluded}"+Environment.NewLine+run.Detail;
        else if(deliveryTabs.SelectedTabPageIndex==0&&deliveryView.GetFocusedRow() is DeliveryReportRow row)
            deliveryDetail.Text=$"{row.StatusText} · {row.FullName} · {row.Phone} · {row.Time:dd.MM.yyyy HH:mm:ss}"+Environment.NewLine
                +$"Plan: {row.PlanName} · Belge: {row.PaymentDocument} · Servis kayıt no: {row.ProviderMessageId}"+Environment.NewLine
                +row.Message+Environment.NewLine+Environment.NewLine+row.Detail;
        else deliveryDetail.Text="Ayrıntıları görmek için tablodan bir satır seçin.";
    }
}
