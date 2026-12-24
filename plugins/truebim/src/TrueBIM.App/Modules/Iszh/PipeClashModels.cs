using System.Text.RegularExpressions;

namespace TrueBIM.App.Modules.Iszh;

internal readonly record struct ClashPairId(long Pipe, long Link, long Other)
{
    // Only the two ends of a local pair can trade places.
    public ClashPairId Canonical => Link < 0 && Other < Pipe ? new(Other, Link, Pipe) : this;
}

internal sealed record PipeClashRow(ClashPairId Key, string Source, string Category,
    string Description, double X, double Y, double Z)
{
    public long PipeId => Key.Pipe;
    public long OtherId => Key.Other;
    public string Location => $"{X * 304.8:F0} · {Y * 304.8:F0} · {Z * 304.8:F0}";
    public bool Matches(string query) => new[] { PipeId.ToString(), OtherId.ToString(), Source, Category, Description }
        .Any(value => value.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
}

internal sealed record PipeClashSource(long Id, string Name, bool Loaded)
{
    // Names are a hint for preselection only. Unconventional names remain available.
    public bool Suggested => Loaded && (Id < 0 || Regex.IsMatch(Name,
        @"(?<![\p{L}\d])(?:АР|КР|AR|KR|ARCH|STR)(?=\d|[^\p{L}]|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
}

internal sealed record PipeClashQuery(long ViewId, long[] PipeIds, PipeClashSource[] Sources);

internal sealed class PipeClashResult
{
    public List<PipeClashRow> Rows { get; } = new();
    public List<string> Warnings { get; } = new();
    public string Summary => Warnings.Count == 0 ? $"Пересечений — {Rows.Count}" :
        $"Проверка неполная. Найдено — {Rows.Count}, предупреждений — {Warnings.Count}.";
}
