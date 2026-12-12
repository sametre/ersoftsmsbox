using System.Collections;
using DevExpress.XtraEditors;
using DevExpress.XtraEditors.Controls;
using DevExpress.XtraGrid;
using ERSoftSMSBox.Data;

namespace ERSoftSMSBox;

/// <summary>
/// The page bar under a table, as on Toplu SMS: « İlk, ‹ Önceki, the page number, Sonraki ›, Son » and the rows per page.
/// A list that is read whole is paged here with <see cref="Bind{T}"/>; its search filter applies to every page, not only
/// the open one. A list the database pages itself shows each page with <see cref="ShowServerPage{T}"/> and loads the
/// page asked for through <see cref="PageRequested"/>.
/// </summary>
internal sealed class GridPager
{
    private readonly GridControl grid;
    private Func<object, bool>? filter;
    private Action? rebuild;
    private Func<int, int, IList>? slice;
    private IEnumerable rows = Array.Empty<object>();
    private object? shownPage;
    private bool loaded;
    private bool populating;
    private bool busy;
    private bool rebuilding;
    private bool viewRefreshPending;

    internal GridPager(GridControl grid, string name, int pageSize = 100)
    {
        this.grid = grid;
        void Button(SimpleButton button, string suffix, string text, Func<int> page)
        {
            button.Name = name + suffix;
            button.Text = text;
            button.AutoSize = true;
            button.MinimumSize = new Size(60, 28);
            button.Click += async (_, _) => await GoToAsync(page());
        }
        Button(First, "FirstPage", "« İlk", () => 1);
        Button(Previous, "PreviousPage", "‹ Önceki", () => Number - 1);
        Button(Next, "NextPage", "Sonraki ›", () => Number + 1);
        Button(Last, "LastPage", "Son »", () => TotalPages);
        PageNumberEdit.Name = name + "PageNumber";
        PageNumberEdit.Width = 70;
        PageNumberEdit.Properties.IsFloatValue = false;
        PageNumberEdit.Properties.MinValue = PageNumberEdit.Properties.MaxValue = 1;
        PageNumberEdit.EditValue = 1;
        PageNumberEdit.AccessibleName = "Sayfa numarası";
        PageNumberEdit.EditValueChanged += async (_, _) =>
        {
            if (!populating) await GoToAsync(decimal.ToInt32(PageNumberEdit.Value));
        };
        PageSizeEdit.Name = name + "PageSize";
        PageSizeEdit.Width = 65;
        PageSizeEdit.AccessibleName = "Sayfadaki kayıt sayısı";
        PageSizeEdit.Properties.TextEditStyle = TextEditStyles.DisableTextEditor;
        PageSizeEdit.Properties.Items.AddRange(CustomerPageRequest.Sizes.Cast<object>().ToArray());
        PageSizeEdit.SelectedItem = CustomerPageRequest.Sizes.Contains(pageSize) ? pageSize : 100;
        PageSizeEdit.SelectedIndexChanged += async (_, _) =>
        {
            if (populating) return;
            if (PageRequested is { } request && loaded && !busy) { await request(1); return; }
            Number = 1;
            if (rebuild is not null) ShowPage();
            else UpdateControls();
        };
        Info.Name = name + "PageInfo";
        Info.AutoSizeMode = LabelAutoSizeMode.Default;
        Info.Margin = new Padding(6, 8, 3, 6);
        Info.ToolTip = "Arama tüm kayıtları kapsar. Müşteri listelerinde sütun filtresi açık sayfayı, raporlarda tüm sayfaları filtreler.";
        Toolbar = new FlowLayoutPanel
        {
            Name = name + "Pager", Dock = DockStyle.Bottom, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = true, Padding = new Padding(0, 3, 0, 0)
        };
        Toolbar.Controls.AddRange([First, Previous,
            new LabelControl { Text = "Sayfa", Margin = new Padding(6, 8, 3, 3) }, PageNumberEdit, Next, Last,
            new LabelControl { Text = "Kayıt / sayfa", Margin = new Padding(8, 8, 3, 3) }, PageSizeEdit, Info]);
        Host = new Panel { Name = name + "Host", Dock = DockStyle.Fill, MinimumSize = grid.MinimumSize };
        Host.Controls.Add(Toolbar);
        Host.Controls.Add(grid);
        grid.BringToFront();
        if(grid.MainView is DevExpress.XtraGrid.Views.Grid.GridView view)
        {
            view.CustomDrawRowIndicator+=(_,e)=>{if(e.Info.IsRowIndicator&&e.RowHandle>=0)e.Info.DisplayText=((long)(Number-1)*Size+e.RowHandle+1).ToString("n0");};
            void RefreshWholeList()
            {
                if(populating||rebuilding||!Bound||rebuild is null)return;
                if(viewRefreshPending||!grid.IsHandleCreated)return;
                viewRefreshPending=true;
                grid.BeginInvoke(new Action(()=>
                {
                    viewRefreshPending=false;
                    if(grid.IsDisposed||!Bound||rebuild is null)return;
                    rebuild();Number=1;ShowPage();
                }));
            }
            view.ColumnFilterChanged+=(_,_)=>RefreshWholeList();
            view.EndSorting+=(_,_)=>RefreshWholeList();
        }
        UpdateControls();
    }

    /// <summary>The table and its page bar; put this where the table was.</summary>
    internal Panel Host { get; }
    internal FlowLayoutPanel Toolbar { get; }
    internal SimpleButton First { get; } = new();
    internal SimpleButton Previous { get; } = new();
    internal SimpleButton Next { get; } = new();
    internal SimpleButton Last { get; } = new();
    internal SpinEdit PageNumberEdit { get; } = new();
    internal ComboBoxEdit PageSizeEdit { get; } = new();
    internal LabelControl Info { get; } = new();

    /// <summary>The open page, from 1.</summary>
    internal int Number { get; private set; } = 1;
    internal bool ShowAll { get; set; }
    internal int Size => ShowAll ? int.MaxValue : PageSizeEdit.SelectedItem as int? ?? 100;

    /// <summary>The rows the filters let through, on all pages.</summary>
    internal long TotalCount { get; private set; }
    internal int TotalPages => (int)Math.Min(int.MaxValue, Math.Max(1, (TotalCount + Size - 1) / Size));

    /// <summary>Set for a list the database pages: loads the page with this number (1 after the page size changed).</summary>
    internal Func<int, Task>? PageRequested { get; set; }

    /// <summary>Text added after the page information, such as how many rows are checked.</summary>
    internal Func<string>? ExtraInfo { get; set; }

    /// <summary>What the rows are called in the page information.</summary>
    internal string Unit { get; set; } = "kayıt";

    /// <summary>Raised after another page was put on the table.</summary>
    internal event EventHandler? PageShown;

    /// <summary>While true (a load or a send is running) the page cannot be changed.</summary>
    internal bool Busy
    {
        get => busy;
        set { busy = value; UpdateControls(); }
    }

    /// <summary>Whether the table shows the rows this pager put there (and not rows set from elsewhere).</summary>
    private bool Bound => rebuild is not null && ReferenceEquals(grid.DataSource, shownPage);

    /// <summary>Pages a list read in full. The open page is kept when <paramref name="keepPage"/> (after a reload).</summary>
    internal void Bind<T>(IEnumerable<T> all, bool keepPage = false)
    {
        List<T> source = all.ToList();
        rebuild = () =>
        {
            IEnumerable<T> query=filter is null?source:source.Where(row=>row is not null&&filter(row));
            if(grid.MainView is DevExpress.XtraGrid.Views.Grid.GridView view)
            {
                if(view.ActiveFilterCriteria is {} criteria)
                {
                    var evaluator=new DevExpress.Data.Filtering.Helpers.ExpressionEvaluator(System.ComponentModel.TypeDescriptor.GetProperties(typeof(T)),criteria);
                    query=query.Where(row=>row is not null&&evaluator.Fit(row));
                }
                IOrderedEnumerable<T>? sorted=null;
                foreach(DevExpress.XtraGrid.Columns.GridColumnSortInfo order in view.SortInfo)
                {
                    var property=System.ComponentModel.TypeDescriptor.GetProperties(typeof(T))[order.Column.FieldName];
                    if(property is null)continue;
                    Func<T,object?> key=row=>property.GetValue(row);
                    bool descending=order.SortOrder==DevExpress.Data.ColumnSortOrder.Descending;
                    sorted=sorted is null?(descending?query.OrderByDescending(key):query.OrderBy(key)):(descending?sorted.ThenByDescending(key):sorted.ThenBy(key));
                }
                if(sorted is not null)query=sorted;
            }
            List<T> shown=query.ToList();
            rows = shown;
            TotalCount = shown.Count;
            slice = (skip, take) => shown.Skip(skip).Take(take).ToList();
        };
        loaded = true;
        if (!keepPage) Number = 1;
        rebuild();
        ShowPage();
    }

    /// <summary>Filters the whole list (all pages) and opens the first page; null shows every row.</summary>
    internal void SetFilter(Func<object, bool>? predicate)
    {
        bool bound = Bound;
        filter = predicate;
        if (!bound) return;
        rebuild!();
        Number = 1;
        ShowPage();
    }

    /// <summary>Shows one page read from the database.</summary>
    internal void ShowServerPage<T>(IReadOnlyList<T> items, int number, long totalCount)
    {
        rebuild = null;
        slice = null;
        rows = items;
        TotalCount = totalCount;
        Number = Math.Max(1, number);
        loaded = true;
        grid.DataSource = shownPage = items.ToList();
        UpdateControls();
    }

    /// <summary>Empties the table: the list must be read again.</summary>
    internal void Clear()
    {
        rebuild = null;
        slice = null;
        rows = Array.Empty<object>();
        TotalCount = 0;
        Number = 1;
        loaded = false;
        grid.DataSource = shownPage = null;
        UpdateControls();
    }

    /// <summary>
    /// The rows of every page the filters let through, in list order (for a list read in full); for a list the database
    /// pages, the rows of the open page. When the table's rows were set from elsewhere, those rows.
    /// </summary>
    internal List<T> Rows<T>()
        => (ReferenceEquals(grid.DataSource, shownPage) ? rows : grid.DataSource as IEnumerable ?? Array.Empty<object>()).OfType<T>().ToList();

    private void ShowPage()
    {
        Number = Math.Clamp(Number, 1, TotalPages);
        rebuilding=true;
        try{grid.DataSource = shownPage = slice?.Invoke((Number - 1) * Size, Size);UpdateControls();}
        finally{rebuilding=false;}
        PageShown?.Invoke(this, EventArgs.Empty);
    }

    private async Task GoToAsync(int number)
    {
        if (busy || !loaded || number < 1 || number > TotalPages || number == Number)
        {
            UpdateControls();
            return;
        }
        if (PageRequested is { } request)
        {
            await request(number);
            return;
        }
        if (rebuild is null) return;
        Number = number;
        ShowPage();
    }

    internal void UpdateControls()
    {
        foreach (Control control in Toolbar.Controls) control.Visible = !ShowAll || control == Info;
        bool ready = loaded && !busy;
        First.Enabled = Previous.Enabled = ready && Number > 1;
        Next.Enabled = Last.Enabled = ready && Number < TotalPages;
        PageNumberEdit.Enabled = ready && TotalCount > 0;
        PageSizeEdit.Enabled = !busy;
        populating = true;
        try
        {
            PageNumberEdit.Properties.MaxValue = TotalPages;
            PageNumberEdit.EditValue = Number;
        }
        finally { populating = false; }
        long first = TotalCount == 0 ? 0 : (long)(Number - 1) * Size + 1;
        long last = Math.Min(TotalCount, (long)Number * Size);
        Info.Text = !loaded ? "Liste henüz yüklenmedi."
            : (ShowAll ? $"{TotalCount:n0} {Unit} · Tüm kayıtlar" : $"Sayfa {Number:n0} / {TotalPages:n0} · {first:n0}–{last:n0} / {TotalCount:n0} {Unit}") + (ExtraInfo?.Invoke() ?? "");
    }
}
