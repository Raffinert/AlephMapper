using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

/// <summary>
/// An IDE can reference a project as a compilation, which exposes its source code. A build references its assembly.
/// Both have to generate the same code.
/// </summary>
public class ReferencedProjectTests
{
    private const string Library = """
        using System.Collections.Generic;

        public class Item
        {
            public int Id { get; set; }
            public List<int> Ids { get; set; } = new();
            public int Next() => Id + 1;
            public int Twice => Id * 2;
        }

        public static class Helpers
        {
            public static int Body(int value) => value + 1;
            public static int Return(int value) { return value + 1; }
            public static int Block(int value) { var result = value; result++; return result; }
            public static T Generic<T>(T value) => value;
            public static int Extension(this int value) => value + 1;
            extension(int value)
            {
                public int ExtensionProperty => value + 1;
                public int ExtensionMethod() => value + 1;
            }
        }
        """;

    [Test]
    [Arguments("Helpers.Body(item.Id)", null)]
    [Arguments("Helpers.Return(item.Id)", null)]
    [Arguments("Helpers.Block(item.Id)", null)]
    [Arguments("Helpers.Generic(item.Id)", null)]
    [Arguments("item.Id.Extension()", null)]
    [Arguments("item.Next()", null)]
    [Arguments("item.Twice", null)]
    [Arguments("item.Ids.Select(Helpers.Body).Count()", null)]
    [Arguments("item.Id.ExtensionProperty", "AM0020")]
    [Arguments("item.Id.ExtensionMethod()", "AM0020")]
    public async Task Helper_of_a_referenced_project_is_handled_like_a_helper_of_an_assembly(string expression, string? diagnostic)
    {
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var library = Compile("Library", Library, references);
        using var assembly = new MemoryStream();
        await Assert.That(library.Emit(assembly).Success).IsTrue();

        var mapper = $$"""
            using AlephMapper;
            using System.Linq;

            public class Result { public int Value { get; set; } }

            public static partial class Mapper
            {
                private static int Local(Item item) => {{expression}};

                [Projectable, Updatable]
                public static Result Map(Item item) => new() { Value = Local(item) };
            }
            """;
        var project = Generate(mapper, [.. references, library.ToMetadataReference()]);
        var built = Generate(mapper, [.. references, MetadataReference.CreateFromImage(assembly.ToArray())]);

        await Assert.That(project.Diagnostics).IsEquivalentTo(built.Diagnostics);
        await Assert.That(project.Diagnostics.Distinct()).IsEquivalentTo(diagnostic is null ? Array.Empty<string>() : [diagnostic]);
        await Assert.That(project.Source).IsEqualTo(built.Source);
        await Assert.That(project.Source.Contains("MapExpression()")).IsEqualTo(diagnostic is null);
    }

    private static CSharpCompilation Compile(string name, string source, IEnumerable<MetadataReference> references) =>
        CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(source, path: name + ".cs")], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    private static (string Source, string[] Diagnostics) Generate(string mapper, IEnumerable<MetadataReference> references)
    {
        var result = CSharpGeneratorDriver.Create(new AlephSourceGenerator())
            .RunGeneratorsAndUpdateCompilation(Compile("Mapper", mapper, references), out var output, out _)
            .GetRunResult().Results.Single();
        return (string.Concat(result.GeneratedSources.Select(source => source.SourceText.ToString())),
            result.Diagnostics.Concat(output.GetDiagnostics().Where(item => item.Severity == DiagnosticSeverity.Error))
                .Select(item => item.Id).ToArray());
    }
}
