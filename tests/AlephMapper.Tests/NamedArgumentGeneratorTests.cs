using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

public class NamedArgumentGeneratorTests
{
    // C# 14 accepts named arguments in expression trees when they are in position; earlier versions reject all of them.
    private const LanguageVersion OldestAffectedVersion = LanguageVersion.CSharp12;

    [Test]
    public async Task Named_constructor_arguments_become_positional()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public int Id { get; set; } public string Name { get; set; } = ""; }
            public record OrderDto(int Id, string Name);
            public static partial class Mapper
            {
                [Projectable]
                public static OrderDto InPosition(Order order) => new OrderDto(
                    Id: order.Id,
                    Name: order.Name
                );

                [Projectable]
                public static OrderDto Reordered(Order order) => new(Name: order.Name, Id: order.Id);
            }
            """);

        await Assert.That(generated).DoesNotContain("Id:");
        await Assert.That(generated).DoesNotContain("Name:");
        await Assert.That(generated).Contains("order => new global::OrderDto(order.Id, order.Name);");
    }

    [Test]
    public async Task Skipped_optional_parameters_are_made_explicit()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public int Id { get; set; } }
            public record OrderDto(int Id, string Status = "new", int? Rank = null, bool Active = true);
            public static partial class Mapper
            {
                [Projectable]
                public static OrderDto Map(Order order) => new(order.Id, Active: false);
            }
            """);

        await Assert.That(generated).Contains("new global::OrderDto(order.Id, \"new\", default(int?), false)");
    }

    [Test]
    public async Task Overload_selected_by_name_is_preserved()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public int Id { get; set; } }
            public class OrderDto
            {
                public OrderDto(string name) { }
                public OrderDto(System.Uri link) { }
            }
            public static partial class Mapper
            {
                [Projectable]
                public static OrderDto Map(Order order) => new(link: null);
            }
            """);

        await Assert.That(generated).Contains("new global::OrderDto((global::System.Uri)(null))");
    }

    [Test]
    public async Task Named_arguments_with_keyword_names_are_adapted_by_name()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public string A { get; set; } = ""; public string B { get; set; } = ""; }
            public class First { public First(string @class, string other) { } }
            public class Second { public Second(string other, string @class) { } }
            public static partial class Mapper
            {
                [Adapt(typeof(Order), typeof(Second), Name = "Adapted")]
                public static First Map(Order order) => new First(@class: order.A, other: order.B);
            }
            """);

        await Assert.That(generated).Contains("new global::Second(order.B, order.A)");
    }

    [Test]
    public async Task Adapted_type_with_several_matching_constructors_keeps_names()
    {
        // By position, (First, Last) would select the second constructor and swap the two strings.
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public string First { get; set; } = ""; public string Last { get; set; } = ""; }
            public class Original { public Original(string First, string Last) { } }
            public class Target
            {
                public Target(object First, string Last) { }
                public Target(string Last, string First, int marker = 0) { }
            }
            public static partial class Mapper
            {
                [Adapt(typeof(Order), typeof(Target), Name = "Adapted", Generate = AdaptGeneration.Map)]
                public static Original Map(Order order) => new Original(First: order.First, Last: order.Last);
            }
            """);

        await Assert.That(generated).Contains("new global::Target(First: order.First, Last: order.Last)");
    }

    [Test]
    public async Task Cast_pinning_an_original_overload_is_not_applied_to_the_adapted_type()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { }
            public class Original
            {
                public Original(string link) { }
                public Original(System.Uri other) { }
            }
            public class Target { public Target(System.Version other) { } }
            public static partial class Mapper
            {
                [Adapt(typeof(Order), typeof(Target), Name = "Adapted")]
                public static Original Map(Order order) => new(other: null);
            }
            """);

        await Assert.That(generated).Contains("new global::Target(null)");
    }

    [Test]
    public async Task Update_methods_keep_named_arguments()
    {
        var generated = await GenerateWithoutErrors("""
            using AlephMapper;
            public class Order { public string Name { get; set; } = ""; }
            public class OrderDto { public string Name { get; set; } = ""; }
            public static partial class Mapper
            {
                [Updatable]
                public static OrderDto Map(Order order) => new() { Name = order.Name.Replace(newValue: "x", oldValue: "y") };
            }
            """);

        await Assert.That(generated).Contains("order.Name.Replace(newValue: \"x\", oldValue: \"y\")");
    }

    private static async Task<string> GenerateWithoutErrors(string source)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(OldestAffectedVersion);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "NamedArguments",
            [CSharpSyntaxTree.ParseText(source, parseOptions, "NamedArguments.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        return string.Concat(driver.GetRunResult().Results.Single().GeneratedSources.Select(s => s.SourceText.ToString()));
    }
}
