using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Testing;
using System.Text.RegularExpressions;

namespace AlephMapper.Tests;

/// <summary>Members with <c>[NotInlined]</c> stay in the generated code.</summary>
public class NotInlinedTests
{
    private const string Models = """
        public class Order
        {
            public int Id { get; set; } public int Price { get; set; } public int? Discount { get; set; } public Order? Parent { get; set; } public List<Order> Parts { get; set; } = [];
            public int Inlined => Price + 1;
            [NotInlined] public int Loud => Price + 1;
            [NotInlined(SuppressFullLoadWarning = true)] public int Quiet => Price + 1;
            public int QuietGetter { [NotInlined(SuppressFullLoadWarning = true)] get { return Price + 1; } }
            [NotInlined(SuppressFullLoadWarning = true)] public virtual int Virtual => Price + 1;
        }
        public class Helpers
        {
            [NotInlined] public static int Loud(Order o) => o.Price + 1;
            [NotInlined] public static int LoudNumber(int price) => price + 1;
            [NotInlined(SuppressFullLoadWarning = true)] public static int Quiet(Order o) => o.Price + 1;
            [NotInlined(SuppressFullLoadWarning = false)] public static int Explicit(Order o) => o.Price + 1;
            [NotInlined(SuppressFullLoadWarning = true)] public static T Generic<T>(T value) => value;
            [NotInlined(SuppressFullLoadWarning = true)] public static int Block(Order o) { for (;;) { } }
            public static int Nested(Order o) => Quiet(o) + o.Id;
        }
        public static class Extensions
        {
            [NotInlined] public static int LoudReduced(this Order o) => o.Price + 1;
            [NotInlined(SuppressFullLoadWarning = true)] public static int QuietReduced(this Order o) => o.Price + 1;
            extension(Order o)
            {
                public int InlinedMember => o.Price + 1;
                [NotInlined] public int LoudMember => o.Price + 1;
                [NotInlined(SuppressFullLoadWarning = true)] public int QuietMember => o.Price + 1;
                public int QuietGetter { [NotInlined(SuppressFullLoadWarning = true)] get => o.Price + 1; }
                [NotInlined] public int LoudCall(int factor) => o.Price * factor;
                [NotInlined(SuppressFullLoadWarning = true)] public int QuietCall(int factor) => o.Price * factor;
                public static int Shared { [NotInlined] get => 5; }
            }
            extension(int number) { [NotInlined] public int Next => number + 1; }
            extension<T>(List<T> items) { [NotInlined(SuppressFullLoadWarning = true)] public int Size => items.Count; }
        }
        public class OrderDto { public int Value { get; set; } public int? Optional { get; set; } public List<int>? Values { get; set; } }

        """;

    private static Task<(string Generated, Diagnostic[] Diagnostics)> Map(string assignment) => CompanionCompilationTests.Generate(Models +
        "public static partial class M { [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite), Updatable] public static OrderDto Map(Order o) => new() { " + assignment + " }; }");

    private static string Expression(string generated) => generated[generated.IndexOf("MapExpression", StringComparison.Ordinal)..];

    [Test]
    [Arguments("Value = Helpers.LoudNumber(o.Price)", "global::Helpers.LoudNumber(o.Price)")]
    [Arguments("Value = Helpers.Quiet(o)", "global::Helpers.Quiet(o)")]
    [Arguments("Value = Helpers.Generic(o).Price", "global::Helpers.Generic(o).Price")]
    [Arguments("Value = Helpers.Block(o)", "global::Helpers.Block(o)")]
    [Arguments("Value = Helpers.Nested(o)", "global::Helpers.Quiet(o) + o.Id")]
    [Arguments("Values = o.Parts.Select(Helpers.Quiet).ToList()", ".Select(global::Helpers.Quiet)")]
    [Arguments("Values = o.Parts.Select(p => Helpers.Quiet(p)).ToList()", "global::Helpers.Quiet(p)")]
    [Arguments("Value = o.QuietReduced()", "o.QuietReduced()")]
    [Arguments("Value = o.Parent!.QuietReduced()", "o.Parent!.QuietReduced()")]
    [Arguments("Value = o.QuietCall(3)", "o.QuietCall(3)")]
    [Arguments("Value = o.QuietMember", "global::Extensions.get_QuietMember(o)")]
    [Arguments("Value = o.QuietGetter + Extensions.QuietReduced(o)", "global::Extensions.QuietReduced(o)")]
    [Arguments("Value = o.Parent!.QuietMember", "global::Extensions.get_QuietMember(o.Parent!)")]
    [Arguments("Values = o.Parts.Select(p => p.QuietMember).ToList()", "global::Extensions.get_QuietMember(p)")]
    [Arguments("Optional = o.Parent?.QuietMember", "global::Extensions.get_QuietMember(o.Parent)")]
    [Arguments("Optional = o.Parent?.QuietReduced()", "o.Parent.QuietReduced()")]
    [Arguments("Value = Order.Shared", "global::Extensions.get_Shared()")]
    [Arguments("Value = o.Parts.Size", "global::Extensions.get_Size(o.Parts)")]
    [Arguments("Value = o.Quiet", "Value = o.Quiet")]
    [Arguments("Value = o.QuietGetter", "Value = o.QuietGetter")]
    [Arguments("Value = o.Virtual", "Value = o.Virtual")]
    [Arguments("Optional = o.Parent?.Quiet", "o.Parent.Quiet")]
    public async Task Member_stays_without_a_warning(string assignment, string expected)
    {
        var (generated, diagnostics) = await Map(assignment);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(Expression(generated)).Contains(expected);
    }

    [Test]
    [Arguments("Value = Helpers.Loud(o)", "AM0028", "'Helpers.Loud'", "Helpers.Loud(o)")]
    [Arguments("Value = Helpers.Explicit(o)", "AM0028", "'Helpers.Explicit'", "Helpers.Explicit(o)")]
    [Arguments("Values = o.Parts.Select(Helpers.Loud).ToList()", "AM0028", "'Helpers.Loud'", "Helpers.Loud")]
    [Arguments("Value = o.LoudReduced()", "AM0028", "'Extensions.LoudReduced'", "o.LoudReduced()")]
    [Arguments("Value = o.LoudCall(2)", "AM0028", "'Extensions.LoudCall'", "o.LoudCall(2)")]
    [Arguments("Value = o.LoudMember", "AM0028", "'Extensions.LoudMember'", "o.LoudMember")]
    [Arguments("Optional = o.Parent?.LoudMember", "AM0028", "'Extensions.LoudMember'", ".LoudMember")]
    [Arguments("Value = o.Loud", "AM0029", "'Order.Loud'", "o.Loud")]
    public async Task Member_that_receives_a_whole_object_is_reported(string assignment, string id, string name, string code)
    {
        var (generated, diagnostics) = await Map(assignment);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo([id]);
        var diagnostic = diagnostics.Single();
        await Assert.That(diagnostic.GetMessage()).Contains(name);
        await Assert.That(diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)).IsEqualTo(code);
        await Assert.That(generated).Contains("MapExpression");
    }

    [Test]
    public async Task Other_members_are_still_inlined()
    {
        var (generated, diagnostics) = await Map("Value = o.Inlined + o.InlinedMember");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Value = (o.Price + 1) + (o.Price + 1)");
    }

    [Test]
    [Arguments("Rewrite", "Optional = o.Parent?.QuietMember", "o.Parent != null ? (global::Extensions.get_QuietMember(o.Parent))")]
    [Arguments("Ignore", "Optional = o.Parent?.QuietMember", "global::Extensions.get_QuietMember(o.Parent")]
    [Arguments("Ignore", "Optional = o.Parent?.QuietReduced()", "o.Parent.QuietReduced()")]
    [Arguments("Ignore", "Value = o.Parent?.QuietMember ?? 0", "global::Extensions.get_QuietMember(o.Parent")]
    [Arguments("Auto", "Value = o.Parent?.Parent?.QuietMember.Next ?? 0", "global::Extensions.get_Next(global::Extensions.get_QuietMember(o.Parent.Parent))")]
    [Arguments("Auto", "Value = o.Discount?.Next ?? 0", "global::Extensions.get_Next(o.Discount.Value)")]
    [Arguments("Auto", "Values = o.Parts.Select(p => new { p.QuietMember, p.Quiet }).Select(x => x.QuietMember + x.Quiet).ToList()", "QuietMember = global::Extensions.get_QuietMember(p)")]
    public async Task Getter_call_keeps_null_checks_and_names(string policy, string assignment, string expected)
    {
        var (generated, diagnostics) = await CompanionCompilationTests.Generate(Models +
            "public static partial class M { [Projectable(NullConditionalRewrite = NullConditionalRewrite." + policy + ")] public static OrderDto Map(Order o) => new() { " + assignment + " }; }");

        // Ignore removes the check, so the compiler can warn about the nullable argument, as for any other kept call.
        await Assert.That(diagnostics.Where(d => policy != "Ignore" || d.Id != "CS8604")).IsEmpty();
        await Assert.That(Regex.Replace(generated, "\\s+", " ")).Contains(expected);
    }

    [Test]
    public async Task Update_method_calls_the_member()
    {
        var (generated, diagnostics) = await CompanionCompilationTests.Generate(Models + """
            public class Child { public int Value { get; set; } [NotInlined] public static Child From(Order o) => new() { Value = o.Price }; }
            public class Target { public Child? Child { get; set; } public int Value { get; set; } }
            public static partial class M { [Updatable] public static Target Map(Order o) => new() { Child = Child.From(o), Value = o.LoudMember }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("dest.Child = global::Child.From(o);");
        await Assert.That(generated).Contains("dest.Value = global::Extensions.get_LoudMember(o);");
    }

    [Test]
    public async Task Mapping_keeps_its_own_expression_and_stays_a_call_in_other_mappings()
    {
        var (generated, diagnostics) = await CompanionCompilationTests.Generate(Models + """
            [Projectable]
            public static partial class M
            {
                [NotInlined(SuppressFullLoadWarning = true)] public static OrderDto Map(Order o) => new() { Value = o.Price };
                public static OrderDto? MapParent(Order o) => o.Parent == null ? null : Map(o.Parent);
                [NotInlined(SuppressFullLoadWarning = true)] public static int Depth(Order o) => o.Parent == null ? 0 : Depth(o.Parent) + 1;
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Value = o.Price");
        await Assert.That(generated).Contains("o.Parent == null ? null : global::M.Map(o.Parent)");
        await Assert.That(generated).Contains("o.Parent == null ? 0 : global::M.Depth(o.Parent) + 1");
    }

    [Test]
    [Arguments("Helpers.Quiet(o)", "'Helpers.Quiet'")]
    [Arguments("o.QuietReduced()", "'Extensions.QuietReduced'")]
    [Arguments("o.QuietCall(2)", "'Extensions.QuietCall'")]
    [Arguments("o.QuietMember", "'Extensions.QuietMember'")]
    public async Task Adaptation_reports_a_member_that_does_not_accept_the_adapted_type(string value, string name)
    {
        var (generated, diagnostics) = await CompanionCompilationTests.Generate(Models + """
            public class Other { public int Price { get; set; } }
            public static partial class M { [Adapt(typeof(Other), typeof(OrderDto), Name = "MapOther")] public static OrderDto Map(Order o) => new() { Value =
            """ + " " + value + " }; }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0015"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("the helper " + name + " is not inlined and does not accept 'Other'");
        await Assert.That(generated).DoesNotContain("MapOther");
    }

    [Test]
    public async Task Attribute_of_a_compiled_project_suppresses_the_warning()
    {
        var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp14);
        var references = await ReferenceAssemblies.Net.Net90.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);
        CSharpCompilation Create(string name, string source, params MetadataReference[] projects) => CSharpCompilation.Create(name,
            [CSharpSyntaxTree.ParseText("using AlephMapper;\n" + source, parseOptions)], references.AddRange(projects), new(OutputKind.DynamicallyLinkedLibrary));
        static CSharpGeneratorDriver Driver(CSharpParseOptions options) => CSharpGeneratorDriver.Create([new AlephSourceGenerator().AsSourceGenerator()], parseOptions: options);

        Driver(parseOptions).RunGeneratorsAndUpdateCompilation(Create("Library", """
            public class Order { public int Id { get; set; } public int Price { get; set; } }
            public static class Helpers
            {
                [NotInlined(SuppressFullLoadWarning = true)] public static int Quiet(Order o) => o.Price;
                [NotInlined] public static int Loud(Order o) => o.Price;
            }
            """), out var library, out _);
        using var stream = new MemoryStream();
        await Assert.That(library.Emit(stream).Success).IsTrue();
        var mapper = Create("Mapper", """
            public static partial class M
            {
                [Projectable] public static int Quiet(Order o) => Helpers.Quiet(o);
                [Projectable] public static int Loud(Order o) => Helpers.Loud(o);
            }
            """, MetadataReference.CreateFromImage(stream.ToArray()));
        var diagnostics = Driver(parseOptions).RunGenerators(mapper).GetRunResult().Diagnostics;

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0028"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'Helpers.Loud'");
    }
}
