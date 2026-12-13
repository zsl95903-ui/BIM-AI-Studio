using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace BimBatch2024;

internal sealed class LevelHint
{
    internal string Text;
    internal bool Roof;
    internal double? Minimum;
    internal double? Maximum;
    internal bool UpperExclusive;
}

internal static class DoorIntent
{
    internal static bool TryParse(string text, out LevelHint hint)
    {
        hint = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Normalize(System.Text.NormalizationForm.FormKC);
        if (!Regex.IsMatch(text, @"(?:移到|移动到|移至|挪到|搬到|换到|移上|移动|放到)") ||
            !Regex.IsMatch(text, @"(?:(?:这|该|选中|这道|这扇|当前)[^，。；]{0,9}门|门[^，。；]{0,12}(?:移|挪|换|搬))") ||
            Regex.IsMatch(text, @"(?:如何|怎么|怎样|不要|别把|不要移动)") ||
            !Regex.IsMatch(text, @"屋面|屋顶|标高|楼层|第.{0,6}层|[0-9]+\s*(?:米|m)"))
            return false;
        hint = ParseTarget(text);
        return true;
    }

    internal static LevelHint ParseTarget(string text)
    {
        text = (text ?? "").Normalize(System.Text.NormalizationForm.FormKC);
        var hint = new LevelHint { Text = text, Roof = Regex.IsMatch(text, "屋面|屋顶|天面|roof", RegexOptions.IgnoreCase) };
        var interval = Regex.Match(text, @"(?<![\d.])(?<n>\d{1,3})\s*(?:点\s*(?:几|多)|\.\s*(?:几|x|多))\s*(?:米|m)?", RegexOptions.IgnoreCase);
        if (interval.Success && double.TryParse(interval.Groups["n"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var whole))
        {
            hint.Minimum = whole;
            hint.Maximum = whole + 1;
            hint.UpperExclusive = true;
            return hint;
        }
        var exact = Regex.Match(text, @"(?<![\d.])(?<n>-?\d{1,3}(?:[.点]\d{1,3})?)\s*(?:米|m(?![a-z]))", RegexOptions.IgnoreCase);
        if (exact.Success && double.TryParse(exact.Groups["n"].Value.Replace('点', '.'),
            NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            var tolerance = Regex.IsMatch(text, "附近|左右|大概|约") ? .55 : .035;
            hint.Minimum = value - tolerance;
            hint.Maximum = value + tolerance;
        }
        return hint;
    }

    internal static List<T> Match<T>(LevelHint hint, IEnumerable<T> levels, Func<T, string> name, Func<T, double> meters)
    {
        var candidates = levels.ToList();
        if (hint.Minimum.HasValue)
            candidates = candidates.Where(level => meters(level) >= hint.Minimum.Value - 1e-7 &&
                (hint.UpperExclusive ? meters(level) < hint.Maximum.Value - 1e-7 : meters(level) <= hint.Maximum.Value + 1e-7)).ToList();
        var exact = candidates.Where(level => NameMentioned(hint.Text, name(level))).ToList();
        if (hint.Roof)
        {
            var roofs = candidates.Where(level => Regex.IsMatch(name(level), "屋面|屋顶|天面|roof", RegexOptions.IgnoreCase)).ToList();
            if (roofs.Count > 0) return exact.Any(roofs.Contains) ? exact.Where(roofs.Contains).ToList() : roofs;
            return hint.Minimum.HasValue ? candidates : new List<T>();
        }
        if (exact.Count > 0) return exact;
        return hint.Minimum.HasValue ? candidates : new List<T>();
    }

    private static bool NameMentioned(string text, string name)
    {
        var clean = Regex.Replace(text ?? "", @"\s+", "");
        var label = Regex.Replace(name ?? "", @"\s+", "");
        if (label.Length == 0) return false;
        return Regex.IsMatch(clean, Regex.Escape(label) + (char.IsDigit(label[label.Length - 1]) ? @"(?!\d)" : ""),
            RegexOptions.IgnoreCase);
    }
}
