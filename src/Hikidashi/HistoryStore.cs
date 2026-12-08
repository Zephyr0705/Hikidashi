using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Hikidashi;

/// <summary>
/// 履歴の保存と読み込み。
/// 週ごとのフォルダに分けて保存する：
///   History\2026-W50\items.json
///   History\2026-W50\images\*.png
/// 週は ISO 8601 の週（月曜はじまり）。
/// 削除したものは History\_Trash\ に移し、一定期間は元に戻せる。
/// </summary>
public sealed class HistoryStore
{
    private const string ItemsFileName = "items.json";
    private const string TrashDirName = "_Trash";
    private const string BatchFileName = "batch.json";

    private readonly Dictionary<string, List<ClipItem>> _weeks = new();
    private readonly List<TrashBatch> _trash = new();
    private ClipItem? _latest;

    // 列挙値は文字列で保存する（AppSettings.JsonOptions に含まれている）
    private static readonly JsonSerializerOptions JsonOptions = AppSettings.JsonOptions;

    public string Root { get; }

    public string TrashRoot => Path.Combine(Root, TrashDirName);

    /// <summary>履歴やごみ箱が変わったとき（UI スレッドで呼ばれる）。</summary>
    public event Action? Changed;

    public HistoryStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(Root);
        Load();
        LoadTrash();
    }

    public IEnumerable<ClipItem> All => _weeks.Values.SelectMany(w => w);

    public int Count => _weeks.Values.Sum(w => w.Count);

    public ClipItem? Latest => _latest;

    /// <summary>ごみ箱の中身（新しい順）。</summary>
    public IReadOnlyList<TrashBatch> Trash => _trash;

    public static string WeekKeyOf(DateTime date) =>
        $"{ISOWeek.GetYear(date)}-W{ISOWeek.GetWeekOfYear(date):00}";

    /// <summary>"2026-W50" → その週の月曜日。</summary>
    public static bool TryParseWeekKey(string key, out DateTime monday)
    {
        monday = default;
        var parts = key.Split("-W");
        if (parts.Length != 2
            || !int.TryParse(parts[0], out var year)
            || !int.TryParse(parts[1], out var week)
            || week < 1 || week > ISOWeek.GetWeeksInYear(year))
            return false;
        monday = ISOWeek.ToDateTime(year, week, DayOfWeek.Monday);
        return true;
    }

    /// <summary>"2026-W50（12/7〜12/13）"</summary>
    public static string WeekTitle(string key) =>
        TryParseWeekKey(key, out var monday)
            ? $"{key}（{monday:M'/'d}〜{monday.AddDays(6):M'/'d}）"
            : key;

    public string GetImagePath(ClipItem item) =>
        Path.Combine(Root, item.WeekKey, (item.ImageFile ?? "").Replace('/', Path.DirectorySeparatorChar));

    public static string HashOf(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    public static string HashOf(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data));

    // ───────────── 追加 ─────────────

    public void AddText(string text, string hash, string? sourceApp)
    {
        var item = new ClipItem
        {
            Kind = ClipKind.Text,
            CreatedAt = DateTime.Now,
            Text = text,
            Hash = hash,
            SourceApp = sourceApp,
        };
        Add(item);
    }

    public async Task AddImageAsync(byte[] png, string hash, string? sourceApp)
    {
        var now = DateTime.Now;
        var item = new ClipItem
        {
            Kind = ClipKind.Image,
            CreatedAt = now,
            Hash = hash,
            SourceApp = sourceApp,
            WeekKey = WeekKeyOf(now),
        };
        item.ImageFile = $"images/{now:yyyyMMdd_HHmmss}_{item.Id[..8]}.png";

        var path = GetImagePath(item);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, png);
        Add(item);
    }

    private void Add(ClipItem item)
    {
        item.WeekKey = WeekKeyOf(item.CreatedAt);
        if (!_weeks.TryGetValue(item.WeekKey, out var list))
        {
            list = new List<ClipItem>();
            _weeks[item.WeekKey] = list;
        }
        list.Add(item);
        _latest = item;
        SaveWeek(item.WeekKey);
        Changed?.Invoke();
    }

    // ───────────── ピン留め ─────────────

    /// <summary>ピン留めを付ける／外す。ピン留めした項目は、日・週・期間の削除から守られる。</summary>
    public void SetPinned(IEnumerable<ClipItem> items, bool pinned)
    {
        var touched = new HashSet<string>();
        foreach (var item in items)
        {
            if (item.Pinned == pinned || !_weeks.ContainsKey(item.WeekKey)) continue;
            item.Pinned = pinned;
            touched.Add(item.WeekKey);
        }
        if (touched.Count == 0) return;
        foreach (var key in touched) SaveWeek(key);
        Changed?.Invoke();
    }

    // ───────────── 削除・ごみ箱 ─────────────

    /// <summary>項目をごみ箱へ移す。何も消さなかったときは null。</summary>
    public TrashBatch? Delete(IEnumerable<ClipItem> items, string description)
    {
        var targets = items
            .Distinct()
            .Where(i => _weeks.TryGetValue(i.WeekKey, out var list) && list.Contains(i))
            .ToList();
        if (targets.Count == 0) return null;

        var now = DateTime.Now;
        var id = $"{now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}"[..24];
        var batch = new TrashBatch
        {
            Id = id,
            DeletedAt = now,
            Description = description,
            Dir = Path.Combine(TrashRoot, id),
        };
        Directory.CreateDirectory(batch.Dir);

        // 1) 画像をごみ箱へ移す
        foreach (var item in targets)
        {
            var entry = new TrashEntry { Item = item, WeekKey = item.WeekKey };
            if (item.Kind == ClipKind.Image && item.ImageFile != null)
            {
                var src = GetImagePath(item);
                if (File.Exists(src))
                {
                    var name = $"{item.WeekKey}_{Path.GetFileName(src)}";
                    var dst = Path.Combine(batch.Dir, "images", name);
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Move(src, dst);
                        entry.TrashImageFile = "images/" + name;
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"画像をごみ箱へ移せませんでした：{src}", ex);
                    }
                }
            }
            batch.Entries.Add(entry);
        }

        // 2) ごみ箱の記録を先に書く（途中で落ちても項目が消えないように）
        SaveBatch(batch);

        // 3) 週の記録から外す
        var touched = new HashSet<string>();
        foreach (var item in targets)
        {
            _weeks[item.WeekKey].Remove(item);
            touched.Add(item.WeekKey);
        }
        foreach (var key in touched) SaveOrRemoveWeek(key);

        _trash.Insert(0, batch);
        _latest = All.MaxBy(i => i.CreatedAt);
        Changed?.Invoke();
        return batch;
    }

    /// <summary>ごみ箱から元に戻す。</summary>
    public void Restore(TrashBatch batch)
    {
        if (!_trash.Contains(batch)) return;

        var touched = new HashSet<string>();
        foreach (var entry in batch.Entries)
        {
            var item = entry.Item;
            item.WeekKey = entry.WeekKey;

            if (entry.TrashImageFile != null)
            {
                var src = Path.Combine(batch.Dir, entry.TrashImageFile.Replace('/', Path.DirectorySeparatorChar));
                var dst = GetImagePath(item);
                try
                {
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        File.Move(src, dst);
                    }
                }
                catch (Exception ex)
                {
                    Log.Error($"画像を元に戻せませんでした：{src}", ex);
                }
            }

            if (!_weeks.TryGetValue(item.WeekKey, out var list))
            {
                list = new List<ClipItem>();
                _weeks[item.WeekKey] = list;
            }
            if (list.All(i => i.Id != item.Id)) list.Add(item);
            touched.Add(item.WeekKey);
        }

        foreach (var key in touched)
        {
            _weeks[key].Sort((a, b) => a.CreatedAt.CompareTo(b.CreatedAt));
            SaveWeek(key);
        }

        TryDeleteDirectory(batch.Dir);
        _trash.Remove(batch);
        _latest = All.MaxBy(i => i.CreatedAt);
        Changed?.Invoke();
    }

    /// <summary>ごみ箱から完全に削除する。</summary>
    public void Purge(TrashBatch batch)
    {
        TryDeleteDirectory(batch.Dir);
        _trash.Remove(batch);
        Changed?.Invoke();
    }

    public void PurgeAll()
    {
        foreach (var b in _trash.ToList()) TryDeleteDirectory(b.Dir);
        _trash.Clear();
        Changed?.Invoke();
    }

    /// <summary>保存期間を過ぎたごみ箱の中身を完全に削除する。</summary>
    public void PurgeExpired(int retentionDays)
    {
        var limit = DateTime.Now.AddDays(-retentionDays);
        var expired = _trash.Where(b => b.DeletedAt < limit).ToList();
        if (expired.Count == 0) return;
        foreach (var b in expired)
        {
            TryDeleteDirectory(b.Dir);
            _trash.Remove(b);
        }
        Changed?.Invoke();
    }

    // ───────────── 使用容量 ─────────────

    public List<WeekUsage> GetUsage()
    {
        return _weeks
            .Select(kv => new WeekUsage(
                kv.Key,
                kv.Value.Count,
                kv.Value.Count(i => i.Kind == ClipKind.Image),
                DirectorySize(Path.Combine(Root, kv.Key))))
            .OrderByDescending(u => u.WeekKey, StringComparer.Ordinal)
            .ToList();
    }

    public long TrashSize() => DirectorySize(TrashRoot);

    public long BatchSize(TrashBatch batch) => DirectorySize(batch.Dir);

    private static long DirectorySize(string dir)
    {
        if (!Directory.Exists(dir)) return 0;
        long total = 0;
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories))
                total += f.Length;
        }
        catch (Exception ex)
        {
            Log.Error($"容量の計算に失敗：{dir}", ex);
        }
        return total;
    }

    // ───────────── 読み書き ─────────────

    private void Load()
    {
        foreach (var dir in Directory.EnumerateDirectories(Root))
        {
            var key = Path.GetFileName(dir);
            if (!TryParseWeekKey(key, out _)) continue;

            var file = Path.Combine(dir, ItemsFileName);
            if (!File.Exists(file)) continue;
            try
            {
                var items = JsonSerializer.Deserialize<List<ClipItem>>(File.ReadAllText(file), JsonOptions) ?? new();
                foreach (var i in items) i.WeekKey = key;
                _weeks[key] = items;
            }
            catch (Exception ex)
            {
                // 壊れたファイルは上書きしないよう、その週は読み込まずに残す
                Log.Error($"履歴の読み込みに失敗：{file}", ex);
            }
        }
        _latest = All.MaxBy(i => i.CreatedAt);
    }

    private void LoadTrash()
    {
        if (!Directory.Exists(TrashRoot)) return;
        foreach (var dir in Directory.EnumerateDirectories(TrashRoot))
        {
            var file = Path.Combine(dir, BatchFileName);
            if (!File.Exists(file)) continue;
            try
            {
                var batch = JsonSerializer.Deserialize<TrashBatch>(File.ReadAllText(file), JsonOptions);
                if (batch == null) continue;
                batch.Dir = dir;
                _trash.Add(batch);
            }
            catch (Exception ex)
            {
                Log.Error($"ごみ箱の読み込みに失敗：{file}", ex);
            }
        }
        _trash.Sort((a, b) => b.DeletedAt.CompareTo(a.DeletedAt));
    }

    private void SaveWeek(string key)
    {
        var dir = Path.Combine(Root, key);
        Directory.CreateDirectory(dir);
        WriteJsonAtomic(Path.Combine(dir, ItemsFileName), _weeks[key]);
    }

    /// <summary>空になった週は記録とフォルダを片付ける。</summary>
    private void SaveOrRemoveWeek(string key)
    {
        if (_weeks[key].Count > 0)
        {
            SaveWeek(key);
            return;
        }

        _weeks.Remove(key);
        var dir = Path.Combine(Root, key);
        try
        {
            var file = Path.Combine(dir, ItemsFileName);
            if (File.Exists(file)) File.Delete(file);
            // 中身が残っていれば消さない（念のため、再帰削除はしない）
            var images = Path.Combine(dir, "images");
            if (Directory.Exists(images) && !Directory.EnumerateFileSystemEntries(images).Any()) Directory.Delete(images);
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch (Exception ex)
        {
            Log.Error($"空の週フォルダを片付けられませんでした：{dir}", ex);
        }
    }

    private void SaveBatch(TrashBatch batch) =>
        WriteJsonAtomic(Path.Combine(batch.Dir, BatchFileName), batch);

    private static void WriteJsonAtomic<T>(string file, T value)
    {
        var tmp = file + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error($"保存に失敗：{file}", ex);
        }
    }

    private static void TryDeleteDirectory(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Error($"フォルダを削除できませんでした：{dir}", ex);
        }
    }
}

/// <summary>週ごとの使用量。</summary>
public sealed record WeekUsage(string WeekKey, int ItemCount, int ImageCount, long Bytes);

/// <summary>ごみ箱の1回分の削除。</summary>
public sealed class TrashBatch
{
    public string Id { get; set; } = "";
    public DateTime DeletedAt { get; set; }
    public string Description { get; set; } = "";
    public List<TrashEntry> Entries { get; set; } = new();

    [JsonIgnore]
    public string Dir { get; set; } = "";
}

public sealed class TrashEntry
{
    public ClipItem Item { get; set; } = new();
    public string WeekKey { get; set; } = "";

    /// <summary>ごみ箱フォルダからの相対パス。</summary>
    public string? TrashImageFile { get; set; }
}
