using System.Text.Json.Nodes;
using System.Xml.Linq;
using LibXbf;
using LibXbf.Output;
using LibXbf.Pe;

namespace XbfTool.Tui;

/// <summary>A file opened in the viewer: an .xbf file, or a DLL/EXE holding XBF resources.</summary>
internal sealed class XbfDocument
{
    private XbfDocument(string path, bool isPe, IReadOnlyList<XbfEntry> entries)
    {
        Path = path;
        IsPe = isPe;
        Entries = entries;
    }

    public string Path { get; }

    /// <summary>Whether the file is a DLL or EXE, as opposed to a single .xbf file.</summary>
    public bool IsPe { get; }

    /// <summary>The XBF files in the document: one for an .xbf file, one per XBF resource for a PE file.</summary>
    public IReadOnlyList<XbfEntry> Entries { get; }

    /// <summary>Opens an .xbf file, or a PE file whose type 256 resources hold XBF.</summary>
    /// <exception cref="InvalidDataException">The file is neither, or is a PE file with no XBF resources.</exception>
    /// <exception cref="IOException">The file could not be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file could not be read.</exception>
    public static XbfDocument Open(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        string fullPath = System.IO.Path.GetFullPath(path);

        Span<byte> magic = stackalloc byte[4];
        int read;
        using (FileStream stream = File.OpenRead(fullPath))
        {
            read = stream.ReadAtLeast(magic, magic.Length, throwOnEndOfStream: false);
        }

        magic = magic[..read];
        if (magic.StartsWith("XBF\0"u8))
        {
            var entry = new XbfEntry(System.IO.Path.GetFileName(fullPath), null, () => XbfFile.Load(fullPath));
            return new XbfDocument(fullPath, isPe: false, [entry]);
        }

        if (magic.StartsWith("MZ"u8))
        {
            IReadOnlyList<PeResource> resources;
            try
            {
                resources = PeResource.Read(fullPath, "256");
            }
            catch (Exception ex) when (ex is BadImageFormatException or ArgumentOutOfRangeException)
            {
                throw new InvalidDataException($"{System.IO.Path.GetFileName(fullPath)} is not a valid PE file: {ex.Message}", ex);
            }

            PeResource[] xbf = [.. resources.Where(r => r.IsXbf).OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.Language)];
            if (xbf.Length == 0)
            {
                throw new InvalidDataException($"{System.IO.Path.GetFileName(fullPath)} has no XBF resources (type 256).");
            }

            var duplicates = xbf.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1)
                .Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            XbfEntry[] entries = [.. xbf.Select(r => new XbfEntry(
                duplicates.Contains(r.Name) ? $"{r.Name} ({r.Language})" : r.Name,
                r,
                () => XbfFile.Load(new MemoryStream(r.Data, writable: false))))];
            return new XbfDocument(fullPath, isPe: true, entries);
        }

        throw new InvalidDataException($"{System.IO.Path.GetFileName(fullPath)} is neither an XBF file nor a DLL/EXE.");
    }
}

/// <summary>One XBF file in a document. It is decompiled the first time it is needed.</summary>
internal sealed class XbfEntry
{
    private readonly Func<XbfFile> _load;
    private bool _loaded;
    private XbfView? _view;
    private string? _error;

    public XbfEntry(string name, PeResource? resource, Func<XbfFile> load)
    {
        Name = name;
        Resource = resource;
        _load = load;
    }

    public string Name { get; }

    /// <summary>The resource the entry was read from, for an entry of a PE file.</summary>
    public PeResource? Resource { get; }

    /// <summary>The decompiled file, or null when it could not be decompiled (see <see cref="Error"/>).</summary>
    public XbfView? View
    {
        get
        {
            EnsureLoaded();
            return _view;
        }
    }

    /// <summary>Why the file could not be decompiled, or null when it could.</summary>
    public string? Error
    {
        get
        {
            EnsureLoaded();
            return _error;
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            _view = XbfView.Create(_load());
        }
        catch (Exception ex) when (ex is InvalidXbfException or IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            _error = ex.Message;
        }
    }
}

/// <summary>The views of a decompiled XBF file that the viewer shows and saves.</summary>
internal sealed record XbfView(XbfFile File, XbfTreeItem Nodes, XbfTreeItem Metadata, XDocument Xaml, string XamlText)
{
    public static XbfView Create(XbfFile file)
    {
        XDocument xaml = new XamlOutput().GetOutput(file);
        return new XbfView(file, new TreeOutput().GetOutput(file), new MetadataOutput().GetOutput(file), xaml,
            XamlOutput.ToXamlString(xaml).ReplaceLineEndings("\n"));
    }

    public string Summary =>
        $"XBF v{File.FileVersion}, {File.NodeEncoding} encoding, {File.StringTable.Count} strings, " +
        $"{File.TypeTable.Count} types, {File.PropertyTable.Count} properties";

    public void SaveXaml(string path)
    {
        using FileStream stream = System.IO.File.Create(path);
        XamlOutput.Save(Xaml, stream);
    }

    public void SaveJson(string path)
    {
        JsonObject document = new JsonOutput().GetOutput(File);
        System.IO.File.WriteAllText(path, JsonOutput.ToJsonString(document));
    }
}

/// <summary>A node of the viewer's tree: an entry of the document, or an item of one of its trees.</summary>
internal sealed class TreeNode
{
    private IReadOnlyList<TreeNode>? _children;

    private TreeNode(string text, XbfEntry entry, XbfTreeItem? item)
    {
        Text = text;
        Entry = entry;
        Item = item;
    }

    public string Text { get; }

    /// <summary>The XBF file the node belongs to.</summary>
    public XbfEntry Entry { get; }

    /// <summary>The tree item the node shows, or null for the node of the entry itself.</summary>
    public XbfTreeItem? Item { get; }

    public bool CanExpand => Item is null || Item.Children.Count > 0;

    /// <summary>For an entry: its node tree and metadata, decompiling it if need be. For an item: its children.</summary>
    public IReadOnlyList<TreeNode> Children => _children ??= Item is { } item
        ? [.. item.Children.Select(c => new TreeNode(c.Display, Entry, c))]
        : Entry.View is { } view
            ? [new TreeNode(view.Nodes.Display, Entry, view.Nodes), new TreeNode(view.Metadata.Display, Entry, view.Metadata)]
            : [new TreeNode($"Error: {Entry.Error}", Entry, new XbfTreeItem($"Error: {Entry.Error}"))];

    public static TreeNode ForEntry(XbfEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return new TreeNode(entry.Name, entry, null);
    }

    public override string ToString() => Text;
}
