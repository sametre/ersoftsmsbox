using DevExpress.XtraCharts;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Data;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly PanelControl dashboardPanel = new();
    private readonly LabelControl kpiTotalSmsValue = new(){Name="dashboardTotalSmsValue"};
    private readonly LabelControl kpiMonthSmsValue = new(){Name="dashboardMonthSmsValue"};
    private readonly LabelControl kpiOfficesValue = new(){Name="dashboardOfficesValue"};
    private readonly LabelControl kpiCustomersValue = new(){Name="dashboardCustomersValue"};
    private readonly LabelControl kpiSentValue = new() { Name = "dashboardSentValue" };
    private readonly LabelControl kpiUnsentValue = new() { Name = "dashboardUnsentValue" };
    private readonly LabelControl kpiAutomaticValue = new() { Name = "dashboardAutomaticValue" };
    private readonly LabelControl kpiUnknownValue = new() { Name = "dashboardUnknownValue" };
    private readonly LabelControl dashboardStatusLabel = new();
    private readonly SimpleButton dashboardRefreshButton = new();
    private ChartControl? dashboardChart;
    private ChartControl? dashboardDeliveryChart;
    private readonly LabelControl dashboardDeliverySummary = new();
    private GridControl? topOfficesGrid;
    private GridView? topOfficesView;
    private bool dashboardBusy;
    private bool dashboardLoaded;

    private PanelControl CreateDashboardPanel()
    {
        dashboardPanel.Name = "dashboardPanel";
        dashboardPanel.Dock = DockStyle.Fill;
        dashboardPanel.BorderStyle = BorderStyles.NoBorder;
        dashboardPanel.AutoScroll = true;
        dashboardPanel.Visible = false;


        // ── Outer root ──────────────────────────────────────────
        TableLayoutPanel root = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Color.Transparent
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // toolbar row
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // KPI tiles
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // local send outcomes
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize)); // status label
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 320)); // chart + offices
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 285));

        // ── Toolbar row ──────────────────────────────────────────
        FlowLayoutPanel toolbar = new()
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0, 0, 0, 8),
            BackColor = Color.Transparent
        };
        dashboardRefreshButton.Name = "dashboardRefresh";
        dashboardRefreshButton.Text = GetText("DashboardRefresh");
        dashboardRefreshButton.AutoSize = true;
        dashboardRefreshButton.ImageOptions.SvgImage = menuImages["ConnectionSettings"];
        dashboardRefreshButton.ImageOptions.SvgImageSize = new Size(16, 16);
        dashboardRefreshButton.Click += (_, _) => { dashboardLoaded = false; _ = LoadDashboardAsync(); };
        toolbar.Controls.Add(dashboardRefreshButton);
        root.Controls.Add(toolbar, 0, 0);

        // ── KPI tiles row ─────────────────────────────────────────
        TableLayoutPanel kpiRow = new()
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4,
            RowCount = 1,
            Margin = new Padding(0, 0, 0, 12),
            BackColor = Color.Transparent
        };
        for (int i = 0; i < 4; i++)
            kpiRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        kpiRow.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));

        kpiRow.Controls.Add(CreateKpiTile(kpiTotalSmsValue, GetText("DashboardKpiTotalSms"), Color.FromArgb(41, 128, 185)), 0, 0);
        kpiRow.Controls.Add(CreateKpiTile(kpiMonthSmsValue, GetText("DashboardKpiMonthSms"), Color.FromArgb(39, 174, 96)), 1, 0);
        kpiRow.Controls.Add(CreateKpiTile(kpiOfficesValue, GetText("DashboardKpiOffices"), Color.FromArgb(211, 84, 0)), 2, 0);
        kpiRow.Controls.Add(CreateKpiTile(kpiCustomersValue, GetText("DashboardKpiCustomers"), Color.FromArgb(142, 68, 173)), 3, 0);
        root.Controls.Add(kpiRow, 0, 1);
        TableLayoutPanel outcomes = new() { Name = "dashboardOutcomeTiles", Dock = DockStyle.Top, AutoSize = true,
            ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 0, 0, 12) };
        for (int index = 0; index < 4; index++) outcomes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
        outcomes.RowStyles.Add(new RowStyle(SizeType.Absolute, 130));
        outcomes.Controls.Add(CreateKpiTile(kpiSentValue, GetText("DashboardSentTitle"), SentFore), 0, 0);
        outcomes.Controls.Add(CreateKpiTile(kpiUnsentValue, GetText("DashboardUnsentTitle"), FailedFore), 1, 0);
        outcomes.Controls.Add(CreateKpiTile(kpiAutomaticValue, GetText("DashboardAutomaticTitle"), Color.FromArgb(41, 128, 185)), 2, 0);
        outcomes.Controls.Add(CreateKpiTile(kpiUnknownValue, GetText("DashboardUnknownTitle"), UnknownFore), 3, 0);
        root.Controls.Add(outcomes, 0, 2);

        // ── Status label ──────────────────────────────────────────
        dashboardStatusLabel.Name = "dashboardStatus";
        dashboardStatusLabel.Text = GetText("DashboardNoData");
        dashboardStatusLabel.AutoSizeMode = LabelAutoSizeMode.Vertical;
        dashboardStatusLabel.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        dashboardStatusLabel.Margin = new Padding(0, 4, 0, 8);
        root.Controls.Add(dashboardStatusLabel, 0, 3);

        // ── Chart + Top offices row ───────────────────────────────
        TableLayoutPanel dataRow = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Color.Transparent,
            Margin = new Padding(0)
        };
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
        dataRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
        dataRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // Bar chart
        GroupControl chartGroup = new()
        {
            Text = GetText("DashboardChartTitle"),
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 0, 8, 0)
        };
        dashboardChart = new ChartControl
        {
            Name = "dashboardChart",
            Dock = DockStyle.Fill
        };
        dashboardChart.Legend.Visibility = DevExpress.Utils.DefaultBoolean.False;
        chartGroup.Controls.Add(dashboardChart);
        dataRow.Controls.Add(chartGroup, 0, 0);

        // Top offices grid
        GroupControl officesGroup = new()
        {
            Text = GetText("DashboardTopOffices"),
            Dock = DockStyle.Fill,
            Margin = new Padding(0)
        };
        topOfficesGrid = new GridControl { Name = "topOfficesGrid", Dock = DockStyle.Fill };
        topOfficesView = new GridView(topOfficesGrid)
        {
            Name = "topOfficesView",
            OptionsBehavior = { Editable = false },
            OptionsView = { ShowGroupPanel = false }
        };
        topOfficesGrid.MainView = topOfficesView;
        officesGroup.Controls.Add(topOfficesGrid);
        dataRow.Controls.Add(officesGroup, 1, 0);

        root.Controls.Add(dataRow, 0, 4);
        GroupControl deliveryGroup = new()
        {
            Text = GetText("DashboardDeliveryTitle"), Dock = DockStyle.Fill,
            Margin = new Padding(0, 12, 0, 0)
        };
        dashboardDeliveryChart = new ChartControl { Name = "dashboardDeliveryChart", Dock = DockStyle.Fill };
        dashboardDeliverySummary.Name = "dashboardDeliverySummary";
        dashboardDeliverySummary.Dock = DockStyle.Top;
        dashboardDeliverySummary.AutoSizeMode = LabelAutoSizeMode.Vertical;
        dashboardDeliverySummary.Padding = new Padding(10, 6, 10, 6);
        deliveryGroup.Controls.Add(dashboardDeliveryChart);
        deliveryGroup.Controls.Add(dashboardDeliverySummary);
        root.Controls.Add(deliveryGroup, 0, 5);
        BuildDeliveryChart([]);
        dashboardPanel.Controls.Add(root);
        return dashboardPanel;
    }

    private static GroupControl CreateKpiTile(LabelControl valueLabel, string description, Color accentColor)
    {
        GroupControl tile = new()
        {
            Text = description,
            AccessibleName = description,
            MinimumSize = new Size(0, 122),
            Dock = DockStyle.Fill,
            Margin = new Padding(4),
            Padding = new Padding(12, 8, 12, 12)
        };

        TableLayoutPanel inner = new()
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            AutoSize = false,
            BackColor = Color.Transparent
        };
        inner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        inner.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        inner.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        valueLabel.Text = "—";
        valueLabel.Dock = DockStyle.Fill;
        valueLabel.Appearance.FontSizeDelta = 18;
        valueLabel.Appearance.FontStyleDelta = FontStyle.Bold;
        valueLabel.Appearance.ForeColor = accentColor;
        valueLabel.AutoSizeMode = LabelAutoSizeMode.None;
        valueLabel.Height = 48;
        valueLabel.AccessibleName = description;
        valueLabel.Appearance.TextOptions.Trimming=DevExpress.Utils.Trimming.None;
        void FitValue()
        {
            valueLabel.ToolTip=valueLabel.Text;
            int available=Math.Max(1,valueLabel.Width-4);
            float size=28;
            using Graphics graphics=valueLabel.CreateGraphics();
            while(size>10)
            {
                using Font candidate=new("Segoe UI",size,FontStyle.Bold);
                if(graphics.MeasureString(valueLabel.Text,candidate).Width<=available)break;
                size-=1;
            }
            valueLabel.Appearance.FontSizeDelta=(int)size-9;
        }
        valueLabel.SizeChanged+=(_,_)=>FitValue();valueLabel.TextChanged+=(_,_)=>FitValue();

        LabelControl descLabel = new()
        {
            Text = description,
            Name = "caption" + valueLabel.Name,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            AutoSizeMode = LabelAutoSizeMode.Vertical
        };
        descLabel.Appearance.ForeColor = Color.DimGray;

        inner.Controls.Add(valueLabel, 0, 0);
        inner.Controls.Add(descLabel, 0, 1);
        tile.Controls.Add(inner);
        return tile;
    }

    private void ShowDashboard()
    {
        dashboardPanel.Visible = true;
        dashboardPanel.BringToFront();
        if (!dashboardLoaded && !dashboardBusy)
            _ = LoadDashboardAsync();
    }

    private void HideDashboard()
    {
        dashboardPanel.Visible = false;
    }

    private async Task LoadDashboardAsync()
    {
        if (dashboardBusy) return;
        dashboardBusy = true;
        dashboardRefreshButton.Enabled = false;
        dashboardStatusLabel.Text = GetText("DashboardLoading");
        try
        {
            DatabaseSettings? settings = connectedDatabase;
            DateTime today = DateTime.Today;
            DateTime thirtyDaysAgo = today.AddDays(-29);

            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(30));
            SmsLogReadResult log = await smsLogStore.ReadAsync(thirtyDaysAgo, today, cts.Token);
            if (IsDisposed) return;
            BuildDeliveryChart(log.Entries);
            if (settings is null)
            {
                dashboardStatusLabel.Text = GetText("DashboardNoData");
                dashboardLoaded = true;
                return;
            }

            IReadOnlyList<SentMessageSummary> monthlySummary =
                await repository.ReadSentSummaryAsync(settings,
                    new SentMessageFilter("", "", thirtyDaysAgo, today), cts.Token);

            if (IsDisposed) return;

            // KPI calculations
            int totalSms = (await repository.ReadSentSummaryAsync(settings,new SentMessageFilter("","",null,null),cts.Token)).Sum(r=>r.Count);
            int monthSms = monthlySummary.Sum(r => r.Count);
            int activeOffices = officeSummaries.Count;
            int totalCustomers = officeSummaries.Sum(o => o.CustomerCount);

            kpiTotalSmsValue.Text = totalSms.ToString("n0");
            kpiMonthSmsValue.Text = monthSms.ToString("n0");
            kpiOfficesValue.Text = activeOffices.ToString("n0");
            kpiCustomersValue.Text = totalCustomers.ToString("n0");

            // Bar chart
            BuildBarChart(monthlySummary, thirtyDaysAgo, today);

            // Top offices
            BuildTopOfficesGrid();

            dashboardStatusLabel.Text = string.Format(
                System.Globalization.CultureInfo.CurrentCulture,
                GetText("DashboardStatus"),
                DateTime.Now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture));

            dashboardLoaded = true;
        }
        catch (OperationCanceledException) { dashboardStatusLabel.Text = GetText("DatabaseCancelled"); }
        catch (Microsoft.Data.SqlClient.SqlException) { dashboardStatusLabel.Text = GetText("DatabaseSchemaError"); }
        catch (Exception ex) { dashboardStatusLabel.Text = ex.Message; }
        finally
        {
            dashboardBusy = false;
            if (!IsDisposed) dashboardRefreshButton.Enabled = true;
        }
    }

    private void BuildBarChart(IReadOnlyList<SentMessageSummary> data, DateTime from, DateTime to)
    {
        if (dashboardChart is null) return;
        dashboardChart.Series.Clear();

        // Aggregate by day across all offices
        Dictionary<DateTime, int> byDay = [];
        for (DateTime d = from.Date; d <= to.Date; d = d.AddDays(1))
            byDay[d] = 0;
        foreach (SentMessageSummary row in data)
        {
            if (row.SentDate is not null && byDay.ContainsKey(row.SentDate.Value.Date))
                byDay[row.SentDate.Value.Date] += row.Count;
        }

        Series series = new(GetText("DashboardKpiMonthSms"), ViewType.Bar);
        series.ArgumentScaleType = ScaleType.DateTime;
        series.ValueScaleType = ScaleType.Numerical;
        series.LabelsVisibility = DevExpress.Utils.DefaultBoolean.True;
        series.Label.TextPattern = "{V:n0} mesaj";
        series.CrosshairLabelPattern = "{A:dd.MM.yyyy}: {V:n0} mesaj";
        foreach (KeyValuePair<DateTime, int> kv in byDay.OrderBy(k => k.Key))
            series.Points.Add(new SeriesPoint(kv.Key, kv.Value));

        BarSeriesView view = (BarSeriesView)series.View;
        view.Color = Color.FromArgb(41, 128, 185);
        view.FillStyle.FillMode = FillMode.Solid;

        dashboardChart.Series.Add(series);

        if (dashboardChart.Diagram is XYDiagram diagram)
        {
            diagram.AxisX.DateTimeScaleOptions.GridAlignment = DateTimeGridAlignment.Day;
            diagram.AxisX.DateTimeScaleOptions.MeasureUnit = DateTimeMeasureUnit.Day;
            diagram.AxisX.Label.Angle = -45;
            diagram.AxisX.Label.TextPattern = "{A:dd.MM}";
            diagram.AxisY.Label.TextPattern = "{V:n0}";
            diagram.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            diagram.AxisX.Title.Text = GetText("SentDate");
            diagram.AxisY.Title.Text = GetText("DashboardMessageCount");
            diagram.AxisX.Title.Visibility = diagram.AxisY.Title.Visibility = DevExpress.Utils.DefaultBoolean.True;
        }

        dashboardChart.Legend.Visibility = DevExpress.Utils.DefaultBoolean.False;

        if (data.Count == 0 || byDay.Values.All(v => v == 0))
            dashboardStatusLabel.Text = GetText("DashboardNoSms");
    }

    private void BuildTopOfficesGrid()
    {
        if (topOfficesGrid is null || topOfficesView is null) return;

        List<TopOfficeRow> top = officeSummaries
            .OrderByDescending(o => o.SentCount)
            .Take(8)
            .Select(o => new TopOfficeRow(o.OfficeDescription, o.SentCount, o.CustomerCount, o.DebtorCount))
            .ToList();

        // DataSource null yapıp sütunları temizle, sonra sütunları ekle, sonra DataSource ata.
        // Aksi hâlde DevExpress binding zinciri kopup sütunlar boş görünebilir.
        topOfficesGrid.DataSource = null;
        topOfficesView.Columns.Clear();

        AddTopOfficesColumn("OfficeName", GetText("DashboardColOffice"), 160);
        AddTopOfficesColumn("SentCount", GetText("DashboardKpiTotalSms"), 70);
        AddTopOfficesColumn("CustomerCount", GetText("DashboardKpiCustomers"), 70);
        AddTopOfficesColumn("DebtorCount", GetText("DatabaseDebtors"), 70);

        topOfficesGrid.DataSource = top;
        SpreadsheetGridStyle.FitColumns(topOfficesView);
        topOfficesView.OptionsView.ColumnAutoWidth = false;
        SpreadsheetGridStyle.Apply(topOfficesView);
    }

    internal void BuildDeliveryChart(IReadOnlyList<SmsLogEntry> entries)
    {
        entries=SmsHistory.Threads(entries).Select(thread=>thread.Result).ToArray();
        kpiSentValue.Text = entries.Count(entry => entry.ReportStatus == SmsLogStatus.Sent).ToString("n0");
        kpiUnsentValue.Text = entries.Count(entry => entry.ReportStatus is SmsLogStatus.NotSent or SmsLogStatus.Failed).ToString("n0");
        kpiAutomaticValue.Text = entries.Count(entry => AutomaticSmsPlanner.IsAutomatic(entry.Source) && entry.ReportStatus == SmsLogStatus.Sent).ToString("n0");
        kpiUnknownValue.Text = entries.Count(entry => entry.ReportStatus is SmsLogStatus.Unknown or SmsLogStatus.Pending).ToString("n0");
        if (dashboardDeliveryChart is null) return;
        dashboardDeliveryChart.Series.Clear();
        (SmsLogStatus Status, string Caption, Color Color)[] categories =
        [
            (SmsLogStatus.Sent, GetText("DeliveryTileSent"), SentFore),
            (SmsLogStatus.Failed, GetText("DeliveryTileFailed"), FailedFore),
            (SmsLogStatus.NotSent, GetText("DeliveryTileNotSent"), NotSentFore),
            (SmsLogStatus.Unknown, GetText("DeliveryTileUnknown"), UnknownFore),
            (SmsLogStatus.Pending, GetText("DeliveryTilePending"), UnknownFore)
        ];
        Series series = new(GetText("DashboardMessageCount"), ViewType.Bar)
        {
            ArgumentScaleType = ScaleType.Qualitative,
            LabelsVisibility = DevExpress.Utils.DefaultBoolean.True,
            CrosshairLabelPattern = "{A}: {V:n0} mesaj"
        };
        series.Label.TextPattern = "{A}: {V:n0} mesaj";
        foreach (var category in categories)
        {
            int count = entries.Count(entry => entry.ReportStatus == category.Status);
            series.Points.Add(new SeriesPoint(category.Caption, count) { Color = category.Color });
        }
        dashboardDeliveryChart.Series.Add(series);
        dashboardDeliveryChart.Legend.Visibility = DevExpress.Utils.DefaultBoolean.False;
        if (dashboardDeliveryChart.Diagram is XYDiagram diagram)
        {
            diagram.AxisY.WholeRange.AlwaysShowZeroLevel = true;
            diagram.AxisY.Label.TextPattern = "{V:n0}";
            diagram.AxisY.Title.Text = GetText("DashboardMessageCount");
            diagram.AxisY.Title.Visibility = DevExpress.Utils.DefaultBoolean.True;
        }
        dashboardDeliverySummary.Text = string.Join("  •  ", categories.Select(category =>
            $"{category.Caption}: {entries.Count(entry => entry.ReportStatus == category.Status):n0} mesaj"))
            + Environment.NewLine + GetText("DeliveryNote");
    }

    private void AddTopOfficesColumn(string fieldName, string caption, int width)
    {
        if (topOfficesView is null) return;
        var col = topOfficesView.Columns.AddField(fieldName);
        col.Caption = caption;
        col.Width = width;
        col.Visible = true;
        col.OptionsColumn.AllowEdit = false;
    }

    private void InvalidateDashboard() => dashboardLoaded = false;

    private sealed record TopOfficeRow(string OfficeName, int SentCount, int CustomerCount, int DebtorCount);
}
