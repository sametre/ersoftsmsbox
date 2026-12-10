using DevExpress.Utils;
using DevExpress.XtraGrid.Views.Grid;

namespace ERSoftSMSBox;

internal static class SpreadsheetGridStyle
{
    internal static void Apply(GridView view)
    {
        view.OptionsView.ColumnAutoWidth=false;
        view.OptionsView.ShowHorizontalLines=DefaultBoolean.True;
        view.OptionsView.ShowVerticalLines=DefaultBoolean.True;
        view.OptionsView.ShowIndicator=true;
        view.OptionsView.EnableAppearanceEvenRow=true;
        view.OptionsView.ColumnHeaderAutoHeight=DefaultBoolean.True;
        view.IndicatorWidth=62;
        view.RowHeight=30;
        view.ColumnPanelRowHeight=40;
        view.Appearance.Row.Font=new Font("Segoe UI",10);
        view.Appearance.HeaderPanel.Font=new Font("Segoe UI Semibold",10);
        view.Appearance.HeaderPanel.TextOptions.WordWrap=WordWrap.Wrap;
        view.Appearance.Row.TextOptions.Trimming=Trimming.None;
        view.Appearance.EvenRow.BackColor=Color.FromArgb(246,249,252);
        view.Appearance.HorzLine.BackColor=view.Appearance.VertLine.BackColor=Color.FromArgb(224,230,238);
        view.CustomDrawRowIndicator+=(_,e)=>{if(e.Info.IsRowIndicator&&e.RowHandle>=0)e.Info.DisplayText=(e.RowHandle+1).ToString("n0");};
        if(view.GridControl is {} grid&&grid.ContextMenuStrip is null)
        {
            ContextMenuStrip menu=new();
            menu.Items.Add("Seçili satırları kopyala",null,(_,_)=>view.CopyToClipboard());
            menu.Items.Add("Sütunları içeriğe göre genişlet",null,(_,_)=>FitColumns(view));
            grid.ContextMenuStrip=menu;
            grid.Disposed+=(_,_)=>menu.Dispose();
        }
    }

    internal static void FitColumns(GridView view)
    {
        view.BestFitColumns();
        foreach(DevExpress.XtraGrid.Columns.GridColumn column in view.Columns)
        {
            string format=column.DisplayFormat.FormatString;
            int minimum=format.Contains('2')&&column.DisplayFormat.FormatType==FormatType.Numeric ? 160
                :column.DisplayFormat.FormatType==FormatType.Numeric ? 110
                :column.DisplayFormat.FormatType==FormatType.DateTime ? (format.Contains("HH")?175:140)
                :column.FieldName.Contains("Phone",StringComparison.OrdinalIgnoreCase)?155
                :column.FieldName.Contains("Name",StringComparison.OrdinalIgnoreCase)||column.FieldName.Contains("Description",StringComparison.OrdinalIgnoreCase)?210:125;
            column.MinWidth=Math.Max(column.MinWidth,minimum);
            column.Width=Math.Max(column.Width,minimum);
        }
    }
}
