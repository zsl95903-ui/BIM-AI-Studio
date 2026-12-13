namespace System.Runtime.CompilerServices { internal static class IsExternalInit {} internal sealed class RequiredMemberAttribute : System.Attribute {} internal sealed class CompilerFeatureRequiredAttribute : System.Attribute { public CompilerFeatureRequiredAttribute(string name) {} } } namespace System.Diagnostics.CodeAnalysis { internal sealed class SetsRequiredMembersAttribute : System.Attribute {} }

internal static class FrameworkCompat
{
    internal static void NotNull(object? value, string name)
    { if (value == null) throw new System.ArgumentNullException(name); }
    internal static void NotBlank(string? value, string name)
    { if (string.IsNullOrWhiteSpace(value)) throw new System.ArgumentException("Value is required.", name); }
    internal static double Clamp(double value, double lower, double upper) => Math.Min(upper, Math.Max(lower, value));
    internal static int Clamp(int value, int lower, int upper) => Math.Min(upper, Math.Max(lower, value));
    internal static void Deconstruct<TKey,TValue>(this KeyValuePair<TKey,TValue> item, out TKey key, out TValue value)
    { key = item.Key; value = item.Value; }
    internal static IEnumerable<T> DistinctBy<T,TKey>(this IEnumerable<T> items, Func<T,TKey> getKey)
    {
        var seen = new HashSet<TKey>();
        foreach (var item in items) if (seen.Add(getKey(item))) yield return item;
    }
    internal static string Replace(this string text, string value, string replacement, StringComparison comparison)
    {
        if (comparison == StringComparison.Ordinal) return text.Replace(value, replacement);
        if (value.Length == 0) throw new ArgumentException("Search text is required.", nameof(value));
        var result = new System.Text.StringBuilder();
        var cursor = 0;
        for (var index = text.IndexOf(value, cursor, comparison); index >= 0; index = text.IndexOf(value, cursor, comparison))
        {
            result.Append(text, cursor, index - cursor);
            result.Append(replacement);
            cursor = index + value.Length;
        }
        return result.Append(text, cursor, text.Length - cursor).ToString();
    }
}
