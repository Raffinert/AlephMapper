using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

public class NonStaticMapperTests
{
    private const string Models = """
        #nullable enable
        using AlephMapper;
        using System.Collections.Generic;
        using System.Linq;
        public class Group { public int Id { get; set; } public string Label { get; set; } = ""; }
        public class User { public Group? Group { get; set; } public List<Group> Groups { get; set; } = new(); }

        """;

    private const string GroupDto = """
        public abstract record BaseDto { public int Id { get; init; } }
        public partial record GroupDto : BaseDto
        {
            public string Label { get; init; } = "";

            [Projectable]
            public static GroupDto? GetProjection(Group? entity)
            {
                return entity == null ? null : new GroupDto { Id = entity.Id, Label = Clean(entity.Label) };
            }

            private static string Clean(string value) { return value.Trim(); }
        }

        """;

    [Test]
    public async Task Record_can_declare_its_own_block_bodied_projection()
    {
        var (generated, _, _) = await Generate(GroupDto);

        await Assert.That(generated).Contains("partial record GroupDto");
        await Assert.That(generated).Contains("GetProjectionExpression()");
        await Assert.That(generated).Contains("Label = entity.Label.Trim()");
    }

    [Test]
    public async Task Projection_declared_on_a_dto_is_inlined_into_other_mappings()
    {
        var (generated, _, _) = await Generate(GroupDto + """
            public partial record UserDto
            {
                public GroupDto? Group { get; init; }
                public List<GroupDto?> Groups { get; init; } = new();

                [Projectable]
                public static UserDto GetProjection(User user) => new()
                {
                    Group = GroupDto.GetProjection(user.Group),
                    Groups = user.Groups.Select(GroupDto.GetProjection).ToList()
                };
            }
            """);

        await Assert.That(generated).Contains("user.Group.Label.Trim()");
        await Assert.That(generated).DoesNotContain("GroupDto.GetProjection(user");
        await Assert.That(generated).DoesNotContain("Select(GroupDto.GetProjection)");
    }

    [Test]
    public async Task Static_methods_of_types_without_attributes_stay_as_calls()
    {
        var (generated, _, _) = await Generate("""
            public class Money
            {
                private Money(int value) => Value = value;
                public int Value { get; }
                public static Money From(int value) => new Money(value);
            }
            public static partial class Mapper
            {
                [Projectable]
                public static Money Map(Group group) => Money.From(group.Id);
            }
            """);

        await Assert.That(generated).Contains("global::Money.From(group.Id)");
    }

    [Test]
    public async Task Only_generated_members_of_a_user_type_are_marked_as_generated()
    {
        var (_, output, _) = await Generate(GroupDto);
        var type = output.GetTypeByMetadataName("GroupDto")!;

        await Assert.That(HasGeneratedCode(type)).IsFalse();
        await Assert.That(HasGeneratedCode(type.GetMembers("GetProjectionExpression").Single())).IsTrue();

        static bool HasGeneratedCode(ISymbol symbol) =>
            symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == "GeneratedCodeAttribute");
    }

    [Test]
    public async Task Derived_type_with_the_same_mapping_name_compiles_without_hiding_warnings()
    {
        var (_, output, _) = await Generate(GroupDto + """
            public partial record DerivedDto : GroupDto
            {
                [Projectable]
                public static new DerivedDto GetProjection(Group? entity) => new() { Label = "derived" };
            }
            """);

        await Assert.That(output.GetDiagnostics().Where(d => d.Id == "CS0108")).IsEmpty();
    }

    [Test]
    [Arguments("partial class")]
    [Arguments("partial struct")]
    [Arguments("partial record struct")]
    [Arguments("sealed partial record")]
    public async Task Other_partial_types_can_contain_mappings(string declaration)
    {
        var (generated, _, diagnostics) = await Generate(
            "public " + declaration + " Dto { public int Id { get; set; } [Projectable] public static Dto Map(Group group) => new() { Id = group.Id }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapExpression()");
    }

    [Test]
    public async Task Attribute_on_an_instance_method_reports_AM0021()
    {
        var (generated, _, diagnostics) = await Generate(
            "public partial class Dto { [Projectable] public int Map(Group group) => group.Id; }");

        await Assert.That(diagnostics.Single().Id).IsEqualTo("AM0021");
        await Assert.That(diagnostics.Single().GetMessage()).Contains("must be static");
        await Assert.That(generated).DoesNotContain("MapExpression");
    }

    private static async Task<(string Generated, Compilation Output, Diagnostic[] Diagnostics)> Generate(string source)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.CSharp12);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "NonStaticMapper",
            [CSharpSyntaxTree.ParseText(Models + source, parseOptions, "NonStaticMapper.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var result = driver.GetRunResult().Results.Single();
        return (
            string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString())),
            output,
            result.Diagnostics.ToArray());
    }
}
