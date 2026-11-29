using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace XbfTool.Tui;

/// <summary>The interactive viewer that <c>xbf</c> opens when run in a terminal with no arguments, or as <c>xbf ui</c>.</summary>
internal static class ViewerApp
{
    /// <summary>
    /// Whether the viewer can run: both standard input and standard output must be a terminal, so that scripts,
    /// pipes and CI jobs that run <c>xbf</c> with no arguments get the usage text instead of a screen they can't drive.
    /// </summary>
    public static bool CanRun =>
        !Console.IsInputRedirected && !Console.IsOutputRedirected
        && !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.Ordinal);

    public static int Run(string? path)
    {
        using IApplication app = Application.Create();
        app.Init();
        using var window = new ViewerWindow(app);
        if (path is not null)
        {
            // Once the window is up, so that an error is shown over it.
            window.Initialized += (_, _) => app.Invoke(() => window.Open(path));
        }

        app.Run(window);
        return 0;
    }
}

internal sealed class ViewerWindow : Window
{
    private const string Hint = """
        Open an .xbf file, or a DLL/EXE holding XBF
        resources (such as Windows.UI.Xaml.Phone.dll),
        with F2 or Ctrl+O.

        Pick a node in the tree to see the XAML of
        the file it belongs to.

          Tab          next pane
          arrows       move, scroll
          Right/Left   expand, collapse
          F3, Ctrl+S   save the XAML
          F4, Ctrl+J   save the JSON
          F10, Alt+F   menu
          Esc, Ctrl+Q  quit
        """;

    private readonly IApplication _app;
    private readonly TreeView<TreeNode> _tree;
    private readonly FrameView _treeFrame;
    private readonly FrameView _xamlFrame;
    private readonly XamlView _xaml;
    private readonly Shortcut _status;
    private XbfDocument? _document;
    private XbfEntry? _shown;

    public ViewerWindow(IApplication app)
    {
        _app = app;
        Title = "xbf";
        BorderStyle = Terminal.Gui.Drawing.LineStyle.None;

        var menu = new MenuBar
        {
            Menus =
            [
                new MenuBarItem("_File",
                [
                    new MenuItem { Title = "_Open...", Key = Key.O.WithCtrl, Action = ShowOpen },
                    new MenuItem { Title = "_Save XAML...", Key = Key.S.WithCtrl, Action = () => ShowSave(json: false) },
                    new MenuItem { Title = "Save _JSON...", Key = Key.J.WithCtrl, Action = () => ShowSave(json: true) },
                    new Line(),
                    new MenuItem { Title = "_Quit", Key = Key.Q.WithCtrl, Action = () => RequestStop() },
                ]),
                new MenuBarItem("_View",
                [
                    new MenuItem { Title = "_Expand all", Action = () => _tree?.ExpandAll() },
                    new MenuItem { Title = "_Collapse all", Action = () => _tree?.CollapseAll() },
                ]),
            ],
        };

        _tree = new TreeView<TreeNode>
        {
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            AspectGetter = n => n.Text,
            TreeBuilder = new DelegateTreeBuilder<TreeNode>(n => n.Children, n => n.CanExpand),
        };
        _tree.SelectionChanged += (_, e) => Show(e.NewValue?.Entry);

        _treeFrame = new FrameView
        {
            Title = "Structure",
            X = 0,
            Y = Pos.Bottom(menu),
            Width = Dim.Percent(40),
            Height = Dim.Fill(1),
            Arrangement = ViewArrangement.RightResizable,

            // Frames are tab groups (F6) by default; as tab stops, Tab moves between the two panes.
            TabStop = TabBehavior.TabStop,
        };
        _treeFrame.Add(_tree);

        _xaml = new XamlView
        {
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            Text = Hint,
        };

        _xamlFrame = new FrameView
        {
            Title = "XAML",
            X = Pos.Right(_treeFrame),
            Y = Pos.Bottom(menu),
            Width = Dim.Fill(),
            Height = Dim.Fill(1),
            TabStop = TabBehavior.TabStop,
        };
        _xamlFrame.Add(_xaml);

        _status = new Shortcut(Key.Empty, "No file open", () => { });
        var statusBar = new StatusBar(
        [
            new Shortcut(Key.F2, "Open", ShowOpen),
            new Shortcut(Key.F3, "Save XAML", () => ShowSave(json: false)),
            new Shortcut(Key.F4, "Save JSON", () => ShowSave(json: true)),
            // Not Esc: as a shortcut it would fire before an open menu or dialog could take Esc to close itself.
            // Esc still quits, through Terminal.Gui's own Quit command, once nothing else wants it.
            new Shortcut(Key.Q.WithCtrl, "Quit", () => RequestStop()),
            _status,
        ]);

        Add(menu, _treeFrame, _xamlFrame, statusBar);

        // A menu item's key only works while its menu is open, so the window handles them.
        KeyDown += (_, key) =>
        {
            Action? action = key == Key.O.WithCtrl ? ShowOpen
                : key == Key.S.WithCtrl ? () => ShowSave(json: false)
                : key == Key.J.WithCtrl ? () => ShowSave(json: true)
                : null;
            if (action is not null)
            {
                key.Handled = true;
                action();
            }
        };
    }

    /// <summary>Opens a file, showing what went wrong if it can't be opened.</summary>
    public void Open(string path)
    {
        XbfDocument document;
        try
        {
            document = XbfDocument.Open(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            MessageBox.ErrorQuery(_app, "Could not open file", ex.Message, "OK");
            return;
        }

        _document = document;
        _shown = null;
        Title = $"xbf - {System.IO.Path.GetFileName(document.Path)}";
        _treeFrame.Title = document.IsPe ? $"Resources ({document.Entries.Count})" : "Structure";

        TreeNode[] roots = [.. document.Entries.Select(TreeNode.ForEntry)];
        _tree.ClearObjects();
        _tree.AddObjects(roots);
        if (!document.IsPe)
        {
            _tree.Expand(roots[0]);
        }

        _tree.SelectedObject = roots[0];
        Show(roots[0].Entry);
        _tree.SetFocus();
    }

    private void Show(XbfEntry? entry)
    {
        if (entry is null || ReferenceEquals(entry, _shown))
        {
            return;
        }

        _shown = entry;
        _xamlFrame.Title = $"XAML - {entry.Name}";
        _xaml.Text = entry.View?.XamlText ?? $"{entry.Name} could not be decompiled.\n\n{Wrap(entry.Error ?? "", 64)}";
        _xaml.ScrollToTop();
        _status.Title = entry.View?.Summary ?? "Not decompiled";
    }

    /// <summary>Wraps text at spaces, as the XAML view doesn't.</summary>
    private static string Wrap(string text, int width)
    {
        var lines = new List<string>();
        var line = new System.Text.StringBuilder();
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > width)
            {
                lines.Add(line.ToString());
                line.Clear();
            }

            line.Append(line.Length > 0 ? " " : "").Append(word);
        }

        lines.Add(line.ToString());
        return string.Join('\n', lines);
    }

    private void ShowOpen()
    {
        using var dialog = new OpenDialog
        {
            Title = "Open an XBF file or a DLL",
            AllowsMultipleSelection = false,
            MustExist = true,
        };
        dialog.AllowedTypes.Add(new AllowedType("XBF files and DLLs", ".xbf", ".dll", ".exe"));
        dialog.AllowedTypes.Add(new AllowedTypeAny());
        if (_document is not null)
        {
            dialog.Path = System.IO.Path.GetDirectoryName(_document.Path) + System.IO.Path.DirectorySeparatorChar;
        }

        _app.Run(dialog);
        if (!dialog.Canceled && dialog.FilePaths.Count > 0)
        {
            Open(dialog.FilePaths[0]);
        }
    }

    private void ShowSave(bool json)
    {
        if (_shown?.View is not { } view)
        {
            MessageBox.ErrorQuery(_app, "Nothing to save",
                _shown is null ? "Open a file first." : $"{_shown.Name} could not be decompiled.", "OK");
            return;
        }

        string extension = json ? ".json" : ".xaml";
        string directory = System.IO.Path.GetDirectoryName(_document!.Path) ?? Environment.CurrentDirectory;
        using var dialog = new SaveDialog { Title = json ? "Save JSON" : "Save XAML" };
        dialog.AllowedTypes.Add(new AllowedType(json ? "JSON" : "XAML", extension));
        dialog.Path = System.IO.Path.Combine(directory, OutputNames.Stem(_shown.Name) + extension);

        _app.Run(dialog);
        if (dialog.Canceled || string.IsNullOrWhiteSpace(dialog.Path))
        {
            return;
        }

        string path = dialog.Path;
        // The last button has the focus, so Enter keeps the existing file.
        if (File.Exists(path) && MessageBox.Query(_app, "Replace file?", $"{path} already exists. Replace it?", "Yes", "No") != 0)
        {
            return;
        }

        try
        {
            if (json)
            {
                view.SaveJson(path);
            }
            else
            {
                view.SaveXaml(path);
            }

            _status.Title = $"Saved {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.ErrorQuery(_app, "Could not save file", ex.Message, "OK");
        }
    }
}

/// <summary>Read-only XAML, highlighted as XML, scrolled with the arrow keys, Page Up/Down, Ctrl+Home/End and the mouse wheel.</summary>
internal sealed class XamlView : Code
{
    public XamlView()
    {
        Language = "xml";
        AddCommand(Command.Up, () => Scroll(0, -1));
        AddCommand(Command.Down, () => Scroll(0, 1));
        AddCommand(Command.PageUp, () => Scroll(0, -Math.Max(1, Viewport.Height - 1)));
        AddCommand(Command.PageDown, () => Scroll(0, Math.Max(1, Viewport.Height - 1)));
        AddCommand(Command.Left, () => Scroll(-4, 0));
        AddCommand(Command.Right, () => Scroll(4, 0));
        AddCommand(Command.LeftStart, () => Scroll(-Viewport.X, 0));
        AddCommand(Command.Start, () => Scroll(-Viewport.X, -Viewport.Y));
        AddCommand(Command.End, () => Scroll(-Viewport.X, GetContentSize().Height));
        AddCommand(Command.ScrollDown, () => Scroll(0, 3));
        AddCommand(Command.ScrollUp, () => Scroll(0, -3));
        if (!MouseBindings.TryGet(MouseFlags.WheeledDown, out _))
        {
            MouseBindings.Add(MouseFlags.WheeledDown, Command.ScrollDown);
        }

        if (!MouseBindings.TryGet(MouseFlags.WheeledUp, out _))
        {
            MouseBindings.Add(MouseFlags.WheeledUp, Command.ScrollUp);
        }

        ApplyKeyBindings(DefaultKeyBindings);

    }

    /// <summary>
    /// The default theme colours code with VS Code's Dark+ palette but gives it no background, so on the light grey of
    /// the default scheme it is hard to read. Give code the dark background that palette was made for.
    /// </summary>
    protected override bool OnGettingAttributeForRole(in VisualRole role, ref Terminal.Gui.Drawing.Attribute currentAttribute)
    {
        if (role is VisualRole.Code)
        {
            currentAttribute = currentAttribute with { Foreground = new Color(0xD4, 0xD4, 0xD4), Background = CodeBackground };
            return true;
        }

        if (role is VisualRole.CodeComment or VisualRole.CodeKeyword or VisualRole.CodeString or VisualRole.CodeNumber
            or VisualRole.CodeOperator or VisualRole.CodeType or VisualRole.CodePreprocessor or VisualRole.CodeIdentifier
            or VisualRole.CodeConstant or VisualRole.CodePunctuation or VisualRole.CodeFunctionName or VisualRole.CodeAttribute)
        {
            currentAttribute = currentAttribute with { Background = CodeBackground };
            return true;
        }

        return false;
    }

    private static Color CodeBackground => new(0x1E, 0x1E, 0x1E);

    public void ScrollToTop() => Scroll(-Viewport.X, -Viewport.Y);

    // Always handled, so that an arrow key at the edge doesn't move the focus to another pane.
    private bool? Scroll(int columns, int rows)
    {
        if (columns != 0)
        {
            ScrollHorizontal(columns);
        }

        if (rows != 0)
        {
            ScrollVertical(rows);
        }

        return true;
    }
}
