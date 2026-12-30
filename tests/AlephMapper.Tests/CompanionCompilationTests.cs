using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;

namespace AlephMapper.Tests;

/// <summary>Generated companions must compile without errors and warnings in a project with strict settings.</summary>
public class CompanionCompilationTests
{
    private const string Models = """
        using AlephMapper;
        using System;
        using System.Collections.Generic;
        using System.Linq;
        public class Image { public string Url { get; set; } = ""; public bool IsMain { get; set; } public Image? Origin { get; set; } public DateTime Taken { get; set; } }
        public class Product { public int Id { get; set; } public List<Image> Images { get; set; } = []; public Image? Cover { get; set; } }
        public class ProductDto { public int Id { get; set; } public string? Url { get; set; } public int? Year { get; set; } }

        """;

    [Test]
    [Arguments("public static partial class M { [Projectable, Updatable] private static ProductDto Map(Product p) => new() { Id = p.Id }; }", "public")]
    [Arguments("class Dto { public int Id { get; set; } } static partial class M { [Projectable, Updatable] internal static Dto Map(Product p) => new() { Id = p.Id }; }", "public")]
    [Arguments("class Dto { public int Id { get; set; } } public static partial class M { [Projectable, Updatable] internal static Dto Map(Product p) => new() { Id = p.Id }; }", "internal")]
    [Arguments("class Dto { public int Id { get; set; } } public static partial class M { [Projectable, Updatable] private static Dto Map(Product p) => new() { Id = p.Id }; }", "internal")]
    [Arguments("class Item { public int Id { get; set; } } public static partial class M { [Projectable, Updatable] internal static ProductDto Map(Product p, List<Item[]> items) => new() { Id = p.Id }; }", "internal")]
    [Arguments("interface IItem { int Id { get; } } public static partial class M { [Projectable, Updatable] internal static ProductDto Map<T>(T p) where T : IItem => new() { Id = p.Id }; }", "internal")]
    [Arguments("public partial class M { private class Dto { public int Id { get; set; } } [Projectable, Updatable] private static Dto Map(Product p) => new() { Id = p.Id }; }", "private")]
    [Arguments("public partial class M { private class Box<T> { public class Dto { public int Id { get; set; } } } [Projectable, Updatable] private static Box<int>.Dto Map(Product p) => new() { Id = p.Id }; }", "private")]
    [Arguments("public partial class M { protected class Dto { public int Id { get; set; } } [Projectable, Updatable] protected static Dto Map(Product p) => new() { Id = p.Id }; }", "protected")]
    [Arguments("public partial class M { private protected class Dto { public int Id { get; set; } } [Projectable, Updatable] private protected static Dto Map(Product p) => new() { Id = p.Id }; }", "private protected")]
    [Arguments("public partial class M { protected internal class Dto { public int Id { get; set; } } [Projectable, Updatable] protected internal static Dto Map(Product p) => new() { Id = p.Id }; }", "internal")]
    [Arguments("public class Base { protected class Dto { public int Id { get; set; } } } public partial class M : Base { [Projectable, Updatable] protected static Dto Map(Product p) => new() { Id = p.Id }; }", "protected")]
    [Arguments("public partial class Outer { private class Dto { public int Id { get; set; } } private static partial class M { [Projectable, Updatable] public static Dto Map(Product p) => new() { Id = p.Id }; } }", "public")]
    [Arguments("public partial class Outer { private class Dto { public int Id { get; set; } } public static partial class M { [Projectable, Updatable] private static Dto Map(Product p) => new() { Id = p.Id }; } }", "private")]
    public async Task Companions_are_as_accessible_as_their_signature_types_allow(string source, string expected)
    {
        var (generated, diagnostics) = await Generate(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("    " + expected + " static global::System.Linq.Expressions.Expression<");
        await Assert.That(System.Text.RegularExpressions.Regex.IsMatch(
            generated, $@"^    {expected} static .* Map(<T>)?\(.* dest\)", System.Text.RegularExpressions.RegexOptions.Multiline)).IsTrue();
    }

    [Test]
    public async Task Adapted_companions_are_as_accessible_as_the_adapted_types_allow()
    {
        var (generated, diagnostics) = await Generate("""
            class Row { public int Id { get; set; } }
            public class PublicRow { public int Id { get; set; } }
            public static partial class M
            {
                [Adapt(typeof(Row), typeof(ProductDto), Name = "MapRow", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                [Adapt(typeof(PublicRow), typeof(ProductDto), Name = "MapPublicRow")]
                public static ProductDto Map(Product p) => new() { Id = p.Id };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("internal static global::ProductDto MapRow(global::Row p) =>");
        await Assert.That(generated).Contains("internal static global::ProductDto MapRow(global::Row p, global::ProductDto dest)");
        await Assert.That(generated).Contains("internal static global::System.Linq.Expressions.Expression<global::System.Func<global::Row,");
        await Assert.That(generated).Contains("public static global::ProductDto MapPublicRow(");
        await Assert.That(generated).Contains("public static global::System.Linq.Expressions.Expression<global::System.Func<global::PublicRow,");
    }

    [Test]
    [Arguments("Map(Product p, IQueryable<Product> all)")]
    [Arguments("Map(Product p, Dictionary<string, List<int?>>? all)")]
    [Arguments("Map(Product p, (int Id, string? Name) all)")]
    [Arguments("Map(Product p, string?[]? all, int[,] other)")]
    [Arguments("Map(Product p, Func<Product?, bool>? filter)")]
    [Arguments("Map<T>(T p, List<T> all) where T : Product")]
    public async Task Documentation_of_companions_has_a_valid_cref(string signature)
    {
        var (_, diagnostics) = await Generate(
            "public static partial class M { [Projectable, Updatable] public static ProductDto " + signature + " => new() { Id = p.Id }; }");

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Documentation_of_extension_member_companions_has_a_valid_cref()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class M
            {
                extension(List<Product> products)
                {
                    [Projectable] public int Total => products.Count;
                    [Projectable, Updatable] public ProductDto Map(List<int> ids) => new() { Id = products.Count };
                }
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("TotalExpression(");
        await Assert.That(generated).Contains("MapExpression(");
    }

    [Test]
    [Arguments("Url = p.Images.FirstOrDefault(i => i.IsMain)?.Url")]
    [Arguments("Url = p.Images.FirstOrDefault(i => i.IsMain)?.Origin?.Url")]
    [Arguments("Url = p.Images.FirstOrDefault(i => i.IsMain)?.Url.Trim()")]
    [Arguments("Url = p.Cover?.Origin?.Url")]
    [Arguments("Year = p.Images.Select(i => (DateTime?)i.Taken).FirstOrDefault()?.Year")]
    public async Task Null_check_of_a_repeated_call_has_no_nullable_warnings(string assignment)
    {
        var (_, diagnostics) = await Generate(
            "public static partial class M { [Projectable] public static ProductDto Map(Product p) => new() { " + assignment + " }; }");

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Null_forgiving_operator_is_added_only_where_the_compiler_needs_it()
    {
        var (generated, _) = await Generate(
            "public static partial class M { [Projectable] public static ProductDto Map(Product p) => new() { Url = p.Images.FirstOrDefault()?.Url ?? p.Cover?.Url }; }");

        await Assert.That(generated).Contains("p.Images.FirstOrDefault()!.Url");
        await Assert.That(generated).Contains("p.Cover.Url");
    }

    [Test]
    [Arguments("[Projectable] public static ProductDto Map(Product p) { var dto = new ProductDto { Id = p.Id }; return dto; }", "single expression")]
    [Arguments("[Updatable] public static ProductDto? Map(Product? p) { if (p == null) return null; return new ProductDto { Id = p.Id }; }", "single expression")]
    [Arguments("[Adapt(typeof(Image), typeof(ProductDto), Name = \"MapImage\")] public static ProductDto Map(Product p) { var id = p.Id; return new ProductDto { Id = id }; }", "single expression")]
    [Arguments("[Projectable, Updatable] public static async System.Threading.Tasks.Task<ProductDto> Map(Product p) => new ProductDto { Id = await System.Threading.Tasks.Task.FromResult(p.Id) };", "cannot be async")]
    [Arguments("[Projectable] public static async System.Threading.Tasks.Task<ProductDto> Map(Product p) { return new ProductDto { Id = await System.Threading.Tasks.Task.FromResult(p.Id) }; }", "cannot be async")]
    [Arguments("[Projectable] public static ProductDto Map() => new ProductDto();", "source parameter")]
    [Arguments("[Projectable] public static partial ProductDto Map(Product p); public static partial ProductDto Map(Product p) { var id = p.Id; return new ProductDto { Id = id }; }", "single expression")]
    public async Task Marked_method_that_is_not_a_mapping_reports_AM0025(string method, string reason)
    {
        var (generated, diagnostics) = await Generate("public static partial class M { " + method + " }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0025"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'Map'");
        await Assert.That(diagnostics.Single().GetMessage()).Contains(reason);
        await Assert.That(diagnostics.Single().Location.IsInSource).IsTrue();
        await Assert.That(generated).DoesNotContain("class M");
    }

    [Test]
    public async Task Method_with_several_statements_does_not_affect_other_mappings()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class M
            {
                [Projectable] public static ProductDto Map(Product p) => new() { Id = p.Id };
                [Projectable] public static ProductDto MapBlock(Product p) { var id = p.Id; return new ProductDto { Id = id }; }
                [Projectable] public static partial ProductDto MapPartial(Product p);
                public static partial ProductDto MapPartial(Product p) => new() { Id = p.Id };
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0025"]);
        await Assert.That(generated).Contains("MapExpression()");
        await Assert.That(generated).Contains("MapPartialExpression()");
    }

    [Test]
    public async Task Async_extension_member_reports_AM0020()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class M
            {
                extension(Product p)
                {
                    [Projectable] public async System.Threading.Tasks.Task<int> Load() => await System.Threading.Tasks.Task.FromResult(p.Id);
                }
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0020"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("async");
        await Assert.That(generated).DoesNotContain("LoadExpression");
    }

    [Test]
    public async Task Async_helper_stays_as_a_call()
    {
        var (generated, diagnostics) = await Generate("""
            [Projectable]
            public static partial class M
            {
                public static ProductDto Map(Product p) => new() { Id = Load(p).Result };
                private static async System.Threading.Tasks.Task<int> Load(Product p) => await System.Threading.Tasks.Task.FromResult(p.Id);
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Load(p).Result");
        await Assert.That(generated).DoesNotContain("await");
    }

    [Test]
    [Arguments("p.Kind is Kind.Main", "p.Kind == global::Kind.Main")]
    [Arguments("p.Previous is Kind.Main", "p.Previous == global::Kind.Main")]
    [Arguments("p.Parent?.Kind is Kind.Main", "== global::Kind.Main")]
    [Arguments("p.Id is M.Limit", "p.Id == global::M.Limit")]
    [Arguments("p.Id is Limit", "p.Id == ")]
    [Arguments("p.Id is int.MaxValue", "p.Id == int.MaxValue")]
    [Arguments("p.Name is M.Label", "p.Name == global::M.Label")]
    [Arguments("p.Kind is Kind.Main && p.Id > 0", "&& p.Id > 0")]
    [Arguments("!(p.Kind is Kind.Main)", "p.Kind == global::Kind.Main")]
    [Arguments("(p.Kind is Kind.Main) == p.IsMain", "p.Kind == global::Kind.Main")]
    [Arguments("p.IsMain & p.Id is Limit", "p.Id == ")]
    [Arguments("Get(p) is Kind.Main", "p.Kind == global::Kind.Main")]
    [Arguments("p.Boxed is string", "p.Boxed is string")]
    [Arguments("p.Boxed is Node", "p.Boxed is global::Node")]
    public async Task Is_constant_is_generated_as_a_comparison(string condition, string expected)
    {
        var (generated, diagnostics) = await Generate(NodeModels + """
            public static partial class M
            {
                public const int Limit = 5;
                public const string Label = "main";
                private static Kind Get(Node node) => node.Kind;
                [Projectable, Adapt(typeof(Item), typeof(NodeDto), Name = "MapItem")] public static NodeDto Map(Node p) => new() { Flag =
            """ + condition + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(expected);
    }

    [Test]
    [Arguments("p.Boxed is Kind.Main")]
    [Arguments("p.Ratio is double.NaN")]
    public async Task Is_constant_that_is_not_an_ordinary_comparison_reports_AM0019(string condition)
    {
        var (_, diagnostics) = await Generate(NodeModels +
            "public static partial class M { [Projectable] public static NodeDto Map(Node p) => new() { Flag = " + condition + " }; }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0019"]);
    }

    [Test]
    public async Task Update_method_keeps_is_constant()
    {
        var (generated, diagnostics) = await Generate(NodeModels +
            "public static partial class M { [Updatable] public static NodeDto Map(Node p) => new() { Flag = p.Kind is Kind.Main }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("p.Kind is global::Kind.Main");
    }

    private const string NodeModels = """
        public enum Kind { Other, Main }
        public class Node { public int Id { get; set; } public string Name { get; set; } = ""; public Kind Kind { get; set; } public Kind? Previous { get; set; } public Node? Parent { get; set; } public object Boxed { get; set; } = ""; public bool IsMain { get; set; } public double Ratio { get; set; } }
        public class Item : Node;
        public class NodeDto { public bool Flag { get; set; } }

        """;

    [Test]
    public async Task Attribute_on_a_class_does_not_report_its_ordinary_methods()
    {
        var (_, diagnostics) = await Generate("""
            [Projectable]
            public static partial class M
            {
                public static ProductDto Map(Product p) => new() { Id = p.Id };
                public static void Log(Product p) { Console.WriteLine(p.Id); Console.WriteLine(); }
                public static ProductDto Empty() => new();
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
    }

    private const string OwnerModels = """
        public class Owner { public int Id { get; set; } public Product? Product { get; set; } public List<Product> Products { get; set; } = []; }
        public class OwnerDto { public int Id { get; set; } public string? Text { get; set; } public ProductDto? Product { get; set; } public List<ProductDto> Products { get; set; } = []; }

        """;

    [Test]
    public async Task Private_helper_after_a_null_conditional_operator_is_inlined_into_another_mapper()
    {
        var (generated, diagnostics) = await Generate(OwnerModels + """
            public static class Helpers
            {
                public static OwnerDto ToDto(this Owner o) => new() { Id = o.Id, Product = o.Product?.ToProductDto() };
                private static ProductDto ToProductDto(this Product p) => new() { Id = p.Id };
            }
            public class Root { public Owner Owner { get; set; } = new(); }
            public class RootDto { public OwnerDto? Owner { get; set; } }
            public static partial class M
            {
                [Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
                public static RootDto Map(Root r) => new() { Owner = r.Owner.ToDto() };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).DoesNotContain("ToProductDto");
        await Assert.That(generated).Contains("r.Owner.Product.Id");
    }

    [Test]
    public async Task Private_constant_of_a_helper_is_replaced_with_its_value()
    {
        var (generated, diagnostics) = await Generate(OwnerModels + """
            public static class Helpers
            {
                private const string Prefix = "owner-";
                public static string Describe(Owner o) => Prefix + o.Id;
            }
            public static partial class M
            {
                [Projectable, Updatable]
                public static OwnerDto Map(Owner o) => new() { Text = Helpers.Describe(o) };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("\"owner-\"");
        await Assert.That(generated).DoesNotContain("Helpers.Prefix");
    }

    [Test]
    [Arguments("private static readonly string Prefix = \"a\"; public static string Describe(Owner o) => Prefix + o.Id;", "Helpers.Prefix")]
    [Arguments("private static string Format(int id) { var text = id.ToString(); return text; } public static string Describe(Owner o) => Format(o.Id);", "Helpers.Format(int)")]
    [Arguments("private class Box { public string Text { get; set; } = \"\"; } public static string Describe(Owner o) => new Box { Text = \"a\" }.Text;", "Helpers.Box")]
    public async Task Inaccessible_member_of_an_inlined_helper_reports_AM0026(string members, string expected)
    {
        var (generated, diagnostics) = await Generate(OwnerModels +
            "public static class Helpers { " + members + " }\n" +
            "public static partial class M { [Projectable, Updatable] public static OwnerDto Map(Owner o) => new() { Text = Helpers.Describe(o) }; }");

        await Assert.That(diagnostics.Select(d => d.Id).Distinct()).IsEquivalentTo(["AM0026"]);
        await Assert.That(diagnostics[0].GetMessage()).Contains(expected);
        await Assert.That(generated).DoesNotContain("MapExpression");
    }

    [Test]
    public async Task Private_setter_used_by_an_inlined_helper_reports_AM0026()
    {
        var (_, diagnostics) = await Generate("""
            public partial class Closed
            {
                public int Id { get; private set; }
                [Projectable]
                public static Closed From(Product p) => new() { Id = p.Id };
            }
            public class ClosedOwner { public Closed? Value { get; set; } }
            public static partial class M { [Projectable] public static ClosedOwner Map(Product p) => new() { Value = Closed.From(p) }; }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0026"]);
        await Assert.That(diagnostics[0].GetMessage()).Contains("Closed.Id");
    }

    [Test]
    public async Task Compiler_generated_members_of_an_inlined_helper_are_accessible()
    {
        var (generated, diagnostics) = await Generate(OwnerModels + """
            public static class Helpers
            {
                public static List<string> Describe(Owner o) => o.Products.Select(p => new { p.Id, First = p.Images.Count }).Where(x => x.Id > x.First).Select(x => x.Id.ToString()).ToList();
                public static int Sum(this Owner o) => (o.Id, o.Products.Count).Item2 + o.Products.ToDictionary(p => p.Id)[1].Id + new int[] { 1, 2 }.Length;
            }
            public class SummaryDto { public List<string> Lines { get; set; } = []; public int Sum { get; set; } }
            public static partial class M
            {
                [Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
                public static SummaryDto Map(Owner o) => new() { Lines = Helpers.Describe(o), Sum = o.Sum() };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).DoesNotContain("Helpers.");
    }

    [Test]
    public async Task Private_members_of_the_mapper_and_of_its_enclosing_class_are_used()
    {
        var (_, diagnostics) = await Generate(OwnerModels + """
            public static partial class Outer
            {
                private static readonly string Prefix = "a";
                private static string Describe(Owner o) => Prefix + o.Id;
                public static partial class M
                {
                    private static readonly string Suffix = "b";
                    private static string Finish(Owner o) => Describe(o) + Suffix;
                    [Projectable, Updatable]
                    public static OwnerDto Map(Owner o) => new() { Text = Finish(o) };
                }
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
    }

    private const string OptionalModels = """
        public class OptionalDto
        {
            public OptionalDto(int rank = 7) { }
            public string? Text { get; set; }
        }
        public static class Text
        {
            public static string Format(int id, string? prefix = null, bool upper = true) { var text = prefix + id; return upper ? text.ToUpperInvariant() : text; }
            public static string Join(params string[] parts) { var text = string.Concat(parts); return text; }
        }

        """;

    [Test]
    [Arguments(LanguageVersion.CSharp12)]
    [Arguments(LanguageVersion.CSharp13)]
    public async Task Omitted_optional_arguments_are_explicit_in_expressions_before_CSharp_14(LanguageVersion version)
    {
        var (generated, diagnostics) = await Generate(OptionalModels + """
            public static partial class M
            {
                [Projectable]
                public static OptionalDto Call(Product p) => new() { Text = Text.Format(p.Id) + Text.Join() + System.Text.Json.JsonSerializer.Serialize(p.Images) };
                [Projectable]
                public static OptionalDto Creation(Product p) => new OptionalDto { Text = Text.Format(p.Id, "a") };
            }
            """, version);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Format(p.Id, default(string?), true)");
        await Assert.That(generated).Contains("Format(p.Id, \"a\", true)");
        await Assert.That(generated).Contains("global::OptionalDto(7)");
        await Assert.That(generated).Contains("default(global::System.Text.Json.JsonSerializerOptions?)");
    }

    [Test]
    public async Task Omitted_optional_arguments_are_not_changed_where_the_language_allows_them()
    {
        const string mapper = "public static partial class M { [ATTRIBUTE] public static OptionalDto Map(Product p) => new() { Text = Text.Format(p.Id) }; }";
        var (expression, expressionDiagnostics) = await Generate(OptionalModels + mapper.Replace("ATTRIBUTE", "Projectable"));
        var (update, updateDiagnostics) = await Generate(OptionalModels + mapper.Replace("ATTRIBUTE", "Updatable"), LanguageVersion.CSharp12);

        await Assert.That(expressionDiagnostics).IsEmpty();
        await Assert.That(updateDiagnostics).IsEmpty();
        await Assert.That(expression).Contains("Format(p.Id)");
        await Assert.That(update).Contains("Format(p.Id)");
    }

    [Test]
    public async Task Default_values_of_the_original_constructor_are_not_passed_to_the_adapted_type()
    {
        var (generated, diagnostics) = await Generate("""
            public class First { public First(int id, string status = "first") { } }
            public class Second { public Second(int id, string status = "second") { } }
            public static partial class M
            {
                [Adapt(typeof(Product), typeof(Second), Name = "Adapted")]
                public static First Map(Product p) => new(p.Id);
            }
            """, LanguageVersion.CSharp12);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).DoesNotContain("\"first\"");
        await Assert.That(generated).Contains("\"second\"");
    }

    private const string MarkedModels = """
        public class Marked { public int Id { get; set; } [System.Diagnostics.CodeAnalysis.Experimental("EXP001")] public int Next { get; set; } [Obsolete] public int Old { get; set; } [Obsolete("Use Id")] public int Older { get; set; } }
        [System.Diagnostics.CodeAnalysis.Experimental("EXP002")] public class Preview { public int Id { get; set; } }
        public class MarkedDto { public int Id { get; set; } [System.Diagnostics.CodeAnalysis.Experimental("EXP003")] public int Next { get; set; } }

        """;

    [Test]
    public async Task Experimental_and_obsolete_members_are_not_reported_again_in_generated_code()
    {
        var (generated, diagnostics) = await Generate(MarkedModels + """
            #pragma warning disable EXP001, EXP002, EXP003, CS0612, CS0618
            public static class Helpers { public static int Sum(Marked m) => m.Old + m.Older; }
            public static partial class M
            {
                [Projectable, Updatable]
                public static MarkedDto Map(Marked m) => new() { Id = Helpers.Sum(m), Next = m.Next };
                [Projectable, Updatable]
                public static ProductDto FromPreview(Preview p) => new() { Id = p.Id };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        foreach (var id in new[] { "EXP001", "EXP002", "EXP003", "CS0612", "CS0618" })
            await Assert.That(generated).Contains("#pragma warning disable " + id);
    }

    [Test]
    public async Task Experimental_members_of_adapted_types_are_not_reported_in_generated_code()
    {
        var (_, diagnostics) = await Generate(MarkedModels + """
            #pragma warning disable EXP001, EXP003
            public class Plain { public int Id { get; set; } public int Next { get; set; } }
            public static partial class M
            {
                [Adapt(typeof(Marked), typeof(MarkedDto), Name = "Adapted")]
                public static Plain Map(Plain p) => new() { Id = p.Id, Next = p.Next };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Ordinary_mapping_has_no_pragma_for_marked_members()
    {
        var (generated, _) = await Generate("public static partial class M { [Projectable] public static ProductDto Map(Product p) => new() { Id = p.Id }; }");

        await Assert.That(generated).DoesNotContain("#pragma warning disable CS06");
        await Assert.That(generated).DoesNotContain("#pragma warning disable EXP");
    }

    private const string GenericModels = """
        public class Box<T> { public static readonly Box<T> Default = new(); public T Value { get; set; } = default!; public List<T> Items { get; set; } = []; public class Part { public T Value { get; set; } = default!; } }
        public class Source { public int Id { get; set; } public Box<int> Count { get; set; } = new(); public int? Rank { get; set; } public string Name { get; set; } = ""; public string? Note { get; set; } public Box<int>? Numbers { get; set; } public Box<string?>? Notes { get; set; } public List<int> Ids { get; set; } = []; public List<Product> Products { get; set; } = []; }
        public class Target { public int Id { get; set; } public int? Rank { get; set; } public string? Name { get; set; } public object? Any { get; set; } public bool Flag { get; set; } public Box<int>? Numbers { get; set; } public Box<string?>? Notes { get; set; } public List<int> Ids { get; set; } = []; }

        """;

    [Test]
    [Arguments("static Box<T> Get<T>(Box<T>? b) => b ?? Box<T>.Default;", "Numbers = H.Get(s.Numbers), Notes = H.Get(s.Notes)", "global::Box<int>.Default")]
    [Arguments("static Box<T> Get<T>(this Box<T>? b) => b ?? Box<T>.Default;", "Numbers = s.Numbers.Get()", "global::Box<int>.Default")]
    [Arguments("static Box<T> Get<T>(T v) => new() { Value = v };", "Numbers = H.Get(s.Id), Notes = H.Get(s.Note)", "new global::Box<string?>")]
    [Arguments("static object Get<T>(T v) => new Box<T>.Part { Value = v };", "Any = H.Get(s.Id)", "global::Box<int>.Part")]
    [Arguments("static Box<T> Outer<T>(T v) => Inner<T, string>(v); static Box<A> Inner<A, B>(A v) => typeof(B) == typeof(A) ? Box<A>.Default : new Box<A> { Value = v };", "Numbers = H.Outer(s.Id)", "typeof(string) == typeof(int)")]
    [Arguments("static object Get<T>(T v) => typeof(T);", "Any = H.Get(s.Note)", "typeof(string)")]
    [Arguments("static object? Get<T>(object? v) where T : class => v as T;", "Any = H.Get<string>(s.Note)", "as string")]
    [Arguments("static bool Is<T>(object? v) => v is T;", "Flag = H.Is<string>(s.Note)", "is string")]
    [Arguments("static T? Get<T>(T v) where T : struct => (T?)v;", "Rank = H.Get(s.Id)", "(int?)")]
    [Arguments("static T? Get<T>(List<T> v) => v.Count > 0 ? v[0] : default(T?);", "Id = H.Get(s.Ids)", "default(int)")]
    [Arguments("static (T First, U? Second)[] Get<T, U>(T a, U b) => new (T First, U? Second)[0];", "Any = H.Get(s.Id, s.Note)", "new (int First, string? Second)[0]")]
    [Arguments("static List<T> Get<T>(List<T> v, T first) => new List<T>(v.Select((T x) => x)) { first };", "Ids = H.Get(s.Ids, s.Id)", "(int x)")]
    [Arguments("static T[] Get<T>(T v) => new T[] { v };", "Any = H.Get(s.Id)", "new int[]")]
    [Arguments("static T Get<T>(T v) where T : new() => v == null ? new T() : v;", "Id = H.Get(s.Id)", "new int()")]
    [Arguments("static List<T> Get<T>(IEnumerable<T> v) => [.. v];", "Ids = H.Get(s.Ids)", "IEnumerable<int>)(s.Ids)")]
    public async Task Type_parameters_of_an_inlined_helper_are_replaced(string helpers, string members, string expected)
    {
        var (generated, diagnostics) = await Generate(GenericModels +
            "public static class H { " + helpers.Replace("static ", "public static ") + " }\n" +
            "public static partial class M { [Projectable, Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)] public static Target Map(Source s) => new() { " + members + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(expected);
        await Assert.That(generated).DoesNotContain("H.");
    }

    [Test]
    [Arguments("static T Get<T>(T v, T other) => v ?? other;", "Id = H.Get(s.Id, 5)", "Id = s.Id")]
    [Arguments("static T Get<T>(T v, T other) => v ?? other;", "Rank = H.Get(s.Rank, 5)", "s.Rank ?? ")]
    [Arguments("static bool IsMissing<T>(T v) => v == null;", "Flag = H.IsMissing(s.Id)", "Flag = (object)(s.Id) == null")]
    [Arguments("static bool IsMissing<T>(T v) => v is not null;", "Flag = H.IsMissing(s.Id)", "Flag = ((object)(s.Id) != null)")]
    [Arguments("static bool HasValue<T>(Box<T> b) => b.Value is not null;", "Flag = H.HasValue(s.Count)", "(object)(s.Count.Value) != null")]
    [Arguments("static bool HasValue<T>(Box<T> b) => !(b.Value is null);", "Flag = H.HasValue(s.Count)", "(object)(s.Count.Value) == null")]
    [Arguments("static bool IsMissing<T>(T v) => v == null;", "Flag = H.IsMissing(s.Rank)", "s.Rank == null")]
    [Arguments("static string? Text<T>(T v) => v?.ToString();", "Name = H.Text(s.Id)", "s.Id.ToString()")]
    [Arguments("static string? Text<T>(T v) => v?.ToString();", "Name = H.Text(s.Name)", "s.Name")]
    public async Task Null_checks_of_a_type_parameter_follow_the_actual_type(string helper, string members, string expected)
    {
        var (generated, diagnostics) = await Generate(GenericModels +
            "public static class H { public " + helper + " }\n" +
            "public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { " + members + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(expected);
        await Assert.That(generated).DoesNotContain("H.");
    }

    [Test]
    [Arguments("static int Get(Box<int> b) => b.Value;", "Id = H.Get(s.Numbers!)", "Id = s.Numbers!.Value")]
    [Arguments("static int Get(this Box<int> b, Box<int> other) => b.Value + other.Value;", "Id = s.Count.Get(s.Numbers!)", "Id = s.Count.Value + s.Numbers!.Value")]
    [Arguments("static int Get(Box<int> a, Box<int> b) => a.Value - b.Value;", "Id = H.Get(b: s.Numbers!, a: s.Count)", "Id = s.Count.Value - s.Numbers!.Value")]
    [Arguments("static T Get<T>(Box<T> b) => b.Value;", "Id = H.Get((s.Numbers!)), Name = H.Get(s.Notes!)", "Id = (s.Numbers!).Value")]
    [Arguments("static int Get(Box<int>? b) => b!.Value;", "Id = H.Get(s.Numbers!)", "Id = s.Numbers!.Value")]
    [Arguments("static int? Get(Box<int>? b) => b?.Value;", "Rank = H.Get(s.Numbers!)", "? (s.Numbers!.Value)")]
    [Arguments("static int Get(Box<int> b) => b.Value;", "Id = H.Get(H.Same(s.Numbers!)!)", "Id = s.Numbers!.Value")]
    [Arguments("static string Get(string v) => v + v;", "Name = H.Get(null!)", "Name = ((string)(null!)) + ((string)(null!))")]
    [Arguments("static string Get(string v) => v + v;", "Name = H.Get(default!)", "Name = ((string)(default!)) + ((string)(default!))")]
    public async Task Null_forgiving_argument_does_not_prevent_inlining(string helper, string members, string expected)
    {
        var (generated, diagnostics) = await Generate(GenericModels +
            "public static class H { public " + helper + " public static Box<int>? Same(Box<int> v) => v; }\n" +
            "public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { " + members + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).DoesNotContain("H.");
        await Assert.That(generated).Contains(expected);
    }

    [Test]
    public async Task Null_check_of_a_parameter_that_is_never_null_is_constant()
    {
        var (generated, diagnostics) = await Generate("""
            public static class H { public static bool HasValue<T>(T v) => v is not null; }
            public static partial class M { [Projectable] public static bool Map(int id) => H.HasValue(id); }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("id => true");
    }

    [Test]
    public async Task Type_parameters_of_the_class_of_a_helper_are_replaced()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H<T> { public static class Nested<U> { public static Box<T> Get(T v, U other) => new Box<T> { Value = v, Items = new List<T>() }; } }
            public static partial class M
            {
                [Projectable, Updatable]
                public static Target Map(Source s) => new() { Numbers = H<int>.Nested<string>.Get(s.Id, s.Name) };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("new global::System.Collections.Generic.List<int>()");
    }

    [Test]
    public async Task Type_parameters_of_a_generic_mapping_are_passed_to_a_helper()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H { public static Box<T> Get<T>(List<T> v) => new Box<T> { Items = v ?? new List<T>() }; }
            public static partial class M
            {
                [Projectable, Updatable]
                public static Box<Box<TItem>> Map<TItem>(Box<Box<TItem>> s) => new() { Items = H.Get(s.Items).Items };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("new global::System.Collections.Generic.List<global::Box<TItem>>()");
    }

    [Test]
    public async Task Generic_helper_used_as_a_method_group_is_expanded()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H { public static Box<T> Wrap<T>(T v) => new Box<T> { Value = v }; }
            public class BoxesDto { public List<Box<int>> Boxes { get; set; } = []; }
            public static partial class M { [Projectable] public static BoxesDto Map(Source s) => new() { Boxes = s.Ids.Select(H.Wrap<int>).ToList() }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("new global::Box<int>");
    }

    [Test]
    public async Task Helper_with_an_anonymous_type_argument_is_expanded_only_when_the_type_is_not_named()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H
            {
                public static IEnumerable<T> Page<T>(this IEnumerable<T> v) => v.Take(10);
                public static List<T> Copy<T>(this IEnumerable<T> v) => new List<T>(v);
            }
            public static partial class M
            {
                [Projectable]
                public static Target Map(Source s) => new()
                {
                    Id = s.Products.Select(p => new { p.Id }).Page().Count(),
                    Rank = s.Products.Select(p => new { p.Id }).Copy().Count
                };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(".Take(10)");
        await Assert.That(generated).Contains(".Copy()");
        await Assert.That(generated).DoesNotContain("anonymous");
    }

    [Test]
    public async Task Helper_that_uses_a_static_member_of_a_type_parameter_stays_as_a_call()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H { public static T Parse<T>(string v) where T : IParsable<T> => T.Parse(v, null); }
            public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { Id = H.Parse<int>(s.Name) }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("H.Parse<int>(s.Name)");
    }

    [Test]
    public async Task Overload_selected_in_a_generic_helper_is_preserved()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class Calls
            {
                public static string Format(object? v) { var text = "object"; return text; }
                public static string Format(int v) { var text = "int"; return text; }
            }
            public static class H { public static string Text<T>(T v) => Calls.Format(v); }
            public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { Name = H.Text(s.Id) }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Calls.Format(((object?)(s.Id)))");
    }

    [Test]
    public async Task Reference_comparison_in_a_generic_helper_does_not_become_an_operator_call()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class H { public static bool Same<T>(T a, T b) where T : class => a == b; }
            public static partial class M
            {
                [Projectable, Updatable]
                public static Target Map(Source s) => new() { Flag = H.Same(s.Name, "a"), Any = H.Same(s.Ids, s.Ids) };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("H.Same(s.Name, \"a\")");
        await Assert.That(generated).Contains("s.Ids == s.Ids");
    }

    [Test]
    public async Task Default_values_of_a_generic_call_use_the_actual_types()
    {
        var (generated, diagnostics) = await Generate(GenericModels + """
            public static class Calls { public static Box<T> Make<T>(T v, List<T>? more = null, T? last = default) { var box = new Box<T> { Value = v }; return box; } }
            public static class H { public static Box<T> Get<T>(T v) => Calls.Make(v); }
            public static partial class M { [Projectable] public static Target Map(Source s) => new() { Numbers = H.Get(s.Id), Notes = H.Get(s.Note), Any = Calls.Make<int?>(s.Rank) }; }
            """, LanguageVersion.CSharp12);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<int>?), default(int))");
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<string?>?), default(string?))");
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<int?>?), default(int?))");
    }

    /// <summary>Returns the warnings and errors of the generator and those of the compiler in the generated code.</summary>
    private static async Task<(string Generated, Diagnostic[] Diagnostics)> Generate(
        string source, LanguageVersion version = LanguageVersion.Latest)
    {
        var parseOptions = CSharpParseOptions.Default
            .WithLanguageVersion(version)
            .WithDocumentationMode(DocumentationMode.Diagnose);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        var compilation = CSharpCompilation.Create(
            "CompanionCompilation",
            [CSharpSyntaxTree.ParseText(Models + source, parseOptions, "CompanionCompilation.cs")],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var driver = CSharpGeneratorDriver
            .Create(generators: [new AlephSourceGenerator().AsSourceGenerator()], parseOptions: parseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var original = compilation.SyntaxTrees.Single();

        await Assert.That(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error)).IsEmpty();
        var result = driver.GetRunResult().Results.Single();
        return (
            string.Concat(result.GeneratedSources.Select(s => s.SourceText.ToString())),
            output.GetDiagnostics()
                // Missing documentation of the generated attributes.
                .Where(d => d.Severity == DiagnosticSeverity.Warning && d.Location.SourceTree != original && d.Id != "CS1591")
                .Concat(result.Diagnostics)
                .ToArray());
    }
}
