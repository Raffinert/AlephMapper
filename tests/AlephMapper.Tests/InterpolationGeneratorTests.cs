using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

// A ':' that is not enclosed in brackets ends an interpolation expression and starts its format string.
public class InterpolationGeneratorTests
{
    private const string Models = """
        using AlephMapper;
        public abstract class Shape { public string Name { get; set; } = ""; public string? Note { get; set; } public decimal Size { get; set; } }
        public class Circle : Shape { }
        public class Square : Shape { }
        public static class Labels { public static string Prefix = "shape"; }

        """;

    [Test]
    public async Task Inlined_conditional_is_parenthesized()
    {
        var generated = await GenerateWithoutErrors(Models + """
            public static partial class Mapper
            {
                public static string Note(Shape shape) => shape.Note == null ? "none" : shape.Note;

                [Projectable]
                public static string Map(Shape shape) => $"{shape.Name} ({Note(shape)})";
            }
            """);

        await Assert.That(generated).Contains("$\"{shape.Name} ({(shape.Note == null ? \"none\" : shape.Note)})\"");
    }

    [Test]
    public async Task Alignment_and_format_stay_outside_the_parentheses()
    {
        var generated = await GenerateWithoutErrors(Models + """
            public static partial class Mapper
            {
                public static decimal Size(Shape shape) => shape.Size > 0 ? shape.Size : 1m;

                [Projectable]
                public static string Map(Shape shape) => $"{Size(shape),8:0.00}";
            }
            """);

        await Assert.That(generated).Contains("$\"{(shape.Size > 0 ? shape.Size : 1m),8:0.00}\"");
    }

    [Test]
    public async Task Lowered_switch_is_parenthesized_when_inlined_and_when_written_in_place()
    {
        await GenerateWithoutErrors(Models + """
            public static partial class Mapper
            {
                public static string Kind(Shape shape) => shape switch { Circle => "circle", Square => "square", _ => "?" };

                [Projectable]
                public static string Inlined(Shape shape) => $"{Kind(shape)}";

                [Projectable]
                public static string InPlace(Shape shape) => $"{shape switch { Circle => "circle", _ => "?" }}";
            }
            """);
    }

    [Test]
    public async Task Qualified_names_are_parenthesized()
    {
        var generated = await GenerateWithoutErrors(Models + """
            public static partial class Mapper
            {
                public static string Prefix(Shape shape) => Labels.Prefix;

                [Projectable]
                public static string Map(Shape shape) => $"{Labels.Prefix}/{Prefix(shape)}/{((Circle)shape).Name}";
            }
            """);

        await Assert.That(generated).Contains("$\"{(global::Labels.Prefix)}/{(global::Labels.Prefix)}/{((global::Circle)shape).Name}\"");
    }

    [Test]
    public async Task Colons_that_are_already_enclosed_do_not_add_parentheses()
    {
        var generated = await GenerateWithoutErrors(Models + """
            public static partial class Mapper
            {
                public static string Name(Shape shape) => shape.Name;
                public static string Padded(Shape shape) => $"{shape.Size:0.0}";
                public static string Trimmed(Shape shape) => shape.Name.Trim(shape.Note == null ? ' ' : '-');

                [Projectable]
                public static string Map(Shape shape) =>
                    $"{Name(shape)}|{shape.Size:0.00}|{(shape.Note == null ? "a:b" : "c")}|{Padded(shape)}|{Trimmed(shape)}|{"x:y"}";
            }
            """);

        await Assert.That(generated).Contains(
            "$\"{shape.Name}|{shape.Size:0.00}|{(shape.Note == null ? \"a:b\" : \"c\")}|{$\"{shape.Size:0.0}\"}|{shape.Name.Trim(shape.Note == null ? ' ' : '-')}|{\"x:y\"}\"");
    }

    [Test]
    public async Task Nested_and_raw_interpolated_strings_are_supported()
    {
        await GenerateWithoutErrors(Models + """"
            public static partial class Mapper
            {
                public static string Note(Shape shape) => shape.Note == null ? "none" : $"<{Kind(shape)}>";
                public static string Kind(Shape shape) => shape is Circle ? "circle" : "other";

                [Projectable]
                public static string Nested(Shape shape) => $"{Note(shape)}";

                [Projectable]
                public static string Raw(Shape shape) => $$"""{"note": "{{Note(shape)}}"}""";

                [Projectable]
                public static string Verbatim(Shape shape) => $@"\{Kind(shape)}\";
            }
            """");
    }

    [Test]
    public async Task Null_conditional_rewrite_and_adapted_and_updatable_mappings_compile()
    {
        await GenerateWithoutErrors(Models + """
            public class ShapeDto { public string Text { get; set; } = ""; }
            public class OtherDto { public string Text { get; set; } = ""; }
            public static partial class Mapper
            {
                public static string Note(Shape shape) => shape.Note == null ? "none" : shape.Note;

                [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite)]
                public static string Conditional(Shape shape) => $"{shape.Note?.Length}";

                [Updatable]
                public static ShapeDto Update(Shape shape) => new() { Text = $"{Note(shape)}" };

                [Adapt(typeof(Shape), typeof(OtherDto), Name = "Adapted")]
                public static ShapeDto Original(Shape shape) => new() { Text = $"{Note(shape)}" };
            }
            """);
    }

    private static async Task<string> GenerateWithoutErrors(string source)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp12);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "Interpolation",
            [CSharpSyntaxTree.ParseText(source, parseOptions, "Interpolation.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

        await Assert.That(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        return string.Concat(driver.GetRunResult().Results.Single().GeneratedSources.Select(s => s.SourceText.ToString()));
    }
}
