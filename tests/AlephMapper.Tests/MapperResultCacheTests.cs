using AlephMapper.Generation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

/// <summary>An edit must give the same code as a new build, and must not repeat the work for mappers that it cannot change.</summary>
public class MapperResultCacheTests
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.CSharp14);

    private static readonly Dictionary<string, string> Files = new()
    {
        ["Mapper.cs"] = """
            #nullable enable
            using AlephMapper;
            public static partial class M
            {
                [Projectable, Updatable]
                public static Target Map(Source s) => new() { Name = Helpers.Format(s.Name), Total = s.Total, Kind = (int)Limits.Kind };
            }
            """,
        ["Helpers.cs"] = """
            #nullable enable
            public static class Helpers { public static string Format(string? value) { return Inner.Trim(value ?? ""); } }
            """,
        ["Inner.cs"] = "public static class Inner { public static string Trim(string value) => value.Trim(); }",
        ["Source.cs"] = """
            #nullable enable
            public class Source { public string? Name { get; set; } public int Price { get; set; } public int Total => Price + 1; }
            """,
        ["Target.cs"] = """
            #nullable enable
            public class Target { public string Name { get; set; } = ""; public int Total { get; set; } public int Kind { get; set; } }
            """,
        ["Limits.cs"] = "public static class Limits { public const int Kind = 1; }",
        ["Unrelated.cs"] = "public class Unrelated { public int Get() { return 1; } }",
        ["Boxes.cs"] = """
            using AlephMapper;
            public static partial class Boxes { [Projectable] public static int Count(Box b) => b.Size; }
            """,
        ["Box.cs"] = "public partial class Box : Container { public int Size => _items.Length; }",
        ["Box.Items.cs"] = "public partial class Box { public int[] Items => _items; public int[] Copy => (int[])_items.Clone(); }",
        ["Container.cs"] = "public class Container { protected int[] _items = []; public int[] Old => new int[0]; }",
        ["Outer.cs"] = "public class Outer { public class Source { public int A { get; set; } } }",
        ["Orders.cs"] = """
            using AlephMapper;
            public static partial class Orders
            {
                [Projectable]
                public static OrderDto ToDto(Order o) => new() { City = o.GetAddress().City, Lines = o.Lines.Count, Total = Sums.Double(o.Id), Flag = o.Flag };
            }
            """,
        ["Order.cs"] = "public class Order : Entity { public Address Place { get; set; } public Lines Lines { get; set; } public bool Flag { get; set; } }",
        ["Entity.cs"] = "public class Entity { public int Id { get; set; } public int Version { get; set; } }",
        ["Address.cs"] = "public class Address { public string City { get; set; } public string Street { get; set; } }",
        ["AddressExtensions.cs"] = "public static class AddressExtensions { public static Address GetAddress(this Order order) => order.Place; }",
        ["Lines.cs"] = "public class Lines { public int Count { get; set; } public int Size { get; set; } }",
        ["Sums.cs"] = "public class Sums { public static int Double(int value) { for (;;) { } } }",
        ["OrderDto.cs"] = "public class OrderDto { public string City { get; set; } public int Lines { get; set; } public int Total { get; set; } public bool Flag { get; set; } }",
    };

    [Test]
    [Arguments("Helpers.cs", "value ?? \"\"", "value ?? \"none\"")]
    [Arguments("Inner.cs", "value.Trim()", "value.ToUpper()")]
    [Arguments("Inner.cs", "=> value.Trim()", "{ for (;;) { } }")]
    [Arguments("Source.cs", "Price + 1", "Price + 2")]
    [Arguments("Source.cs", "public int Total => Price + 1;", "public int Total { get; set; }")]
    [Arguments("Mapper.cs", "s.Total", "s.Price")]
    [Arguments("Box.Items.cs", "Items => _items", "Items => new int[0]")]
    [Arguments("Box.Items.cs", "(int[])_items.Clone()", "_items")]
    [Arguments("Box.Items.cs", "int[] Items", "int[] Values")]
    [Arguments("Container.cs", "new int[0]", "_items")]
    [Arguments("AddressExtensions.cs", "=> order.Place", "=> order.Place ?? new Address()")]
    [Arguments("Sums.cs", "public class Sums {", "public class Sums { [AlephMapper.Projectable] public static int Other(int x) => x;")]
    [Arguments("Helpers.cs", "public static string Format", "[AlephMapper.NotInlined] public static string Format")]
    [Arguments("Inner.cs", "public static string Trim", "[AlephMapper.NotInlined] public static string Trim")]
    [Arguments("Source.cs", "public int Total", "[AlephMapper.NotInlined] public int Total")]
    [Arguments("Source.cs", "public int Total", "[AlephMapper.NotInlined(SuppressFullLoadWarning = true)] public int Total")]
    public async Task Edit_that_a_mapper_depends_on_changes_its_code(string file, string before, string after)
    {
        var (edited, rebuilt, original) = await Edit(file, before, after);

        await Assert.That(edited).IsEqualTo(rebuilt);
        await Assert.That(edited).IsNotEqualTo(original);
    }

    [Test]
    [Arguments("Target.cs", "#nullable enable", "#nullable disable")]
    [Arguments("Source.cs", "#nullable enable", "#nullable disable")]
    [Arguments("Source.cs", "string? Name", "string Name")]
    [Arguments("Source.cs", "public class Source {", "public class Source {\n#nullable disable\n")]
    [Arguments("Helpers.cs", "public static class Helpers", "\n\npublic static class Helpers")]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class Extra { public static string Trim(this string value) => value; }\npublic class Unrelated")]
    [Arguments("Limits.cs", "Kind = 1", "Kind = 2")]
    [Arguments("Entity.cs", "public int Version", "public required int Version")]
    [Arguments("Entity.cs", "int Id", "long Id")]
    [Arguments("Address.cs", "string City", "string Town")]
    [Arguments("OrderDto.cs", "public class OrderDto {", "public class OrderDto { public OrderDto(int x) { }")]
    [Arguments("Lines.cs", "int Count", "string Count")]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class More { public static Address GetAddress(this Entity order) => null; }\npublic class Unrelated")]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class More { public static Entity GetAddress(this Order order) => null; }\npublic class Unrelated")]
    [Arguments("Unrelated.cs", "public class Unrelated", "public class Address { }\npublic class Unrelated")]
    [Arguments("Unrelated.cs", "return 1", "return 2")]
    public async Task Any_other_edit_gives_the_code_of_a_new_build(string file, string before, string after)
    {
        var (edited, rebuilt, _) = await Edit(file, before, after);

        await Assert.That(edited).IsEqualTo(rebuilt);
    }

    [Test]
    [Arguments("Unrelated.cs", "return 1", "return 2", true)]
    [Arguments("Unrelated.cs", "public int Get()", "/* comment */ public int Get()", true)]
    [Arguments("Unrelated.cs", "public int Get()", "public long Get()", true)]
    [Arguments("Unrelated.cs", "public class Unrelated", "public class New { }\npublic class Unrelated", true)]
    [Arguments("Unrelated.cs", "public class Unrelated", "public class Target { }\npublic class Unrelated", false)]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class More { public static int Other(this string value) => 1; }\npublic class Unrelated", true)]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class More { public static string Trim(this string value) => value; }\npublic class Unrelated", false)]
    [Arguments("Unrelated.cs", "public class Unrelated", "public static class More { public static string Select(this Source value) => null; }\npublic class Unrelated", false)]
    [Arguments("Unrelated.cs", "public class Unrelated", "using X = Source;\npublic class Unrelated", false)]
    [Arguments("Outer.cs", "public class Source { public int A", "public class Source { public Source(int x) { } public int A", true)]
    [Arguments("Target.cs", "public int Total", "public int Weight { get; set; } public int Total", true)]
    [Arguments("Target.cs", "public int Total", "public required int Weight { get; set; } public int Total", false)]
    [Arguments("Target.cs", "public int Total", "public Target(int x) { } public int Total", false)]
    [Arguments("Target.cs", "public int Total", "private int Total", false)]
    [Arguments("Target.cs", "public class Target", "public struct Target", false)]
    [Arguments("Target.cs", "public class Target", "public class Target : Base", false)]
    [Arguments("Inner.cs", "value.Trim()", "value.Trim( )", false)]
    [Arguments("Target.cs", "#nullable enable", "#nullable disable", false)]
    [Arguments("Target.cs", "public int Total", "\n#nullable disable\npublic int Total", false)]
    [Arguments("Limits.cs", "Kind = 1", "Kind = 2", false)]
    public async Task Mapper_is_generated_again_only_when_an_edit_can_change_it(string file, string before, string after, bool reused)
    {
        var compilation = await Compile(Files);
        var driver = Driver().RunGenerators(compilation);

        await Assert.That(IsReused(driver, compilation)).IsTrue();
        await Assert.That(IsReused(driver, Replace(compilation, file, before, after))).IsEqualTo(reused);
    }

    [Test]
    public async Task Edits_one_after_another_are_compared_with_the_last_one()
    {
        var compilation = await Compile(Files);
        var driver = Driver().RunGenerators(compilation);
        for (var i = 1; i < 4; i++)
        {
            compilation = Replace(compilation, "Unrelated.cs", $"return {i}", $"return {i + 1}");
            await Assert.That(IsReused(driver, compilation)).IsTrue();
            driver = driver.RunGenerators(compilation);
        }

        compilation = Replace(compilation, "Inner.cs", "value.Trim()", "value.ToLower()");
        driver = driver.RunGenerators(compilation);
        await Assert.That(Text(driver)).Contains("ToLower()");
    }

    private static async Task<(string Edited, string Rebuilt, string Original)> Edit(string file, string before, string after)
    {
        var compilation = await Compile(Files);
        var driver = Driver().RunGenerators(compilation);
        var original = Text(driver);
        var edited = Text(driver.RunGenerators(Replace(compilation, file, before, after)));
        // Results belong to syntax trees, so new trees are generated from the beginning.
        var rebuilt = Text(Driver().RunGenerators(await Compile(new(Files) { [file] = Files[file].Replace(before, after) })));
        return (edited, rebuilt, original);
    }

    private static CSharpCompilation Replace(CSharpCompilation compilation, string file, string before, string after)
    {
        var tree = compilation.SyntaxTrees.Single(tree => tree.FilePath == file);
        var text = tree.ToString();
        if (!text.Contains(before)) throw new ArgumentException($"'{before}' is not in {file}.");
        return compilation.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(text.Replace(before, after), ParseOptions, file));
    }

    private static async Task<CSharpCompilation> Compile(Dictionary<string, string> files) => CSharpCompilation.Create(
        "Cache",
        files.Select(file => CSharpSyntaxTree.ParseText(file.Value, ParseOptions, file.Key)),
        await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

    private static GeneratorDriver Driver() => CSharpGeneratorDriver.Create(
        [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: ParseOptions);

    private static bool IsReused(GeneratorDriver driver, CSharpCompilation compilation)
    {
        // The generator also sees its attributes, which are added before the mappers are generated.
        compilation = compilation.AddSyntaxTrees(driver.GetRunResult().GeneratedTrees.Where(tree =>
            !tree.ToString().Contains("partial class M") && !tree.ToString().Contains("partial class Orders") && !tree.ToString().Contains("partial class Boxes")));
        var method = compilation.SyntaxTrees.Single(tree => tree.FilePath == "Mapper.cs").GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>().Single();
        return MapperResultCache.Find(compilation, method, MapperAttributeKind.Projectable) is not null;
    }

    private static string Text(GeneratorDriver driver)
    {
        var result = driver.GetRunResult().Results.Single();
        return string.Join("\n", result.Diagnostics.Select(diagnostic => diagnostic.ToString())
            .Concat(result.GeneratedSources.Select(source => source.HintName + "\n" + source.SourceText)));
    }
}
