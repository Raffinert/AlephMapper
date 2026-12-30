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
        public class Country { public string? Name { get; set; } public int Code { get; set; } }
        public class Address { public string? City { get; set; } public int Number { get; set; } public Country? Country { get; set; } public List<Address> Nearby { get; set; } = new(); public int GetNumber() => Number; }
        public class Person { public Address? Address { get; set; } public List<Address> Others { get; set; } = new(); public Address? GetAddress() { return Address; } public List<Address> GetOthers() { return Others; } }
        public class External { public static System.Func<Address, bool> Filter = a => true; public static bool IsGood(Address address) { return true; } }
        public class WideAddress { public long? Number { get; set; } }
        public class WidePerson { public WideAddress? Address { get; set; } }
        public class Employee { public Address? Address { get; set; } public List<Address> Others { get; set; } = new(); }
        public class PersonDto { public string? City { get; set; } public long? Number { get; set; } }
        public class EmployeeDto { public string? City { get; set; } public long? Number { get; set; } }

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
                public static PersonDto Map(Person person) => new() { City = person.Others[0]?.City };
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
                public static PersonDto Map(Person person) => new() { City = person.Others[0]?.City };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapEmployee(global::Employee person) =>");
    }

    [Test]
    [Arguments("person.Others.FirstOrDefault()?.City")]
    [Arguments("Enumerable.FirstOrDefault(person.Others)?.City")]
    [Arguments("person.Others.Where(a => a.Number > 5 && a.City != null).OrderBy(a => a.Number).FirstOrDefault()?.City")]
    [Arguments("person.Others.Where(IsLarge).FirstOrDefault()?.City")]
    [Arguments("person.Others.FirstOrDefault(a => IsLarge(a))?.City")]
    [Arguments("person.Others.FirstOrDefault()?.Country?.Name")]
    [Arguments("person.Address?.Nearby.FirstOrDefault()?.City")]
    [Arguments("(person.Address?.Nearby.FirstOrDefault())?.City")]
    [Arguments("First(person.Others)?.City")]
    public async Task Linq_receiver_is_repeated_in_the_null_check(string value)
    {
        var (generated, diagnostics) = await GenerateCity(value);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Member(generated, "MapExpression")).Contains("!= null");
    }

    [Test]
    [Arguments("person.GetAddress()?.City")]
    [Arguments("person.Others[0]?.City")]
    [Arguments("person.Others.Where(a => a.GetNumber() > 5).FirstOrDefault()?.City")]
    [Arguments("person.Others.Where(External.IsGood).FirstOrDefault()?.City")]
    [Arguments("person.Others.Where(External.Filter).FirstOrDefault()?.City")]
    [Arguments("person.GetOthers().FirstOrDefault()?.City")]
    [Arguments("person.Others.Select(a => new Address()).FirstOrDefault()?.City")]
    [Arguments("person.Others.Select(a => a.Nearby[0]).FirstOrDefault()?.City")]
    public async Task Receiver_that_can_run_other_code_reports_AM0016(string value)
    {
        var (generated, diagnostics) = await GenerateCity(value);

        await Assert.That(diagnostics).Contains("AM0016");
        await Assert.That(generated).DoesNotContain("MapExpression");
    }

    [Test]
    public async Task Predicate_ignores_null_conditionals_by_default()
    {
        var (generated, diagnostics) = await Generate("""
            [Projectable]
            public static partial class Mapper
            {
                public static bool IsIn(Person person) => person.Address?.Country?.Name == "UA";
                public static bool First(Person person) => person.Others.FirstOrDefault()?.City == "Kyiv";
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Member(generated, "IsInExpression")).Contains("person.Address.Country.Name == \"UA\"");
        await Assert.That(Member(generated, "FirstExpression")).Contains("person.Others.FirstOrDefault().City == \"Kyiv\"");
    }

    [Test]
    public async Task Predicate_inlined_into_a_projection_uses_the_policy_of_the_projection()
    {
        var (generated, _) = await Generate("""
            [Projectable]
            public static partial class Mapper
            {
                public static bool HasCity(Person person) => person.Address?.City != null;
                public static PersonDto Map(Person person) => new() { City = HasCity(person) ? "yes" : "no" };
            }
            """);

        await Assert.That(Member(generated, "HasCityExpression")).DoesNotContain("person.Address != null");
        await Assert.That(Member(generated, "MapExpression")).Contains("person.Address != null");
    }

    [Test]
    [Arguments("Auto", false)]
    [Arguments("Rewrite", true)]
    [Arguments("Ignore", false)]
    public async Task Method_policy_overrides_the_class_policy_for_a_predicate(string policy, bool expectNullCheck)
    {
        var classPolicy = policy == "Rewrite" ? "Ignore" : "Rewrite";
        var (generated, _) = await Generate($$"""
            [Projectable(NullConditionalRewrite = NullConditionalRewrite.{{classPolicy}})]
            public static partial class Mapper
            {
                [Projectable(NullConditionalRewrite = NullConditionalRewrite.{{policy}})]
                public static bool InKyiv(Person person) => person.Address?.City == "Kyiv";
            }
            """);

        await Assert.That(generated.Contains("person.Address != null")).IsEqualTo(expectNullCheck);
    }

    [Test]
    public async Task Ignore_keeps_a_value_type_nullable_where_the_code_depends_on_it()
    {
        var (generated, _) = await Generate("""
            [Projectable(NullConditionalRewrite = NullConditionalRewrite.Ignore)]
            public static partial class Mapper
            {
                public static int Number(Person person) => person.Address?.Number ?? -1;
                public static int Code(Person person) => person.Address?.Country?.Code ?? -1;
                public static bool HasNoNumber(Person person) => person.Address?.Number == null;
                public static bool Large(Person person) => (person.Address?.Number ?? 0) > 5;
                public static bool IsNull(Person person) => person.Address?.Number is null;
                public static bool HasValue(Person person) => (person.Address?.Number).HasValue;
                public static List<int?> Numbers(Person person) => person.Others.Select(a => a.Country?.Code).ToList();
                public static int Inlined(Person person) => Optional(person) ?? -1;
                public static int? Optional(Person person) => person.Address?.Number;
            }
            """);

        await Assert.That(Member(generated, "NumberExpression")).Contains("(int?)person.Address.Number ?? -1");
        await Assert.That(Member(generated, "CodeExpression")).Contains("(int?)person.Address.Country.Code ?? -1");
        await Assert.That(Member(generated, "HasNoNumberExpression")).Contains("(int?)person.Address.Number == null");
        await Assert.That(Member(generated, "NumbersExpression")).Contains("(int?)a.Country.Code");
        await Assert.That(Member(generated, "InlinedExpression")).Contains("(int?)person.Address.Number");
    }

    [Test]
    public async Task Ignore_adds_no_cast_where_a_non_nullable_value_is_accepted()
    {
        var (generated, _) = await Generate("""
            [Projectable(NullConditionalRewrite = NullConditionalRewrite.Ignore)]
            public static partial class Mapper
            {
                public static PersonDto Map(Person person) => new() { Number = person.Address?.Number };
                public static int? Number(Person person) => person.Address?.Number;
                public static bool Large(Person person) => person.Address?.Number > 5;
                public static bool Same(Person person) => 5 == (person.Address?.Country?.Code);
                public static string? City(Person person) => person.Address?.City;
            }
            """);

        await Assert.That(generated[generated.IndexOf("partial class Mapper", StringComparison.Ordinal)..]).DoesNotContain("(int?)");
    }

    [Test]
    public async Task Adapted_mapping_method_does_not_narrow_a_member_with_another_type()
    {
        var (generated, _) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]
                [Adapt(typeof(WidePerson), typeof(EmployeeDto), Name = "MapWide", Generate = AdaptGeneration.Map)]
                public static PersonDto Map(Person person) => new() { Number = person.Address?.Number ?? -1 };
            }
            """);

        await Assert.That(Member(generated, "MapEmployee")).Contains("Number = (int?)person.Address.Number ?? -1");
        await Assert.That(Member(generated, "MapWide")).Contains("Number = person.Address.Number ?? -1");
    }

    private static string Member(string generated, string name) =>
        CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>().Single(method => method.Identifier.ValueText == name).ToString();

    private static Task<(string Generated, string[] Diagnostics)> GenerateCity(string value) => Generate($$"""
        public static partial class Mapper
        {
            [Projectable]
            public static PersonDto Map(Person person) => new() { City = {{value}} };
            public static bool IsLarge(Address address) => address.Number > 5;
            public static Address? First(List<Address> addresses) => addresses.FirstOrDefault();
        }
        """);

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
