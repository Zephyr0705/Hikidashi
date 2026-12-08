using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Hikidashi;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum PanelFilter
{
    All,
    Text,
    Image,
}


/// <summary>クリップボード画面全体。</summary>
public sealed class PanelViewModel : Observable
{
    private readonly HistoryStore _store;
    private readonly Dictionary<string, bool> _weekExpanded = new();
    private readonly Dictionary<DateTime, bool> _dayExpanded = new();
    private readonly HashSet<string> _selectedIds = new();
    private readonly List<string> _selectionOrder = new(); // 選んだ順（「順番に貼る」などで使う）
    private string? _anchorId;
    private PanelFilter _filter = PanelFilter.All;
    private string _statusText = "";

    public PanelViewModel(HistoryStore store)
    {
        _store = store;
    }

    public ObservableCollection<WeekGroupViewModel> Weeks { get; } = new();

    public bool IsEmpty => Weeks.Count == 0;

    public string StatusText
    {
        get => _statusText;
        private set { _statusText = value; OnChanged(); }
    }

    public PanelFilter Filter
    {
        get => _filter;
        set
        {
            if (_filter == value) return;
            _filter = value;
            OnChanged();
            Refresh();
        }
    }

    /// <summary>今のタブの名前（確認メッセージ用）。</summary>
    public string FilterLabel => _filter switch
    {
        PanelFilter.Text => "テキスト",
        PanelFilter.Image => "画像",
        _ => "",
    };

    public bool Paused { get; set; }

    private bool _pinnedOnly;
    private string _searchText = "";

    /// <summary>ピン留めだけを表示する。</summary>
    public bool PinnedOnly
    {
        get => _pinnedOnly;
        set
        {
            if (_pinnedOnly == value) return;
            _pinnedOnly = value;
            OnChanged();
            Refresh();
        }
    }

    /// <summary>検索する文字（テキストの中身と、コピー元のアプリ名から探す）。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            value ??= "";
            if (_searchText == value) return;
            _searchText = value;
            OnChanged();
            Refresh();
        }
    }

    /// <summary>検索・ピン留めで絞り込んでいる（このときは週・日をすべて開いて表示する）。</summary>
    public bool IsNarrowed => _pinnedOnly || _searchText.Trim().Length > 0;

    public string EmptyText => IsNarrowed
        ? (_pinnedOnly && _searchText.Trim().Length == 0
            ? "ピン留めした項目はありません。\n項目を右クリック →「ピン留めする」で、削除から守れます。"
            : "見つかりませんでした。")
        : "まだ履歴がありません。\nテキストや画像をコピーすると、ここに表示されます。";

    private int _totalCount;

    public void Refresh()
    {
        var items = _store.All.Where(Matches).ToList();
        _totalCount = items.Count;

        // もう無い項目は選択から外す
        var ids = items.Select(i => i.Id).ToHashSet();
        _selectedIds.IntersectWith(ids);
        _selectionOrder.RemoveAll(id => !_selectedIds.Contains(id));
        var narrowed = IsNarrowed;

        Weeks.Clear();
        var weekGroups = items
            .GroupBy(i => i.WeekKey)
            .OrderByDescending(g => g.Key, StringComparer.Ordinal);

        var first = true;
        foreach (var wg in weekGroups)
        {
            var days = wg
                .GroupBy(i => i.CreatedAt.Date)
                .OrderByDescending(g => g.Key)
                .Select(dg => new DayGroupViewModel(
                    dg.Key,
                    dg.OrderByDescending(i => i.CreatedAt)
                        .Select(i => new ItemViewModel(i, _store) { IsSelected = _selectedIds.Contains(i.Id) })
                        .ToList(),
                    narrowed || _dayExpanded.GetValueOrDefault(dg.Key, true),
                    (date, expanded) => _dayExpanded[date] = expanded))
                .ToList();

            var expanded = narrowed || (_weekExpanded.TryGetValue(wg.Key, out var e) ? e : first);
            Weeks.Add(new WeekGroupViewModel(wg.Key, days, expanded,
                (key, value) => _weekExpanded[key] = value));
            first = false;
        }

        UpdateStatus();
        OnChanged(nameof(IsEmpty));
        OnChanged(nameof(EmptyText));
        SelectionChanged?.Invoke();
    }

    private bool Matches(ClipItem item)
    {
        var kindOk = _filter switch
        {
            PanelFilter.Text => item.Kind == ClipKind.Text,
            PanelFilter.Image => item.Kind == ClipKind.Image,
            _ => true,
        };
        if (!kindOk) return false;
        if (_pinnedOnly && !item.Pinned) return false;
        return MatchesSearch(item, _searchText);
    }

    /// <summary>空白で区切った言葉がすべて含まれていれば一致（大文字・小文字、全角・半角は区別しない）。</summary>
    internal static bool MatchesSearch(ClipItem item, string search)
    {
        var words = Normalize(search).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return true;
        var haystack = Normalize((item.Text ?? "") + "\n" + (item.SourceApp ?? "") + "\n" + (item.Kind == ClipKind.Image ? "画像" : ""));
        return words.All(w => haystack.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string s) =>
        s.Normalize(System.Text.NormalizationForm.FormKC).Replace('\u3000', ' ');

    private void UpdateStatus()
    {
        var text = $"{_totalCount} 件";
        if (IsNarrowed) text = $"{_totalCount} 件が一致";
        if (_selectedIds.Count > 1) text += $"　・　{_selectedIds.Count} 件を選択中";
        if (Paused) text += "　・　履歴を一時停止中";
        StatusText = text;
    }

    // ───────────── 選択 ─────────────

    public int SelectedCount => _selectedIds.Count;

    public bool IsSelected(ItemViewModel vm) => _selectedIds.Contains(vm.Item.Id);

    /// <summary>選んでいる項目（選んだ順）。</summary>
    public List<ClipItem> SelectedItems
    {
        get
        {
            var byId = AllItemViewModels().ToDictionary(v => v.Item.Id, v => v.Item);
            return _selectionOrder.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        }
    }

    private void AddSelection(string id)
    {
        if (_selectedIds.Add(id)) _selectionOrder.Add(id);
    }

    private void ClearSelectionCore()
    {
        _selectedIds.Clear();
        _selectionOrder.Clear();
    }

    public void ClearSelection()
    {
        ClearSelectionCore();
        _anchorId = null;
        ApplySelection();
    }

    /// <summary>ふつうのクリック：その1つだけを選ぶ。</summary>
    public void SelectOnly(ItemViewModel vm)
    {
        ClearSelectionCore();
        AddSelection(vm.Item.Id);
        _anchorId = vm.Item.Id;
        ApplySelection();
    }

    /// <summary>Ctrl + クリック：選択を足したり外したりする。</summary>
    public void ToggleSelect(ItemViewModel vm)
    {
        if (_selectedIds.Remove(vm.Item.Id)) _selectionOrder.Remove(vm.Item.Id);
        else AddSelection(vm.Item.Id);
        _anchorId = vm.Item.Id;
        ApplySelection();
    }

    /// <summary>Shift + クリック：前に選んだ項目からここまでをまとめて選ぶ（開いている週・日のみ）。</summary>
    public void SelectRange(ItemViewModel vm)
    {
        var visible = VisibleItemViewModels().ToList();
        var from = visible.FindIndex(v => v.Item.Id == _anchorId);
        var to = visible.IndexOf(vm);
        if (from < 0 || to < 0)
        {
            SelectOnly(vm);
            return;
        }
        // 前に選んだ項目から、クリックした項目へ向かう順に選ぶ
        ClearSelectionCore();
        var step = from <= to ? 1 : -1;
        for (var i = from; i != to + step; i += step) AddSelection(visible[i].Item.Id);
        ApplySelection();
    }

    private IEnumerable<ItemViewModel> VisibleItemViewModels() =>
        Weeks.SelectMany(w => w.Days).SelectMany(d => d.Items);

    private IEnumerable<ItemViewModel> AllItemViewModels() =>
        Weeks.SelectMany(w => w.AllDays).SelectMany(d => d.AllItems);

    private void ApplySelection()
    {
        foreach (var v in AllItemViewModels()) v.IsSelected = _selectedIds.Contains(v.Item.Id);
        UpdateStatus();
        SelectionChanged?.Invoke();
    }

    /// <summary>選択が変わったとき（一覧を作り直したときも）。</summary>
    public event Action? SelectionChanged;

    /// <summary>最後に選んだ項目（読み取り・翻訳欄に表示する）。</summary>
    public ClipItem? CurrentItem
    {
        get
        {
            if (_selectionOrder.Count == 0) return null;
            var id = _selectionOrder[^1];
            return AllItemViewModels().FirstOrDefault(v => v.Item.Id == id)?.Item;
        }
    }
}

/// <summary>週の見出し（折りたたみ可）。</summary>
public sealed class WeekGroupViewModel : Observable
{
    private readonly IReadOnlyList<DayGroupViewModel> _days;
    private readonly Action<string, bool> _onToggle;
    private bool _isExpanded;

    public WeekGroupViewModel(string key, IReadOnlyList<DayGroupViewModel> days, bool expanded,
        Action<string, bool> onToggle)
    {
        Key = key;
        _days = days;
        _isExpanded = expanded;
        _onToggle = onToggle;
        Title = HistoryStore.WeekTitle(key);
        CountText = $"{days.Sum(d => d.AllItems.Count)} 件";
    }

    public string Key { get; }
    public string Title { get; }
    public string CountText { get; }

    /// <summary>閉じている週は中身を作らない（画像の読み込みを減らすため）。</summary>
    public IReadOnlyList<DayGroupViewModel> Days => _isExpanded ? _days : Array.Empty<DayGroupViewModel>();

    public IReadOnlyList<DayGroupViewModel> AllDays => _days;

    /// <summary>この週の項目すべて（今のタブで表示しているもの）。</summary>
    public List<ClipItem> AllClipItems => _days.SelectMany(d => d.AllItems).Select(v => v.Item).ToList();

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            _onToggle(Key, value);
            OnChanged();
            OnChanged(nameof(Days));
        }
    }
}

/// <summary>日の見出し（折りたたみ可）。</summary>
public sealed class DayGroupViewModel : Observable
{
    private static readonly string[] DayNames = { "日", "月", "火", "水", "木", "金", "土" };

    private readonly IReadOnlyList<ItemViewModel> _items;
    private readonly Action<DateTime, bool> _onToggle;
    private bool _isExpanded;

    public DayGroupViewModel(DateTime date, IReadOnlyList<ItemViewModel> items, bool expanded,
        Action<DateTime, bool> onToggle)
    {
        Date = date;
        _items = items;
        _isExpanded = expanded;
        _onToggle = onToggle;

        var label = date == DateTime.Today ? "　今日"
            : date == DateTime.Today.AddDays(-1) ? "　昨日"
            : "";
        ShortTitle = $"{date:M'/'d}（{DayNames[(int)date.DayOfWeek]}）";
        Title = ShortTitle + label;
        CountText = $"{items.Count} 件";
    }

    public DateTime Date { get; }
    public string Title { get; }
    public string ShortTitle { get; }
    public string CountText { get; }

    public IReadOnlyList<ItemViewModel> Items => _isExpanded ? _items : Array.Empty<ItemViewModel>();

    public IReadOnlyList<ItemViewModel> AllItems => _items;

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            _onToggle(Date, value);
            OnChanged();
            OnChanged(nameof(Items));
        }
    }
}

/// <summary>1つの項目（カード）。</summary>
public sealed class ItemViewModel : Observable
{
    private const int MaxThumbCache = 300;
    private static readonly Dictionary<string, BitmapSource> ThumbCache = new();
    private static readonly Queue<string> ThumbOrder = new();

    private readonly HistoryStore _store;
    private BitmapSource? _thumbnail;
    private bool _loading;

    public ItemViewModel(ClipItem item, HistoryStore store)
    {
        Item = item;
        _store = store;

        var meta = item.CreatedAt.ToString("HH:mm");
        if (!string.IsNullOrEmpty(item.SourceApp)) meta += "　" + item.SourceApp;
        Meta = meta;

        if (item.Kind == ClipKind.Text)
        {
            var text = (item.Text ?? "").TrimStart();
            DisplayText = text.Length > 300 ? text[..300] : text;
            ToolTipText = text.Length > 800 ? text[..800] + "…" : text;
        }
        else
        {
            DisplayText = "";
            ToolTipText = "画像";
        }
    }

    public ClipItem Item { get; }

    private bool _isSelected;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnChanged();
        }
    }
    public bool IsImage => Item.Kind == ClipKind.Image;
    public string DisplayText { get; }
    public string ToolTipText { get; }
    public string Meta { get; }
    public string KindLabel => IsImage ? "画像" : "テキスト";
    public Visibility PinVisibility => Item.Pinned ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TextVisibility => IsImage ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ImageVisibility => IsImage ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>縮小画像。初めて表示されるときに裏で読み込む。</summary>
    public BitmapSource? Thumbnail
    {
        get
        {
            if (!IsImage) return null;
            if (_thumbnail == null && ThumbCache.TryGetValue(Item.Id, out var cached)) _thumbnail = cached;
            if (_thumbnail == null && !_loading)
            {
                _loading = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
    }

    private async Task LoadThumbnailAsync()
    {
        var path = _store.GetImagePath(Item);
        var bmp = await Task.Run(() =>
        {
            try
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                bi.DecodePixelHeight = 220;
                bi.UriSource = new Uri(path);
                bi.EndInit();
                bi.Freeze();
                return (BitmapSource)bi;
            }
            catch (Exception ex)
            {
                Log.Error($"画像の読み込みに失敗：{path}", ex);
                return null;
            }
        });

        if (bmp == null) return;
        ThumbCache[Item.Id] = bmp;
        ThumbOrder.Enqueue(Item.Id);
        while (ThumbOrder.Count > MaxThumbCache) ThumbCache.Remove(ThumbOrder.Dequeue());

        _thumbnail = bmp;
        OnChanged(nameof(Thumbnail));
    }
}
