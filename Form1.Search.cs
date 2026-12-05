using System.Collections;
using DevExpress.XtraEditors;
using ERSoftSMSBox.Data;
using DevExpress.XtraGrid.Views.Grid;
using ERSoftSMSBox.Integrations;
using ERSoftSMSBox.Messaging;

namespace ERSoftSMSBox;

public partial class Form1
{
    private readonly Dictionary<string, GridSearch> gridSearches = new(StringComparer.Ordinal);
    private string? officeOperationKey;
    private bool officeOperationSuperseded;

    /// <summary>
    /// The single search box of a list screen. Typing filters the rows on screen immediately; the database is asked
    /// again (after a short pause) only when the rows on screen cannot contain every match.
    /// </summary>
    private sealed class GridSearch(string key, TextEdit box, GridView view, Func<object, SearchQuery, bool> matches, Func<Task> reload)
    {
        internal string Key { get; } = key;
        internal TextEdit Box { get; } = box;
        internal GridView View { get; } = view;
        internal Func<object, SearchQuery, bool> Matches { get; } = matches;
        internal Func<Task> Reload { get; } = reload;
        internal SearchQuery Query { get; set; } = SearchQuery.Empty;

        /// <summary>The query the rows were loaded with; null while the rows did not come from the database.</summary>
        internal SearchQuery? Loaded { get; set; }

        /// <summary>True when the last load returned every matching row (no row limit was hit).</summary>
        internal bool LoadedComplete { get; set; }
        internal bool ServerPaging { get; set; }

        /// <summary>The page bar of a list read in full: the search is applied to all its pages.</summary>
        internal GridPager? Pager { get; set; }

        /// <summary>A further filter of a paged list (such as the office/day picked in a summary), applied with the search.</summary>
        internal Func<object, bool>? ExtraFilter { get; set; }

        internal string LoadStatus { get; set; } = "";
        internal System.Windows.Forms.Timer Timer { get; } = new() { Interval = 350 };

        /// <summary>
        /// The checked rows of a multi-select list. The grid forgets its selection whenever the filter changes, so
        /// the checks are kept here and put back: a customer stays checked while another one is searched.
        /// </summary>
        internal HashSet<object>? Selection { get; init; }

        /// <summary>The rows the selection was last synchronized with; other rows have not been seen by the user yet.</summary>
        internal object? SelectionSource { get; set; }

        /// <summary>True while the selection is being put back, so the grid's events do not change it.</summary>
        internal bool Restoring { get; set; }

        /// <summary>The query of the load that is running for this list, if any.</summary>
        internal SearchQuery? Loading { get; set; }
    }

    /// <summary>Gets the search of a screen (used by tests).</summary>
    internal TextEdit SearchBox(string key) => gridSearches[key].Box;

    private GridSearch AttachGridSearch(string key, TextEdit box, GridView view, Func<object, SearchQuery, bool> matches,
        Func<Task> reload, Action? changed = null)
    {
        GridSearch search = new(key, box, view, matches, reload) { Selection = view.OptionsSelection.MultiSelect ? [] : null };
        gridSearches[key] = search;
        box.Properties.MaxLength = 100;
        box.Properties.NullValuePrompt = GetText("SearchPrompt");
        box.Properties.NullValuePromptShowForEmptyValue = true;
        box.ToolTip = GetText("SearchTip");
        // One search box per screen: the grid's own find panel would search differently and confuse.
        view.OptionsFind.AlwaysVisible = false;
        view.OptionsFind.AllowFindPanel = false;
        view.CustomRowFilter += (_, e) =>
        {
            if (search.Query.IsEmpty || view.GridControl?.DataSource is not IList rows
                || e.ListSourceRow < 0 || e.ListSourceRow >= rows.Count || rows[e.ListSourceRow] is not object row)
            {
                return;
            }
            e.Visible = search.Matches(row, search.Query);
            e.Handled = true;
        };
        if (search.Selection is { } selection)
        {
            view.DataSourceChanged += (_, _) => RestoreSelection(search);
            view.SelectionChanged += (_, _) =>
            {
                if (search.Restoring) return;
                if (!ReferenceEquals(view.GridControl?.DataSource, search.SelectionSource))
                {
                    // New rows: the user has not changed anything yet, so only put the kept checks back.
                    RestoreSelection(search);
                }
                else
                {
                    for (int handle = 0; handle < view.DataRowCount; handle++)
                    {
                        if (view.GetRow(handle) is not object row) continue;
                        if (view.IsRowSelected(handle)) selection.Add(row);
                        else selection.Remove(row);
                    }
                }
                changed?.Invoke();
            };
        }
        box.EditValueChanged += (_, _) =>
        {
            search.Query = SearchQuery.Parse(box.Text);
            RefreshSearchRows(search);
            ShowSearchStatus(search);
            changed?.Invoke();
            search.Timer.Stop();
            if (NeedsServerSearch(search)) search.Timer.Start();
        };
        box.KeyDown += async (_, e) =>
        {
            if (e.KeyCode != Keys.Enter) return;
            e.SuppressKeyPress = true;
            search.Timer.Stop();
            await RunGridSearchAsync(search, force: true);
        };
        search.Timer.Tick += async (_, _) =>
        {
            search.Timer.Stop();
            await RunGridSearchAsync(search);
        };
        Disposed += (_, _) => search.Timer.Dispose();

        return search;
    }

    private bool NeedsServerSearch(GridSearch search)
    {
        if (connectedDatabase is null || IsDisposed) return false;
        if (search.Loaded is null) return true;
        if (search.ServerPaging) return !search.Query.SameAs(search.Loaded);

        return search.LoadedComplete ? !search.Query.Narrows(search.Loaded) : !search.Query.SameAs(search.Loaded);
    }

    private async Task RunGridSearchAsync(GridSearch search, bool force = false)
    {
        if (IsDisposed || connectedDatabase is null || !force && !NeedsServerSearch(search)) return;
        // A screen that is not open loads when it is opened (the menu marks it as not loaded).
        if (!officesPanel.Visible || activeOfficePageKey != search.Key) return;
        if (officeBusy)
        {
            // A load of this list with the same text is already running: its result is what is needed.
            if (officeOperationKey == search.Key && search.Loading is { } loading && loading.SameAs(search.Query)) return;
            // A load of the same screen is outdated by the new text: stop it and search again when it has ended.
            if (officeOperationKey == search.Key && officeOperation is { } running)
            {
                officeOperationSuperseded = true;
                running.Cancel();
            }
            search.Timer.Start();
            return;
        }
        await search.Reload();
    }

    /// <summary>
    /// Reads a list from the database with the text in its search box.
    /// </summary>
    private Task<bool> RunSearchLoadAsync(GridSearch search, Func<SearchQuery, CancellationToken, Task> work)
        => RunOfficeOperationAsync(search.Key, async token =>
        {
            SearchQuery query = search.Query;
            search.Loading = query;
            try
            {
                await work(query, token);
            }
            finally
            {
                search.Loading = null;
            }
        });

    /// <summary>
    /// Records which query the rows on screen were loaded with and shows the result count.
    /// </summary>
    private void MarkSearchLoaded(GridSearch search, SearchQuery query, bool complete, string status)
    {
        search.Loaded = query;
        search.LoadedComplete = complete;
        search.LoadStatus = status;
        RefreshSearchRows(search);
        ShowSearchStatus(search);
        // The user may have kept typing while the rows were loading.
        if (!search.Query.SameAs(query) && NeedsServerSearch(search)) search.Timer.Start();
    }

    /// <summary>
    /// The rows on screen no longer apply (another office or category, or a new connection): forget them and their checks.
    /// </summary>
    private static void ResetSearchLoaded(GridSearch search)
    {
        search.Loaded = null;
        search.LoadedComplete = false;
        search.LoadStatus = "";
        ClearGridSelection(search);
    }

    /// <summary>Applies the search filter again and puts the kept checks back on the rows still shown.</summary>
    private static void RefreshSearchRows(GridSearch search)
    {
        search.Restoring = true;
        try
        {
            if (search.Pager is { } pager && !search.ServerPaging)
            {
                Func<object, bool>? extra = search.ExtraFilter;
                SearchQuery query = search.Query;
                pager.SetFilter(query.IsEmpty && extra is null ? null
                    : row => (query.IsEmpty || search.Matches(row, query)) && (extra?.Invoke(row) ?? true));
            }
            search.View.RefreshData();
        }
        finally { search.Restoring = false; }
        RestoreSelection(search);
    }

    private static void RestoreSelection(GridSearch search)
    {
        if (search.Selection is not { } selection) return;
        GridView view = search.View;
        search.Restoring = true;
        try
        {
            search.SelectionSource = view.GridControl?.DataSource;
            view.BeginSelection();
            try
            {
                view.ClearSelection();
                if (selection.Count > 0)
                {
                    for (int handle = 0; handle < view.DataRowCount; handle++)
                    {
                        if (view.GetRow(handle) is object row && selection.Contains(row)) view.SelectRow(handle);
                    }
                }
            }
            finally { view.EndSelection(); }
        }
        finally { search.Restoring = false; }
    }

    /// <summary>Unchecks every row, also the ones the search hides.</summary>
    private static void ClearGridSelection(GridSearch search)
    {
        if (search.Selection is not { } selection) return;
        selection.Clear();
        RestoreSelection(search);
    }

    /// <summary>
    /// The checked rows: those in the list in list order, then checked rows of an earlier search that are no longer listed.
    /// </summary>
    private static List<T> SelectedRows<T>(GridSearch search) where T : class
    {
        if (search.Selection is not { Count: > 0 } selection) return [];
        List<T> rows = [];
        HashSet<object> listed = [];
        if (search.View.GridControl?.DataSource is IList source)
        {
            foreach (object? row in source)
            {
                if (row is T item && selection.Contains(item) && listed.Add(item)) rows.Add(item);
            }
        }
        rows.AddRange(selection.OfType<T>().Where(item => !listed.Contains(item)));

        return rows;
    }

    /// <summary>Gets how many checked rows the search currently hides or the list no longer contains.</summary>
    private static int HiddenSelectionCount(GridSearch search)
        => search.Selection is { Count: > 0 } selection ? Math.Max(0, selection.Count - search.View.SelectedRowsCount) : 0;

    private void ShowSearchStatus(GridSearch search)
    {
        if (search.LoadStatus.Length == 0 || !tabStatus.TryGetValue(search.Key, out LabelControl? status)) return;
        status.Text = search.Query.IsEmpty ? search.LoadStatus
            : IntegrationText.Format("SearchStatus", search.LoadStatus,
                search.Pager is { } pager && !search.ServerPaging ? pager.TotalCount : search.View.DataRowCount, search.Query.Text);
    }

    private static bool MatchesCustomer(object row, SearchQuery query) => row is SmsRecipient recipient && query.Matches(recipient);

    private static bool MatchesPhone(object row, SearchQuery query)
        => row is PhoneEntry phone && query.Matches($"{phone.CustomerCode} {phone.FullName} {phone.OfficeDescription} {phone.Description}", phone.Phone);
}
