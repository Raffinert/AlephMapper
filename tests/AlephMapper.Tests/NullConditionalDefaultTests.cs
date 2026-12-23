using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

public class NullConditionalDefaultTests
{
    private const string Models = """
        #nullable enable
        using AlephMapper;
        using System.Collections.Generic;
        using System.Linq;
        public class Address { public string? City { get; set; } }
        public class Person { public Address? Address { get; set; } public List<Address> Others { get; set; } = new(); }
        public class Employee { public Address? Address { get; set; } public List<Address> Others { get; set; } = new(); }
        public class PersonDto { public string? City { get; set; } }
        public class EmployeeDto { public string? City { get; set; } }

        """;

    [Test]
    public async Task Projectable_rewrites_null_conditionals_by_default()
    {
        var (generated, _) = await Generate("""
            public static partial class Mapper
            {
                [Projectable]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(generated).Contains("City = (person.Address != null");
    }

    [Test]
    public async Task Adapt_rewrites_null_conditionals_only_in_the_expression_by_default()
    {
        var (generated, _) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(Member(generated, "MapEmployee")).Contains("City = person.Address.City");
        await Assert.That(Member(generated, "MapEmployeeExpression")).Contains("City = (person.Address != null");
    }

    [Test]
    public async Task Explicit_adapt_policy_applies_to_the_mapping_method_and_the_expression()
    {
        var (generated, _) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee", NullConditionalRewrite = NullConditionalRewrite.Rewrite)]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(Member(generated, "MapEmployee")).Contains("City = (person.Address != null");
        await Assert.That(Member(generated, "MapEmployeeExpression")).Contains("City = (person.Address != null");
    }

    [Test]
    public async Task Explicit_ignore_on_the_class_applies_to_a_method_without_a_policy()
    {
        var (generated, _) = await Generate("""
            [Projectable(NullConditionalRewrite = NullConditionalRewrite.Ignore)]
            public static partial class Mapper
            {
                [Projectable]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(generated).Contains("City = person.Address.City");
    }

    [Test]
    public async Task Unstable_receiver_omits_only_expressions_by_default()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Projectable]
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee",
                    Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                public static PersonDto Map(Person person) => new() { City = person.Others.FirstOrDefault()?.City };
            }
            """);

        await Assert.That(diagnostics.Count(id => id == "AM0016")).IsEqualTo(2);
        await Assert.That(generated).DoesNotContain("MapExpression");
        await Assert.That(generated).DoesNotContain("MapEmployeeExpression");
        await Assert.That(generated).Contains("MapEmployee(global::Employee person) =>");
        await Assert.That(generated).Contains("MapEmployee(global::Employee person, global::EmployeeDto dest)");
    }

    [Test]
    public async Task Map_only_adaptation_does_not_report_AM0016_by_default()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee", Generate = AdaptGeneration.Map)]
                public static PersonDto Map(Person person) => new() { City = person.Others.FirstOrDefault()?.City };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapEmployee(global::Employee person) =>");
    }

    private static string Member(string generated, string name) =>
        CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>().Single(method => method.Identifier.ValueText == name).ToString();

    private static async Task<(string Generated, string[] Diagnostics)> Generate(string mapper)
    {
        var parseOptions = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "NullConditionalDefault",
            [CSharpSyntaxTree.ParseText(Models + mapper, parseOptions, "NullConditionalDefault.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var result = driver.GetRunResult().Results.Single();
        return (
            string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString())),
            result.Diagnostics.Select(d => d.Id).ToArray());
    }
}
