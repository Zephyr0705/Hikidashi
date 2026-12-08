using System.Text.Json.Serialization;

namespace Hikidashi;

public enum ClipKind
{
    Text,
    Image,
}

/// <summary>履歴の1項目。</summary>
public sealed class ClipItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ClipKind Kind { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>テキストのとき：本文。</summary>
    public string? Text { get; set; }

    /// <summary>画像のとき：週フォルダからの相対パス（例：images/xxx.png）。</summary>
    public string? ImageFile { get; set; }

    /// <summary>同じ内容が続けて入るのを防ぐための値（SHA-256）。</summary>
    public string Hash { get; set; } = "";

    /// <summary>ピン留め（段階6で使う）。</summary>
    public bool Pinned { get; set; }

    /// <summary>コピー元のアプリ名（分かる場合）。</summary>
    public string? SourceApp { get; set; }

    /// <summary>この項目が入っている週（例：2026-W50）。保存はせず、フォルダ名から決める。</summary>
    [JsonIgnore]
    public string WeekKey { get; set; } = "";
}
