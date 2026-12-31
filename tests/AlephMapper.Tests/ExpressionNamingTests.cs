using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

public class ExpressionNamingTests
{
    private const string Models = """
        using AlephMapper;
        public class Person { public string First { get; set; } = ""; public string Last { get; set; } = ""; }
        public class PersonDto { public string First { get; set; } = ""; }
        public class Employee { public string First { get; set; } = ""; }
        public class EmployeeDto { public string First { get; set; } = ""; }

        """;

    [Test]
    [Arguments("[Projectable]", "MapExpression")]
    [Arguments("[Projectable(Name = \"{0}Projection\")]", "MapProjection")]
    [Arguments("[Projectable(Name = \"{0}\")]", "Map")]
    [Arguments("[Projectable(Name = \"ToListItem\")]", "ToListItem")]
    [Arguments("[Projectable(Name = \"To{0}Or{0}\")]", "ToMapOrMap")]
    [Arguments("[Projectable(Name = \"\")]", "MapExpression")]
    [Arguments("[Projectable(Name = \"{0}{1}Expression\")]", "MapPersonExpression")]
    [Arguments("[Projectable(Name = \"{Name}{Source}Expression\")]", "MapPersonExpression")]
    [Arguments("[Projectable(Name = \"{1}To{2}\")]", "PersonToPersonDto")]
    [Arguments("[Projectable(Name = \"{Source}To{Destination}\")]", "PersonToPersonDto")]
    public async Task Projectable_names_the_expression(string attribute, string expected)
    {
        var (names, diagnostics) = await Generate($$"""
            public static partial class Mapper
            {
                {{attribute}}
                public static PersonDto Map(Person person, int year) => new() { First = person.First + year };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo([expected + "(int)"]);
    }

    [Test]
    [Arguments("{0}{1}Expression")]
    [Arguments("{Name}{Source}Expression")]
    public async Task Source_type_in_the_class_name_separates_overloads(string name)
    {
        var (names, diagnostics) = await Generate($$"""
            [Projectable(Name = "{{name}}")]
            public static partial class Mapper
            {
                public static PersonDto ToDto(Person person) => new() { First = person.First };
                public static EmployeeDto ToDto(Employee employee) => new() { First = employee.First };
                public static int ToDto(Person[] people) => people.Length;
                public static int ToDto(System.Collections.Generic.Dictionary<string, Person?> people) => people.Count;
                public static int ToDto(int? value) => value ?? 0;
                public static int ToDto((int Id, Person Person) value) => value.Id;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo(["ToDtoPersonExpression()", "ToDtoEmployeeExpression()", "ToDtoPersonArrayExpression()",
            "ToDtoDictionaryOfStringAndPersonExpression()", "ToDtoNullableInt32Expression()", "ToDtoTupleOfInt32AndPersonExpression()"]);
    }

    [Test]
    public async Task Adapt_name_can_use_the_adapted_types()
    {
        var (names, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "{Source}To{Destination}")]
                public static PersonDto Map(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo(["EmployeeToEmployeeDto(global::Employee)", "EmployeeToEmployeeDto()"]);
    }

    [Test]
    public async Task Method_name_overrides_class_name()
    {
        var (names, diagnostics) = await Generate("""
            [Projectable(Name = "{0}")]
            public static partial class Mapper
            {
                public static PersonDto Inherited(Person person) => new() { First = person.First };
                [Projectable]
                public static PersonDto Unset(Person person) => new() { First = person.First };
                [Projectable(Name = "{0}Expression")]
                public static PersonDto Appended(Person person) => new() { First = person.First };
                [Projectable(Name = "Custom")]
                public static PersonDto Named(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo(["Inherited()", "Unset()", "AppendedExpression()", "Custom()"]);
    }

    [Test]
    public async Task Extension_members_can_use_the_same_name()
    {
        var (names, diagnostics) = await Generate("""
            [Projectable(Name = "{0}")]
            public static partial class Mapper
            {
                extension(Person person)
                {
                    public string FullName => person.First + " " + person.Last;
                    public PersonDto ToDto() => new() { First = person.FullName };
                }

                public static string Use(Person person) =>
                    person.FullName + person.ToDto().First + FullName().Compile()(person) + ToDto().Compile()(person).First;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).Contains("FullName()");
        await Assert.That(names).Contains("ToDto()");
    }

    [Test]
    public async Task Adapt_uses_the_exact_name_for_every_member()
    {
        var (names, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Projectable]
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "Map",
                    Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                public static PersonDto Map(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo(
            ["MapExpression()", "Map(global::Employee)", "Map()", "Map(global::Employee, global::EmployeeDto)"]);
    }

    [Test]
    public async Task Adapt_name_can_use_the_name_of_the_mapping()
    {
        var (names, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "{0}Employee")]
                public static PersonDto Map(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(names).IsEquivalentTo(["MapEmployee(global::Employee)", "MapEmployee()"]);
    }

    [Test]
    [Arguments("1abc")]
    [Arguments("class")]
    [Arguments("Map Person")]
    [Arguments("{3}Projection")]
    [Arguments("{Type}Projection")]
    [Arguments("{source}Projection")]
    [Arguments("{0")]
    [Arguments("Mapper")]
    public async Task Invalid_name_reports_AM0024(string name)
    {
        var (names, diagnostics) = await Generate($$"""
            public static partial class Mapper
            {
                [Projectable(Name = "{{name}}")]
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "{{name}}")]
                public static PersonDto Map(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEquivalentTo(["AM0024", "AM0024"]);
        await Assert.That(names).IsEmpty();
    }

    [Test]
    public async Task Class_name_without_a_placeholder_reports_AM0024_and_keeps_the_default_names()
    {
        var (names, diagnostics) = await Generate("""
            [Projectable(Name = "Custom")]
            public static partial class Mapper
            {
                public static PersonDto Map(Person person) => new() { First = person.First };
            }
            """);

        await Assert.That(diagnostics).IsEquivalentTo(["AM0024"]);
        await Assert.That(names).IsEquivalentTo(["MapExpression()"]);
    }

    [Test]
    public async Task Same_name_that_matches_another_overload_reports_AM0022()
    {
        var (names, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                public static PersonDto Map(Person person) => new() { First = person.First };
                [Projectable(Name = "{0}")]
                public static PersonDto Map(Person person, Person other) => new() { First = person.First + other.First };
            }
            """);

        await Assert.That(diagnostics).IsEquivalentTo(["AM0022"]);
        await Assert.That(names).IsEmpty();
    }

    /// <summary>Returns the signatures of the generated methods and checks that the output compiles.</summary>
    private static async Task<(string[] Names, string[] Diagnostics)> Generate(string mapper)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Preview);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "ExpressionNaming",
            [CSharpSyntaxTree.ParseText(Models + mapper, parseOptions, "ExpressionNaming.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var result = driver.GetRunResult().Results.Single();
        return (
            result.GeneratedSources.Where(source => source.HintName != "AlephMapper.Attributes.g.cs").SelectMany(source => source.SyntaxTree.GetRoot().DescendantNodes())
                .OfType<MethodDeclarationSyntax>()
                .Select(method => method.Identifier.ValueText + "(" +
                    string.Join(", ", method.ParameterList.Parameters.Select(parameter => parameter.Type)) + ")")
                .ToArray(),
            result.Diagnostics.Select(d => d.Id).ToArray());
    }
}
