namespace XbfTool;

internal static class OutputNames
{
    /// <summary><c>BUTTON.GENERIC.XBF</c> becomes <c>button</c>; <c>generic.xaml</c> becomes <c>generic</c>.</summary>
    public static string Stem(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        if (stem.EndsWith(".GENERIC", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^".GENERIC".Length];
        }

        return stem.ToLowerInvariant();
    }
}
