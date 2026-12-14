namespace RelaxKonOS.Core.Input;

public static class SearchText
{
    // Fold only full-width ASCII for matching. Keep the IME draft and displayed names intact.
    public static string FoldWidth(string value)
    {
        var start = value.AsSpan().IndexOfAnyInRange('！', '～');
        if (start < 0) return value;
        var chars = value.ToCharArray();
        for (var i = start; i < chars.Length; i++)
            if (chars[i] is >= '！' and <= '～') chars[i] = (char)(chars[i] - 0xFEE0);
        return new string(chars);
    }
}
