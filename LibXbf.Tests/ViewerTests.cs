using System.Text.Json.Nodes;
using System.Xml.Linq;
using LibXbf.Pe;
using XbfTool;
using XbfTool.Tui;

namespace LibXbf.Tests;

/// <summary>The model behind the xbf viewer, and the command line around it. The screen itself is not tested here.</summary>
public sealed class ViewerTests : IDisposable
{
    private const string Xaml = "Windows.UI.Xaml";
    private const string Controls = "Windows.UI.Xaml.Controls";

    private readonly string _directory = Directory.CreateTempSubdirectory("xbf-viewer-tests-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    /// <summary>A Grid with a Tag, so that the XAML, the node tree and the metadata all have something in them.</summary>
    internal static byte[] Sample(string tag = "hello", uint majorVersion = 1)
    {
        var b = new XbfBuilder();
        uint tagProperty = b.Property(b.Type(Xaml, "FrameworkElement"), "Tag");
        b.StartObject(b.Type(Controls, "Grid")).TextProperty(tagProperty, tag).EndObject();
        return b.Build(majorVersion);
    }

    private string WriteFile(string name, byte[] bytes)
    {
        string path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void PeBuilder_output_reads_back()
    {
        byte[] dll = PeBuilder.Build((256, "B.XBF", 1033, [1, 2, 3]), (256, "A.XBF", 1033, [4]), (10, "OTHER", 1033, [5, 6]));
        IReadOnlyList<PeResource> all = PeResource.Read(new MemoryStream(dll));

        Assert.Equal(["10/OTHER/1033/2", "256/A.XBF/1033/1", "256/B.XBF/1033/3"],
            all.Select(r => $"{r.Type}/{r.Name}/{r.Language}/{r.Data.Length}").Order(StringComparer.Ordinal));
        Assert.Equal([1, 2, 3], all.Single(r => r.Name == "B.XBF").Data);
    }

    [Fact]
    public void An_xbf_file_is_one_entry_that_decompiles()
    {
        XbfDocument document = XbfDocument.Open(WriteFile("BUTTON.GENERIC.XBF", Sample()));

        Assert.False(document.IsPe);
        XbfEntry entry = Assert.Single(document.Entries);
        Assert.Equal("BUTTON.GENERIC.XBF", entry.Name);
        Assert.Null(entry.Error);
        Assert.NotNull(entry.View);
        Assert.Equal("Grid", XDocument.Parse(entry.View.XamlText).Root!.Name.LocalName);
        Assert.Contains("hello", entry.View.XamlText, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", entry.View.XamlText, StringComparison.Ordinal);
        Assert.StartsWith("XBF v1.0, Byte encoding", entry.View.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void An_entry_node_holds_the_node_tree_and_the_metadata()
    {
        XbfEntry entry = Assert.Single(XbfDocument.Open(WriteFile("a.xbf", Sample())).Entries);
        var root = TreeNode.ForEntry(entry);

        Assert.True(root.CanExpand);
        Assert.Equal(["Grid", "Metadata"], root.Children.Select(c => c.Text));
        Assert.All(root.Children, c => Assert.Same(entry, c.Entry));

        TreeNode grid = root.Children[0];
        Assert.Equal(["Tag = \"hello\""], grid.Children.Select(c => c.Text));
        Assert.False(grid.Children[0].CanExpand);
        Assert.Contains(root.Children[1].Children, c => c.Text.StartsWith("Strings (", StringComparison.Ordinal));
    }

    [Fact]
    public void A_dll_lists_its_xbf_resources_by_name()
    {
        byte[] dll = PeBuilder.Build(
            (256, "TOGGLESWITCH.GENERIC.XBF", 1033, Sample("toggle")),
            (256, "BUTTON.GENERIC.XBF", 1033, Sample("button")),
            (256, "NOT.XBF", 1033, [1, 2, 3, 4]),
            (10, "OTHER.XBF", 1033, Sample("ignored")));
        XbfDocument document = XbfDocument.Open(WriteFile("Windows.UI.Xaml.Phone.dll", dll));

        Assert.True(document.IsPe);
        Assert.Equal(["BUTTON.GENERIC.XBF", "TOGGLESWITCH.GENERIC.XBF"], document.Entries.Select(e => e.Name));
        Assert.Contains("button", document.Entries[0].View!.XamlText, StringComparison.Ordinal);
        Assert.Contains("toggle", document.Entries[1].View!.XamlText, StringComparison.Ordinal);
        Assert.Equal(1033, document.Entries[0].Resource!.Language);
    }

    [Fact]
    public void Resources_with_the_same_name_are_told_apart_by_language()
    {
        byte[] dll = PeBuilder.Build((256, "BUTTON.GENERIC.XBF", 1033, Sample()), (256, "BUTTON.GENERIC.XBF", 1031, Sample()));

        Assert.Equal(["BUTTON.GENERIC.XBF (1031)", "BUTTON.GENERIC.XBF (1033)"],
            XbfDocument.Open(WriteFile("two.dll", dll)).Entries.Select(e => e.Name));
    }

    [Fact]
    public void A_dll_without_xbf_resources_is_rejected()
    {
        string path = WriteFile("plain.dll", PeBuilder.Build((10, "DATA", 1033, [1, 2, 3])));

        var ex = Assert.Throws<InvalidDataException>(() => XbfDocument.Open(path));
        Assert.Contains("no XBF resources", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { (byte)'<', (byte)'?', (byte)'x', (byte)'m', (byte)'l' })]
    [InlineData(new byte[] { (byte)'M', (byte)'Z', 0, 0 })]
    public void Other_files_are_rejected(byte[] bytes)
    {
        string path = WriteFile("file.bin", bytes);
        Assert.Throws<InvalidDataException>(() => XbfDocument.Open(path));
    }

    [Fact]
    public void An_xbf_v2_entry_shows_why_it_could_not_be_decompiled()
    {
        XbfEntry entry = Assert.Single(XbfDocument.Open(WriteFile("v2.xbf", Sample(majorVersion: 2))).Entries);

        Assert.Null(entry.View);
        Assert.NotNull(entry.Error);
        TreeNode error = Assert.Single(TreeNode.ForEntry(entry).Children);
        Assert.StartsWith("Error: ", error.Text, StringComparison.Ordinal);
        Assert.False(error.CanExpand);
    }

    [Fact]
    public void Saved_xaml_and_json_are_what_the_cli_writes()
    {
        XbfView view = Assert.Single(XbfDocument.Open(WriteFile("a.xbf", Sample())).Entries).View!;
        string xaml = Path.Combine(_directory, "a.xaml");
        string json = Path.Combine(_directory, "a.json");

        view.SaveXaml(xaml);
        view.SaveJson(json);

        Assert.Equal("Grid", XDocument.Load(xaml).Root!.Name.LocalName);
        Assert.Equal("xbf-json/1", (string?)JsonNode.Parse(File.ReadAllText(json))!["format"]);
    }

    [Theory]
    [InlineData("BUTTON.GENERIC.XBF", "button")]
    [InlineData("BUTTON.GENERIC.XBF (1031)", "button")]
    [InlineData("generic.xaml", "generic")]
    public void Output_names_drop_generic_and_lower_case(string name, string stem)
    {
        Assert.Equal(stem, OutputNames.Stem(name.Split(' ')[0]));
    }
}

/// <summary>These replace Console.Out and Console.Error, so they must not run beside each other.</summary>
[CollectionDefinition(nameof(ConsoleCollection), DisableParallelization = true)]
public sealed class ConsoleCollection;

[Collection(nameof(ConsoleCollection))]
public sealed class CommandLineTests
{
    private static (int Code, string Out, string Error) Run(bool interactive, params string[] args)
    {
        TextWriter previousOut = Console.Out, previousError = Console.Error;
        using var output = new StringWriter();
        using var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try
        {
            return (Program.Run(args, interactive), output.ToString(), error.ToString());
        }
        finally
        {
            Console.SetOut(previousOut);
            Console.SetError(previousError);
        }
    }

    [Fact]
    public void No_arguments_without_a_terminal_prints_the_usage_and_exits_with_2()
    {
        (int code, string output, _) = Run(interactive: false);

        Assert.Equal(2, code);
        Assert.Contains("xbf ui [<file>]", output, StringComparison.Ordinal);
        Assert.Contains("xbf extract <pe-file>", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_lines_end_the_platform_way()
    {
        (_, string output, _) = Run(false, "--help");
        Assert.Equal(output.ReplaceLineEndings(), output);
    }

    [Theory]
    [InlineData("ui")]
    [InlineData("ui", "a.xbf")]
    public void Ui_without_a_terminal_is_a_usage_error(params string[] args)
    {
        (int code, _, string error) = Run(false, args);

        Assert.Equal(2, code);
        Assert.Contains("needs a terminal", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ui", "a.xbf", "b.xbf")]
    [InlineData("ui", "-o", "out")]
    [InlineData("ui", "--type", "256")]
    public void Ui_takes_one_file_and_no_options(params string[] args)
    {
        // interactive is true, so these must fail before the viewer would start.
        (int code, _, string error) = Run(true, args);

        Assert.Equal(2, code);
        Assert.Contains("Run 'xbf --help'", error, StringComparison.Ordinal);
    }
}
