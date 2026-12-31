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
        public class Address { public string? City { get; set; } public int Number { get; set; } public Country? Country { get; set; } public List<Address> Nearby { get; set; } = new(); public int GetNumber() => Number; public System.DateTime? Built { get; set; } }
        public class Person { public System.DateTime? Born { get; set; } public Address? Address { get; set; } public List<Address> Others { get; set; } = new(); public Address? GetAddress() { return Address; } public List<Address> GetOthers() { return Others; } }
        public class External { public static System.Func<Address, bool> Filter = a => true; public static bool IsGood(Address address) { var good = true; System.GC.KeepAlive(good); return good; } public static string Prefix() { return "K"; } }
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
    public async Task Adapt_keeps_null_conditionals_in_the_mapping_method_by_default()
    {
        var (generated, _) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(Member(generated, "MapEmployee")).Contains("City = person.Address?.City");
        await Assert.That(ExpressionMember(generated, "MapEmployee")).Contains("City = (person.Address != null");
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
        await Assert.That(ExpressionMember(generated, "MapEmployee")).Contains("City = (person.Address != null");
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
        await Assert.That(generated).DoesNotContain(">> MapEmployee(");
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
    [Arguments("person.Others.Where(a => a.City!.Trim().StartsWith(\"K\")).FirstOrDefault()?.City")]
    [Arguments("person.Others.Where(a => !string.IsNullOrEmpty(a.City)).FirstOrDefault()?.City")]
    [Arguments("person.Others.OrderBy(a => System.Math.Abs(a.Number)).FirstOrDefault()?.City")]
    [Arguments("person.Others.Where(a => a.City?.StartsWith(\"K\") == true).FirstOrDefault()?.City")]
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
    [Arguments("person.Others.Where(a => a.City!.StartsWith(External.Prefix())).FirstOrDefault()?.City")]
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
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee", NullConditionalRewrite = NullConditionalRewrite.Ignore)]
                [Adapt(typeof(WidePerson), typeof(EmployeeDto), NullConditionalRewrite = NullConditionalRewrite.Ignore, Name = "MapWide", Generate = AdaptGeneration.Map)]
                public static PersonDto Map(Person person) => new() { Number = person.Address?.Number ?? -1 };
            }
            """);

        await Assert.That(Member(generated, "MapEmployee")).Contains("Number = (int?)person.Address.Number ?? -1");
        await Assert.That(Member(generated, "MapWide")).Contains("Number = person.Address.Number ?? -1");
    }

    private static string Member(string generated, string name) =>
        CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>().First(method => method.Identifier.ValueText == name).ToString();

    private static string ExpressionMember(string generated, string name) =>
        CSharpSyntaxTree.ParseText(generated).GetRoot().DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(method => method.Identifier.ValueText == name && method.ReturnType.ToString().Contains("Expression<")).ToString();

    [Test]
    [Arguments("person.Address?.Country?.Code > 5")]
    [Arguments("person.Address?.Country!.Name == null")]
    [Arguments("person.Others.FirstOrDefault()?.City == null")]
    [Arguments("person.Born?.Year < 2000")]
    [Arguments("person.Address?.City!.Length != 3")]
    public async Task Predicate_removes_the_operator_from_member_paths(string value)
    {
        var expression = await GeneratePredicate(value);

        await Assert.That(expression).DoesNotContain("? ");
    }

    [Test]
    [Arguments("person.Address?.Nearby.Any() == false")]
    [Arguments("person.Address?.GetNumber() == 0")]
    [Arguments("person.Address?.City!.StartsWith(\"K\") == false")]
    [Arguments("person.Address?.Built.HasValue == false")]
    [Arguments("person.Address?.IsLarge() == false")]
    public async Task Predicate_keeps_the_null_check_for_other_values(string value)
    {
        var expression = await GeneratePredicate(value);

        await Assert.That(expression).Contains("person.Address != null");
    }

    [Test]
    public async Task Null_check_counts_items_with_the_LINQ_method()
    {
        var expression = await GeneratePredicate("person.Address?.Nearby.Count == 0");

        await Assert.That(expression).Contains("global::System.Linq.Enumerable.Count(person.Address.Nearby)");
    }

    [Test]
    [Arguments("List<int>", true)]
    [Arguments("int[]", null)]
    [Arguments("HashSet<int>", true)]
    [Arguments("ICollection<int>", true)]
    [Arguments("IList<int>", true)]
    [Arguments("IReadOnlyList<int>", true)]
    [Arguments("Dictionary<int, string>", true)]
    [Arguments("CustomCollection", true)]
    [Arguments("DerivedCollection", true)]
    [Arguments("Page", false)]
    [Arguments("PageWithHiddenCount", false)]
    public async Task Only_the_count_of_a_collection_is_replaced(string type, bool? replaced)
    {
        // An array has no Count property, so it checks that the LINQ method is left as it is.
        var count = replaced is null ? "Count()" : "Count";
        var (generated, diagnostics) = await Generate($$"""
            public class Page : IEnumerable<int>
            {
                public int Count { get; } = 100;
                public IEnumerator<int> GetEnumerator() => new List<int>().GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public class PageWithHiddenCount : Page, IReadOnlyCollection<int> { int IReadOnlyCollection<int>.Count => 2; }
            public class CustomCollection : IReadOnlyCollection<int>
            {
                public virtual int Count => 2;
                public IEnumerator<int> GetEnumerator() => new List<int>().GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public class DerivedCollection : CustomCollection { public override int Count => 3; }
            public class Owner { public {{type}} Items { get; set; } = default!; }
            public class Holder { public Owner? Owner { get; set; } }
            [Projectable]
            public static partial class Mapper
            {
                public static int? Size(Holder holder) => holder.Owner?.Items.{{count}};
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(ExpressionMember(generated, "SizeExpression")).Contains(replaced is true
            ? "global::System.Linq.Enumerable.Count(holder.Owner.Items)"
            : $"holder.Owner.Items.{count}");
    }

    [Test]
    [Arguments("Auto")]
    [Arguments("Ignore")]
    [Arguments("Rewrite")]
    [Arguments("None")]
    public async Task Adapted_struct_source_needs_no_null_check(string policy)
    {
        var (generated, diagnostics) = await Generate($$"""
            public class Place { public string? City { get; set; } public int Number { get; set; } }
            public struct PlaceValue { public string? City { get; set; } public int Number { get; set; } }
            public class PlaceDto { public string? City { get; set; } public int? Number { get; set; } }
            public class PlaceValueDto { public string? City { get; set; } public int? Number { get; set; } }
            public static partial class Mapper
            {
                [Adapt(typeof(PlaceValue), typeof(PlaceValueDto), Name = "MapValue",
                    Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update,
                    NullConditionalRewrite = NullConditionalRewrite.{{policy}})]
                public static PlaceDto Map(Place? place) => new() { City = place?.City, Number = place?.Number };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(ExpressionMember(generated, "MapValue")).Contains("City = place.City");
        await Assert.That(generated).DoesNotContain("place?.");
        await Assert.That(generated).DoesNotContain("place != null");
    }

    [Test]
    [Arguments("City(place)")]
    [Arguments("Outer(place)")]
    [Arguments("Swapped(number: 1, value: place)")]
    [Arguments("place.ToCity()")]
    [Arguments("place?.ToCity()")]
    [Arguments("place!.Inner?.ToCity()")]
    [Arguments("City(place!.Inner)")]
    [Arguments("InnerCity(place)")]
    [Arguments("ObjectText(place)")]
    public async Task Adapted_struct_passed_to_a_helper_needs_no_null_check(string value)
    {
        foreach (var policy in new[] { "Auto", "Rewrite", "Ignore", "None" })
        {
            var (generated, diagnostics) = await Generate($$"""
                public class Place { public string? City { get; set; } public Place? Inner { get; set; } }
                public struct InnerValue { public string? City { get; set; } }
                public struct PlaceValue { public string? City { get; set; } public InnerValue Inner { get; set; } }
                public class PlaceDto { public string? City { get; set; } }
                public class PlaceValueDto { public string? City { get; set; } }
                public static partial class Mapper
                {
                    [Adapt(typeof(PlaceValue), typeof(PlaceValueDto), Name = "MapValue",
                        Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update,
                        NullConditionalRewrite = NullConditionalRewrite.{{policy}})]
                    public static PlaceDto Map(Place? place) => new() { City = {{value}} };
                    private static string? City(Place? value) => value?.City;
                    private static string? Outer(Place? outer) => City(outer);
                    private static string? Swapped(Place? value, int number) => value?.City + number;
                    private static string? InnerCity(Place? value) => value?.Inner?.City;
                    private static string? ToCity(this Place? value) => value?.City;
                    private static string? ObjectText(object? value) => value == null ? null : "text";
                }
                """);

            await Assert.That(diagnostics).IsEmpty();
            await Assert.That(generated).DoesNotContain("place?.");
            await Assert.That(generated).DoesNotContain("place != null");
        }
    }

    [Test]
    public async Task Helper_called_for_different_adapted_members_uses_the_type_of_each()
    {
        var (generated, diagnostics) = await Generate("""
            public class Place { public string? City { get; set; } }
            public struct PlaceValue { public string? City { get; set; } }
            public class Route { public Place? From { get; set; } public Place? To { get; set; } }
            public class MixedRoute { public PlaceValue From { get; set; } public Place? To { get; set; } }
            public class RouteDto { public string? Text { get; set; } }
            public class MixedRouteDto { public string? Text { get; set; } }
            public static partial class Mapper
            {
                [Adapt(typeof(MixedRoute), typeof(MixedRouteDto), Name = "MapMixed")]
                public static RouteDto Map(Route route) => new() { Text = City(route.From) + City(route.To) };
                private static string? City(Place? value) => value?.City;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(ExpressionMember(generated, "MapMixed")).DoesNotContain("route.From != null");
        await Assert.That(ExpressionMember(generated, "MapMixed")).Contains("route.To != null");
    }

    [Test]
    public async Task Adapted_source_with_another_count_is_not_replaced()
    {
        var (generated, diagnostics) = await Generate("""
            public class Page : IEnumerable<int>
            {
                public int Count { get; } = 100;
                public IEnumerator<int> GetEnumerator() => new List<int>().GetEnumerator();
                System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
            }
            public class ListOwner { public List<int> Items { get; set; } = new(); }
            public class PageOwner { public Page Items { get; set; } = new(); }
            public class ListHolder { public ListOwner? Owner { get; set; } }
            public class PageHolder { public PageOwner? Owner { get; set; } }
            public class ListSize { public int? Size { get; set; } }
            public class PageSize { public int? Size { get; set; } }
            public static partial class Mapper
            {
                [Adapt(typeof(PageHolder), typeof(PageSize), Name = "MapPage")]
                public static ListSize Map(ListHolder holder) => new() { Size = holder.Owner?.Items.Count };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(ExpressionMember(generated, "MapPage")).Contains("holder.Owner.Items.Count");
    }

    [Test]
    [Arguments("Auto")]
    [Arguments("Ignore")]
    [Arguments("Rewrite")]
    public async Task Nullable_struct_receiver_is_read_through_Value(string policy)
    {
        var (generated, diagnostics) = await Generate($$"""
            [Projectable(NullConditionalRewrite = NullConditionalRewrite.{{policy}})]
            public static partial class Mapper
            {
                public static int? Year(Person person) => person.Born?.Year;
                public static bool Old(Person person) => person.Born?.Year < 2000;
                public static int DefaultYear(Person person) => person.Address?.Built?.Year ?? 0;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("person.Born.Value.Year");
        await Assert.That(generated).Contains("person.Address.Built.Value.Year");
    }

    [Test]
    public async Task Adapted_mapping_method_keeps_null_semantics_when_a_helper_is_inlined()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]
                public static PersonDto Map(Person person) => new()
                {
                    City = person.Address?.ToCity(),
                    Number = person.Others.FirstOrDefault()?.Number
                };
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapFirst", Generate = AdaptGeneration.Map)]
                public static PersonDto First(Person person) => new()
                {
                    City = person.Others[0]?.ToCity() + person.Others[1]?.ToCity()
                };
                public static string? ToCity(this Address address) => address.City;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Member(generated, "MapEmployee")).Contains("person.Address != null");
        await Assert.That(Member(generated, "MapEmployee")).Contains("person.Others.FirstOrDefault()?.Number");
        await Assert.That(Member(generated, "MapFirst")).Contains("person.Others[0] is {} __amReceiver0");
        await Assert.That(Member(generated, "MapFirst")).Contains("person.Others[1] is {} __amReceiver1");
    }

    [Test]
    public async Task Adapted_struct_member_needs_no_null_check()
    {
        var (generated, diagnostics) = await Generate("""
            public struct Point { public string? City { get; set; } }
            public class Place { public Point Address { get; set; } }
            public static partial class Mapper
            {
                [Adapt(typeof(Place), typeof(EmployeeDto), Name = "MapPlace")]
                public static PersonDto Map(Person person) => new() { City = person.Address?.City };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Member(generated, "MapPlace")).Contains("City = person.Address.City");
        await Assert.That(ExpressionMember(generated, "MapPlace")).Contains("City = person.Address.City");
    }

    [Test]
    public async Task Adapted_mapping_method_lowers_operators_inside_a_query_expression()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class Mapper
            {
                [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee", Generate = AdaptGeneration.Map)]
                public static PersonDto Map(Person person) => new()
                {
                    City = person.Others.AsQueryable().Select(a => CountryName(a)).FirstOrDefault()
                };
                public static string? CountryName(Address address) => address.Country?.Name;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Member(generated, "MapEmployee")).Contains("a.Country != null");
    }

    private static async Task<string> GeneratePredicate(string value)
    {
        var (generated, diagnostics) = await Generate($$"""
            public static partial class Mapper
            {
                [Projectable]
                public static bool Test(Person person) => {{value}};
                public static bool IsLarge(this Address address) => address.Number > 5;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        return Member(generated, "TestExpression");
    }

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
