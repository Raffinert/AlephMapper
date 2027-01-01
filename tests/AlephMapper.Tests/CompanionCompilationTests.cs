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
    [Arguments("[Projectable] public static ProductDto Map(Product p) { var dto = new ProductDto { Id = p.Id }; dto.Url = p.Cover?.Url; return dto; }", "single expression")]
    [Arguments("[Updatable] public static ProductDto? Map(Product? p) { if (p == null) p = new Product(); return new ProductDto { Id = p.Id }; }", "single expression")]
    [Arguments("[Adapt(typeof(Image), typeof(ProductDto), Name = \"MapImage\")] public static ProductDto Map(Product p) { var id = p.Id; id++; return new ProductDto { Id = id }; }", "single expression")]
    [Arguments("[Projectable] public static ProductDto Map(Product p) { throw new NotSupportedException(p.ToString()); }", "single expression")]
    [Arguments("[Projectable, Updatable] public static ProductDto Map(Product p) { var id = Guid.NewGuid().GetHashCode(); return new ProductDto { Id = id, Url = id.ToString() }; }", "'id' is used more than once")]
    [Arguments("[Projectable, Updatable] public static async System.Threading.Tasks.Task<ProductDto> Map(Product p) => new ProductDto { Id = await System.Threading.Tasks.Task.FromResult(p.Id) };", "cannot be async")]
    [Arguments("[Projectable] public static async System.Threading.Tasks.Task<ProductDto> Map(Product p) { return new ProductDto { Id = await System.Threading.Tasks.Task.FromResult(p.Id) }; }", "cannot be async")]
    [Arguments("[Projectable] public static ProductDto Map() => new ProductDto();", "source parameter")]
    [Arguments("[Projectable] public static partial ProductDto Map(Product p); public static partial ProductDto Map(Product p) { var id = p.Id; id = 1; return new ProductDto { Id = id }; }", "single expression")]
    public async Task Marked_method_that_is_not_a_mapping_reports_AM0025(string method, string reason)
    {
        var (generated, diagnostics) = await Generate("public static partial class M { " + method + " }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0025"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'Map'");
        await Assert.That(diagnostics.Single().GetMessage()).Contains(reason);
        await Assert.That(diagnostics.Single().Location.IsInSource).IsTrue();
        await Assert.That(generated).DoesNotContain("Expression<global::System.Func");
        await Assert.That(generated).DoesNotContain(" dest)");
    }

    [Test]
    public async Task Method_with_several_statements_does_not_affect_other_mappings()
    {
        var (generated, diagnostics) = await Generate("""
            public static partial class M
            {
                [Projectable] public static ProductDto Map(Product p) => new() { Id = p.Id };
                [Projectable] public static ProductDto MapBlock(Product p) { var id = p.Id; id++; return new ProductDto { Id = id }; }
                [Projectable] public static partial ProductDto MapPartial(Product p);
                public static partial ProductDto MapPartial(Product p) => new() { Id = p.Id };
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0025"]);
        await Assert.That(generated).Contains("MapExpression()");
        await Assert.That(generated).Contains("MapPartialExpression()");
    }

    [Test]
    [Arguments("public static ProductDto Map(Product p) { var dto = new ProductDto { Id = p.Id }; return dto; }", "p => new global::ProductDto")]
    [Arguments("public static ProductDto? Map(Product? p) { if (p == null) return null; return new ProductDto { Id = p.Id }; }", "p => p == null")]
    [Arguments("public static ProductDto Map(Product p) { ArgumentException? error = null; if (p == null) { throw error ?? new ArgumentNullException(nameof(p)); } return new() { Id = p.Id }; }", "ExpressionThrow.Throw<global::ProductDto>(p == null, ")]
    [Arguments("public static ProductDto Map(Product p) { var cover = p.Cover; if (cover is null) return new ProductDto(); else { const int zero = 0; var (id, url) = (zero, cover.Url); return new ProductDto(); } }", null)]
    [Arguments("public static ProductDto Map(Product p) { string? url = p.Cover?.Url; int? id = p.Id; return new ProductDto { Year = id, Url = url ?? p.Id.ToString() }; }", "Year = ((int?)(p.Id))")]
    [Arguments("public static ProductDto Map(Product p) { if (p.Cover is not { } cover) return new ProductDto(); return new ProductDto { Url = cover.Url }; }", "Url = p.Cover.Url")]
    [Arguments("public static object Map(Product p) { if (p.Id == 1) return p.Id; if (p.Id == 2) return new ProductDto { Id = 2 }; return \"text\"; }", "? (object)(p.Id)")]
    [Arguments("public static int? Map(Product p) { if (p.Id > 1) { if (p.Id > 5) return null; return p.Id; } return p.Cover == null ? 1 : null; }", null)]
    public async Task Body_with_variables_and_early_returns_is_a_mapping(string method, string? expected)
    {
        var (generated, diagnostics) = await Generate("public static partial class M { [Projectable] " + method + " }");

        if (method.Contains("var (")) { await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0025"]); return; }
        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapExpression()");
        if (expected is not null) await Assert.That(generated.Replace("(object?)", "(object)")).Contains(expected);
    }

    [Test]
    public async Task Adapted_and_updated_mappings_can_have_several_statements()
    {
        var (generated, diagnostics) = await Generate("""
            public class Row { public int Id { get; set; } public Image? Cover { get; set; } }
            public class RowDto { public int Id { get; set; } public string? Url { get; set; } }
            public static partial class M
            {
                [Updatable, Adapt(typeof(Row), typeof(RowDto), Name = "MapRow", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                public static ProductDto? Map(Product? p)
                {
                    if (p == null) return null;
                    var cover = p.Cover;
                    var dto = new ProductDto { Id = p.Id, Url = cover == null ? "none" : cover.Url };
                    return dto;
                }
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("dest.Url = p.Cover == null ? \"none\" : p.Cover.Url;");
        await Assert.That(generated).Contains("new global::RowDto");
    }

    [Test]
    public async Task Problem_in_a_helper_with_several_statements_keeps_the_call()
    {
        var (generated, diagnostics) = await Generate("""
            public static class H { public static string Code(int id) { var code = Guid.NewGuid(); return code.ToString() + code + id; } public static int Next(int id) { var next = id + 1; return next; } }
            public static partial class M { [Projectable] public static ProductDto Map(Product p) => new() { Id = H.Next(p.Id) * 2, Url = H.Code(p.Id) }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Id = (p.Id + 1) * 2");
        await Assert.That(generated).Contains("Url = global::H.Code(p.Id)");
    }

    private const string Invoice = """
        public class Money { public decimal Amount { get; set; } public string Currency { get; set; } = ""; }
        public class Line { public decimal Price { get; set; } public int Quantity { get; set; } public decimal Total => Price * Quantity; }
        public class Invoice
        {
            private readonly List<Line> _lines = [];
            public int Id { get; set; }
            public Money Subtotal { get; set; } = new();
            public Money? Discount { get; set; }
            public List<Line> Lines { get; set; } = [];
            public Invoice? Parent { get; set; }
            public string Currency => Subtotal.Currency;
            public decimal Net => this.Subtotal.Amount - (Discount?.Amount ?? 0);
            public decimal Sum { get { return Lines.Sum(line => line.Total); } }
            public string Title { get { if (Id == 0) return "new"; var text = Id.ToString(); return text + Currency; } }
            public string Label => Texts.Describe(this);
            public bool HasLines => Lines is { Count: > 0 };
            public IReadOnlyList<Line> Stored => _lines;
            public string Mapped { get => Subtotal.Currency; set { } }
            public virtual string Virtual => Subtotal.Currency;
            public string Path => Parent == null ? "" : Parent.Path + "/";
            public string Loop { get { var text = ""; foreach (var line in Lines) text += line.Price; return text; } }
            public string Hash => GetHashCode().ToString();
            private decimal Hidden { get; set; }
            public decimal Shown => Hidden;
        }
        public static class Texts { public static string Describe(Invoice i) => i.Id + i.Currency; }
        public class InvoiceDto { public string? Text { get; set; } public decimal Value { get; set; } public bool Flag { get; set; } }

        """;

    [Test]
    [Arguments("Text = i.Currency", "Text = i.Subtotal.Currency")]
    [Arguments("Value = i.Net", "Value = i.Subtotal.Amount - ((i.Discount != null")]
    [Arguments("Value = i.Sum * 2", "Value = i.Lines.Sum(line => line.Price * line.Quantity) * 2")]
    [Arguments("Value = i.Lines.Where(line => line.Total > 1).Sum(line => line.Total)", ".Where(line => (line.Price * line.Quantity) > 1)")]
    [Arguments("Text = i.Label", "Text = i.Id + i.Subtotal.Currency")]
    [Arguments("Text = i.Parent == null ? null : i.Parent.Currency", ": i.Parent.Subtotal.Currency")]
    [Arguments("Text = i.Parent?.Currency", "i.Parent.Subtotal.Currency")]
    [Arguments("Flag = !i.HasLines", "i.Lines.@Count > 0")]
    [Arguments("Text = i.Title", "Subtotal.Currency")]
    [Arguments("Value = i.Stored.Count", "i.Stored.Count")]
    [Arguments("Text = i.Mapped", "Text = i.Mapped")]
    [Arguments("Text = nameof(i.Currency)", "Text = \"Currency\"")]
    public async Task Calculated_property_is_inlined(string assignment, string expected)
    {
        var (generated, diagnostics) = await Generate(Invoice +
            "public static partial class M { [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite), Updatable] public static InvoiceDto Map(Invoice i) => new() { " + assignment + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(expected);
    }

    [Test]
    [Arguments("Text = i.Virtual", "Invoice.Virtual")]
    [Arguments("Text = i.Path", "Invoice.Path")]
    [Arguments("Text = i.Loop", "Invoice.Loop")]
    [Arguments("Text = i.Hash", "Invoice.Hash")]
    [Arguments("Value = i.Shown", "Invoice.Shown")]
    public async Task Calculated_property_that_cannot_be_inlined_reports_AM0029(string assignment, string property)
    {
        var (generated, diagnostics) = await Generate(Invoice +
            "public static partial class M { [Projectable] public static InvoiceDto Map(Invoice i) => new() { " + assignment + " }; }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0029"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'" + property + "'");
        await Assert.That(generated).Contains(assignment);
    }

    private const string Catalog = """
        public class Photo { public int Id { get; set; } public string? Url { get; set; } public bool IsThumbnail { get; set; } }
        public class Price { public decimal Amount { get; set; } public string Currency { get; set; } = ""; }
        public class Entity { protected readonly List<string> _notes = []; public IReadOnlyList<string> Notes => _notes; }
        public class CatalogItem(string code, string origin) : Entity
        {
            private readonly List<Photo> _photos = [];
            private readonly List<Photo> _shared = [];
            private readonly List<Photo> _twice = [];
            private readonly List<Photo> _wrapped = [];
            private readonly List<Photo> _drafts = [];
            private readonly List<string> _labels = [];
            private readonly Lazy<decimal> _weight = new(() => 1);
            private string? _name;
            private string? _alias;
            private string? _cache;
            private string? _summary;
            private string? _loaded;
            private string? _key;
            private decimal? _total;
            private int _state;
            private Price _cost = new();
            public int Id { get; set; }
            public CatalogItem? Parent { get; set; }
            public List<CatalogItem> Parts { get; set; } = [];

            public IReadOnlyList<Photo> Photos => _photos;
            public IReadOnlyCollection<Photo> Shared { get { return this._shared; } }
            public IReadOnlyList<Photo> Twice => _twice;
            public IEnumerable<Photo> TwiceAgain => _twice;
            public IReadOnlyCollection<Photo> Wrapped => _wrapped.AsReadOnly();
            internal IReadOnlyList<Photo> Drafts { get => _drafts; }
            private IReadOnlyList<Photo> OtherDrafts => _drafts;
            public string? Title => _alias;
            public string Cache { get => _cache!; }

            public string? ThumbnailUrl => _photos.FirstOrDefault(photo => photo.IsThumbnail)?.Url;
            public int PhotoCount { get { return this._photos.Count; } }
            public string? FirstUrl { get { if (_photos.Count == 0) return null; var first = _photos[0]; return first.Url; } }
            public bool HasShared => _shared.Any(photo => _photos.Contains(photo));
            public int WrappedCount => _wrapped.Count();
            public int DraftCount => _drafts.Count;
            public int NoteCount => _notes.Count;
            public string Upper => (_alias ?? "").ToUpper();
            public int PartPhotos => Parts.Sum(part => part._photos.Count) + Parent!._photos.Count;
            public int PhotosAndParts => PhotoCount + Parts.Count;
            public string FieldName => nameof(_photos) + Id;

            public int TwiceCount => _twice.Count;
            public int BothCount => _twice.Count + _photos.Count;
            public bool HasPhotos => _photos is { Count: > 0 };
            public int SharedSize => Photograph.Size(_shared);
            public int PhotoSize => Photograph.Size(_photos.Where(photo => photo.IsThumbnail));
            public bool StartsWithPhoto => _shared is [_, ..];
            public int AliasLength => _alias == null ? 0 : _alias.Length;
            public Photo? Last => ((IEnumerable<Photo>)_photos).LastOrDefault();
            public Photo? Found => _photos.Find(photo => photo.IsThumbnail);
            public int LabelCount => _labels.Count;
            public bool IsActive => _state == 1;
            public string Cached => _cache ??= Id.ToString();
            public int? ParentPhotos => Parent?._photos.Count;

            public string Name => _name ?? "";
            public IReadOnlyCollection<string> Labels => _labels.Where(label => label != "").ToList();
            public string Key => _key ??= Guid.NewGuid().ToString();
            public string? Loaded => Load(this, ref _loaded);
            public decimal Total => _total ??= Parts.Sum(part => part.Id);
            public string Summary { get { if (_summary == null) _summary = Compute(); return _summary; } }
            public decimal Weight => _weight.Value;
            public decimal Cost => _cost.Amount;

            public string Slot { get => field ?? ""; }
            public string LazySlot => field ??= Id.ToString();
            public string? Plain { get; } = "";

            public string Code => code;
            public string UpperCode => code.ToUpper();
            public string UpperOrigin => origin.ToUpper();

            private string Compute() => "";
            private static string? Load(object item, ref string? value) => value;
        }
        public static class Photograph
        {
            public static int Size(List<Photo> photos) => photos.Count;
            public static int Size(IEnumerable<Photo> photos) => photos.Count() + 1;
        }
        public class ItemDto { public object? Value { get; set; } }

        """;

    private static Task<(string Generated, Diagnostic[] Diagnostics)> GenerateItem(string property) => Generate(Catalog +
        "public static partial class M { [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite)] public static ItemDto Map(CatalogItem i) => new() { Value = i." + property + " }; }");

    [Test]
    [Arguments("ThumbnailUrl", "i.Photos.FirstOrDefault(photo => photo.IsThumbnail)")]
    [Arguments("PhotoCount", "Value = i.Photos.Count")]
    [Arguments("FirstUrl", "i.Photos[0].Url")]
    [Arguments("HasShared", "i.Shared.Any(photo => i.Photos.Contains(photo))")]
    [Arguments("WrappedCount", "i.Wrapped.Count()")]
    [Arguments("DraftCount", "i.Drafts.Count")]
    [Arguments("NoteCount", "i.Notes.Count")]
    [Arguments("Upper", "(i.Title ?? \"\").ToUpper()")]
    [Arguments("PartPhotos", "i.Parts.Sum(part => part.Photos.Count) + i.Parent!.Photos.Count")]
    [Arguments("PhotosAndParts", "i.Photos.Count + i.Parts.Count")]
    [Arguments("FieldName", "\"_photos\" + i.Id")]
    [Arguments("HasPhotos", "i.Photos.@Count > 0")]
    [Arguments("PhotoSize", "Count() + 1")]
    [Arguments("AliasLength", "i.Title == null ? 0 : i.Title.Length")]
    [Arguments("Last", "((global::System.Collections.Generic.IEnumerable<global::Photo>)i.Photos).LastOrDefault()")]
    [Arguments("UpperCode", "i.Code.ToUpper()")]
    public async Task Calculated_property_reads_the_property_that_returns_its_field(string property, string expected)
    {
        var (generated, diagnostics) = await GenerateItem(property);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains(expected);
        await Assert.That(generated).DoesNotContain("i." + property + " ");
    }

    [Test]
    [Arguments("TwiceCount")] // Two properties return the field.
    [Arguments("Found")] // The type of the property has no such method.
    [Arguments("SharedSize")] // Another overload accepts the property.
    [Arguments("StartsWithPhoto")]
    [Arguments("BothCount")]
    [Arguments("LabelCount")] // No property returns the field.
    [Arguments("IsActive")]
    [Arguments("ParentPhotos")]
    [Arguments("Cached")] // The field belongs to another property.
    [Arguments("Total")] // The field is a cache of a value that is calculated from other members.
    [Arguments("Summary")]
    [Arguments("LazySlot")]
    [Arguments("Weight")] // The field has the name of the property, but it cannot store its value.
    [Arguments("Cost")]
    [Arguments("UpperOrigin")]
    public async Task Calculated_property_whose_field_has_no_property_reports_AM0029(string property)
    {
        var (generated, diagnostics) = await GenerateItem(property);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0029"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'CatalogItem." + property + "'");
        await Assert.That(generated).Contains("Value = i." + property);
    }

    [Test]
    [Arguments("Photos")] // The whole body is a field.
    [Arguments("Shared")]
    [Arguments("Wrapped")]
    [Arguments("Title")]
    [Arguments("Cache")]
    [Arguments("Code")]
    [Arguments("Name")] // The field has the name of the property.
    [Arguments("Labels")]
    [Arguments("Key")]
    [Arguments("Loaded")]
    [Arguments("Slot")]
    [Arguments("Plain")]
    public async Task Stored_property_is_not_changed(string property)
    {
        var (generated, diagnostics) = await GenerateItem(property);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Value = i." + property);
    }

    [Test]
    [Arguments("public class Node { private readonly List<int> _items = []; public virtual List<int> Items => _items; public int Size => _items.Count; }")]
    [Arguments("public class Node : Root { public override List<int> Items => _items; public int Size => _items.Count; }")]
    // The name of the property means another member.
    [Arguments("public class Node : Store { public new List<int> Items { get; set; } = []; public int Size => _items.Count; }")]
    [Arguments("public class Node : Store { private new int Items() => 1; public int Size => this._items.Count; }")]
    [Arguments("public class Node : Store { public List<Leaf> Leaves { get; set; } = []; public int Size => Leaves.Sum(leaf => leaf._items.Count); } public class Leaf : Node { public new List<int> Items { get; set; } = []; }")]
    // The property returns a new object each time, and fails when the field is null.
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => ReferenceEquals(_items, _items) ? 1 : 0; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => _items == null ? 0 : 1; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => (_items?.Count) ?? 0; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => _items.Equals(null) ? 1 : 0; }")]
    [Arguments("public static class Views { public static IReadOnlyList<int> AsReadOnly(this HashSet<int> items) => []; } public class Node { private readonly HashSet<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => _items.Count; }")]
    public async Task Field_is_not_replaced_with_a_property_that_can_return_another_value(string source)
    {
        var (generated, diagnostics) = await GenerateNode(source);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0029"]);
        await Assert.That(generated).Contains("n.Size");
    }

    [Test]
    [Arguments("public class Node : Root { public sealed override List<int> Items => _items; public int Size => _items.Count; }")]
    [Arguments("public sealed class Node : Root { public override List<int> Items => _items; public int Size => _items.Count; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public virtual List<int> All => _items; public List<int> Items => _items; public int Size => _items.Count; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => _items.Count; }")]
    [Arguments("public class Node { private readonly List<int> _items = []; public int Id { get; set; } public IReadOnlyList<int> Items => _items.AsReadOnly(); public int Size => Items.Count(item => _items.Contains(item)) + _items[0] + this._items.Count; }")]
    public async Task Field_is_replaced_with_a_property_that_returns_its_value(string source)
    {
        var (generated, diagnostics) = await GenerateNode(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("n.Items.Count");
    }

    private static Task<(string Generated, Diagnostic[] Diagnostics)> GenerateNode(string source) => Generate(source + """
        public abstract class Root { protected readonly List<int> _items = []; public int Id { get; set; } public abstract List<int> Items { get; } }
        public class Store { protected internal readonly List<int> _items = []; public int Id { get; set; } public List<int> Items => _items; }
        public static partial class M { [Projectable] public static int Map(Node n) => n.Size; }
        """);

    [Test]
    public async Task Field_is_not_replaced_with_a_member_that_hides_its_property()
    {
        var (generated, diagnostics) = await Generate(Catalog + """
            public class SpecialItem() : CatalogItem("", "") { public new string Photos { get; set; } = ""; }
            public static partial class M { [Projectable] public static ItemDto Map(SpecialItem i) => new() { Value = i.PhotoCount }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("((global::CatalogItem)(i)).Photos.Count");
    }

    [Test]
    public async Task Calculated_property_of_an_adapted_type_is_not_replaced()
    {
        var (generated, diagnostics) = await Generate(Invoice + """
            public class InvoiceView { public string Currency { get; set; } = ""; }
            public class ViewDto { public string? Text { get; set; } }
            public static partial class M { [Adapt(typeof(InvoiceView), typeof(ViewDto), Name = "MapView")] public static InvoiceDto Map(Invoice i) => new() { Text = i.Currency }; }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Text = i.Currency");
    }

    [Test]
    public async Task Lambda_parameters_of_inlined_code_do_not_hide_each_other()
    {
        var (_, diagnostics) = await Generate(Invoice + """
            public static class H
            {
                public static bool Any(Invoice x) => x.Lines.Any(line => line.Price > 0);
                public static bool Block(Invoice x) { var prices = x.Lines.Where(line => line.Price > 0).Select(line => line.Price).ToList(); return x.Lines.Any(line => prices.Contains(line.Price)); }
            }
            public static partial class M
            {
                [Projectable, Updatable]
                public static InvoiceDto Map(Invoice i) => new() { Flag = i.Lines.Any(line => H.Any(i) && line.Price > 0) && H.Block(i), Value = i.Lines.Sum(line => i.Sum + line.Total) };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    [Arguments("[Updatable(Ignore = new[] { nameof(ProductDto.Id) })] public static ProductDto Map(Product p) => new() { Id = p.Id, Url = \"x\" };")]
    [Arguments("[Updatable(Ignore = [\"Id\"])] public static ProductDto Map(Product p) => p.Id == 0 ? new ProductDto { Id = 1, Url = \"x\" } : new ProductDto { Id = p.Id };")]
    [Arguments("[Updatable(Ignore = [\"Id\"])] public static Fixed Map(Product p) => new() { Id = p.Id, Url = \"x\" };")]
    public async Task Ignored_member_is_set_only_in_a_new_object(string method)
    {
        var (generated, diagnostics) = await Generate(
            "public class Fixed { public required int Id { get; init; } public string? Url { get; set; } } public static partial class M { " + method + " }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Id = p.Id");
        await Assert.That(generated).DoesNotContain("dest.Id");
        await Assert.That(generated).Contains("dest.Url = \"x\";");
    }

    [Test]
    public async Task Ignored_members_of_a_class_apply_to_nested_and_adapted_updates_by_their_root_name()
    {
        var (generated, diagnostics) = await Generate("""
            public class Node { public int Id { get; set; } public Node? Child { get; set; } }
            public class NodeView { public int Id { get; set; } public Node? Child { get; set; } }
            public class NodeDto { public int Id { get; set; } public Node? Child { get; set; } }
            [Updatable(Ignore = new[] { "Id", "Other" })]
            public static partial class M
            {
                [Adapt(typeof(NodeView), typeof(NodeDto), Name = "MapView", Generate = AdaptGeneration.Update)]
                public static Node Map(Node n) => new() { Id = n.Id, Child = new Node { Id = n.Id + 1 } };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).DoesNotContain("dest.Id");
        await Assert.That(generated).Contains("dest.Child.Id = n.Id + 1;");
        await Assert.That(generated).Contains("MapView(global::NodeView n, global::NodeDto dest)");
    }

    [Test]
    public async Task Ignored_member_that_the_mapping_does_not_set_reports_AM0023()
    {
        var (_, diagnostics) = await Generate(
            "public static partial class M { [Updatable(Ignore = new[] { \"Name\" })] public static ProductDto Map(Product p) => new() { Id = p.Id }; }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0023"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'Name'");
    }

    [Test]
    public async Task Ignored_member_can_be_set_by_a_helper()
    {
        var (generated, diagnostics) = await Generate("""
            public static class Helpers { public static ProductDto Build(Product p) => new() { Id = p.Id, Url = "x" }; }
            public static partial class M { [Updatable(Ignore = new[] { "Id" })] public static ProductDto Map(Product p) => Helpers.Build(p); }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("dest.Url = \"x\";");
        await Assert.That(generated).DoesNotContain("dest.Id");
    }

    [Test]
    public async Task Ignored_member_of_a_nested_object_reports_AM0023()
    {
        var (_, diagnostics) = await Generate("""
            public class Node { public int Id { get; set; } public Node? Child { get; set; } }
            public static partial class M { [Updatable(Ignore = new[] { "Id" })] public static Node Map(Node n) => new() { Child = new Node { Id = n.Id } }; }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0023"]);
    }

    [Test]
    public async Task Null_check_before_a_calculated_property_stays_in_a_predicate()
    {
        var (generated, diagnostics) = await Generate(Invoice +
            "public static partial class M { [Projectable] public static bool Map(Invoice i) => i.Parent?.Currency == \"EUR\"; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("i.Parent != null");
    }

    [Test]
    [Arguments("s?.Names.GetValueOrDefault(s.Id)?.Length ?? 0")]
    [Arguments("s?.Next?.Names.GetValueOrDefault(s.Id)?.Length ?? 0")]
    [Arguments("s?.Items[0].Names.GetValueOrDefault(1)!.Length ?? 0")]
    [Arguments("s?[1].Names.GetValueOrDefault(1)!.Length ?? 0")]
    [Arguments("s?.Point?.Move(1) ?? 0")]
    [Arguments("s?.Next?.Add(right: s.Id, left: 2) ?? 0")]
    public async Task Omitted_argument_after_null_conditional_access_does_not_crash(string body)
    {
        await Generate($$"""
            public struct Point { public int X { get; set; } public int Move(int by, int times = 1) => X + by * times; }
            public class Node
            {
                public int Id { get; set; }
                public Point? Point { get; set; }
                public Node? Next { get; set; }
                public Node[] Items { get; set; } = [];
                public Node this[int index] => Items[index];
                public System.Collections.Generic.Dictionary<int, string> Names { get; set; } = [];
                public int Add(int left, int right, int more = 0) => left - right + more;
            }
            public static partial class M
            {
                [Projectable(NullConditionalRewrite = NullConditionalRewrite.Ignore)] public static int Map(Node? s) => {{body}};
                [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite)] public static int Checked(Node? s) => {{body}};
            }
            """, LanguageVersion.CSharp12);
    }

    // Each step uses the previous one twice, so the code of 40 steps would never end.
    [Test]
    [Timeout(60_000)]
    [Arguments("variables", "AM0025")]
    [Arguments("properties", "AM0029")]
    [Arguments("helpers", null)]
    public async Task Code_that_doubles_at_each_step_is_limited(string kind, string? id, CancellationToken cancellationToken)
    {
        string Steps(Func<int, string> step) => string.Join("\n", Enumerable.Range(1, 40).Select(step));
        var (properties, helpers, body) = kind switch
        {
            "variables" => ("", "", "{ var v0 = s.Id; " + Steps(i => $"var v{i} = v{i - 1} + v{i - 1};") + " return v40; }"),
            "properties" => ("public int P0 => Id; " + Steps(i => $"public int P{i} => P{i - 1} + P{i - 1};"), "", "=> s.P40;"),
            _ => ("", "public static int H0(int x) => x; " + Steps(i => $"public static int H{i}(int x) => H{i - 1}(x) + H{i - 1}(x);"), "=> Helpers.H40(s.Id);")
        };

        var (generated, diagnostics) = await Generate($$"""
            public class Item { public int Id { get; set; } public int Other { get; set; } {{properties}} }
            public static class Helpers { {{helpers}} }
            public static partial class M
            {
                [Projectable]
                public static int Map(Item s) {{body}}
            }
            """);

        await Assert.That(diagnostics.Select(diagnostic => diagnostic.Id).Distinct()).IsEquivalentTo(id is null ? [] : new[] { id });
        await Assert.That(generated.Length).IsLessThan(100_000);
    }

    [Test]
    [Timeout(60_000)]
    public async Task Nested_calls_that_are_not_inlined_are_visited_once(CancellationToken cancellationToken)
    {
        var nested = string.Concat(Enumerable.Repeat("Counter.Next(", 40)) + "s.Id" + new string(')', 40);
        var (generated, diagnostics) = await Generate($$"""
            public class Item { public int Id { get; set; } public virtual Item Self => this; }
            public class Counter { private static int step = 1; public static int Next(int value) => value + step; }
            public static partial class M
            {
                [Projectable]
                public static int Map(Item s) => {{nested}};
                [Projectable]
                public static int Path(Item s) => s{{string.Concat(Enumerable.Repeat(".Self", 40))}}.Id;
            }
            """);

        await Assert.That(diagnostics.Select(diagnostic => diagnostic.Id).Distinct()).IsEquivalentTo(["AM0029"]);
        await Assert.That(generated).Contains(string.Concat(Enumerable.Repeat("global::Counter.Next(", 3)));
    }

    [Test]
    public async Task Adapted_mapping_can_throw()
    {
        var (generated, diagnostics) = await Generate("""
            public class Row { public int Id { get; set; } public string? Name { get; set; } }
            public class NamedRow { public int Id { get; set; } public string? Name { get; set; } }
            public class RowDto { public string? Url { get; set; } }
            public static partial class M
            {
                [Adapt(typeof(NamedRow), typeof(RowDto), Name = "MapRow", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                public static ProductDto Map(Row r)
                {
                    if (r.Id < 0) throw new ArgumentException();
                    return new ProductDto { Url = r.Name ?? throw new Exception() };
                }
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("ExpressionThrow.Throw<global::RowDto>(r.Id < 0, new global::System.ArgumentException())");
    }

    [Test]
    public async Task Recursive_mapping_with_several_statements_reports_AM0002()
    {
        var (_, diagnostics) = await Generate(
            "public static partial class M { [Projectable] public static Image? Map(Image? i) { if (i == null) return null; return new Image { Url = i.Url, Origin = Map(i.Origin) }; } }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0002"]);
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

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0028"]);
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
    [Arguments("private static readonly string Prefix = \"a\"; public static string Describe(Owner o) => Prefix + o.Id;")]
    [Arguments("private static string Format(int id) { var text = id.ToString(); System.GC.KeepAlive(text); return text; } public static string Describe(Owner o) => Format(o.Id);")]
    [Arguments("private class Box { public string Text { get; set; } = \"\"; } public static string Describe(Owner o) => new Box { Text = \"a\" }.Text;")]
    public async Task Helper_that_uses_an_inaccessible_member_stays_a_call(string members)
    {
        var (generated, diagnostics) = await Generate(OwnerModels +
            "public static class Helpers { " + members + " }\n" +
            "public static partial class M { [Projectable, Updatable] public static OwnerDto Map(Owner o) => new() { Text = Helpers.Describe(o) }; }");

        // Only the expression hides from EF Core which members the helper reads.
        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0028"]);
        await Assert.That(diagnostics[0].GetMessage()).Contains("calls 'Helpers.Describe' with a whole 'Owner'");
        await Assert.That(generated).Contains("            Text = global::Helpers.Describe(o)");
        await Assert.That(generated).Contains("dest.Text = global::Helpers.Describe(o);");
    }

    [Test]
    public async Task Helper_that_uses_a_private_setter_stays_a_call()
    {
        var (generated, diagnostics) = await Generate("""
            public partial class Closed
            {
                public int Id { get; private set; }
                [Projectable]
                public static Closed From(Product p) => new() { Id = p.Id };
            }
            public class ClosedOwner { public Closed? Value { get; set; } }
            public static partial class M { [Projectable] public static ClosedOwner Map(Product p) => new() { Value = Closed.From(p) }; }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0028"]);
        await Assert.That(generated).Contains("Value = global::Closed.From(p)");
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
            public static string Format(int id, string? prefix = null, bool upper = true) { var text = prefix + id; System.GC.KeepAlive(text); return upper ? text.ToUpperInvariant() : text; }
            public static string Join(params string[] parts) { var text = string.Concat(parts); System.GC.KeepAlive(text); return text; }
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
                public static string Format(object? v) { var text = "object"; System.GC.KeepAlive(text); return text; }
                public static string Format(int v) { var text = "int"; System.GC.KeepAlive(text); return text; }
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
            public static class Calls { public static Box<T> Make<T>(T v, List<T>? more = null, T? last = default) { var box = new Box<T> { Value = v }; System.GC.KeepAlive(box); return box; } }
            public static class H { public static Box<T> Get<T>(T v) => Calls.Make(v); }
            public static partial class M { [Projectable] public static Target Map(Source s) => new() { Numbers = H.Get(s.Id), Notes = H.Get(s.Note), Any = Calls.Make<int?>(s.Rank) }; }
            """, LanguageVersion.CSharp12);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<int>?), default(int))");
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<string?>?), default(string?))");
        await Assert.That(generated).Contains("default(global::System.Collections.Generic.List<int?>?), default(int?))");
    }

    /// <summary>Returns the warnings and errors of the generator and those of the compiler in the generated code.</summary>
    private const string SyntaxModels = """
        public record Size(int Width);
        public class Source
        {
            public int Id { get; set; } public string Name { get; set; } = ""; public int[] Ids { get; set; } = []; public List<int> List { get; set; } = [];
            public Size Size { get; set; } = new(1); public object Any { get; set; } = 1; public (int A, int B) Pair { get; set; } public Index Last { get; set; } = ^1;
        }
        public class Target
        {
            public int Id { get; set; } public bool Flag { get; set; } public string? Text { get; set; } public object? Any { get; set; } public Size? Size { get; set; }
            public List<int>? List { get; set; } public Dictionary<string, int>? Map { get; set; } public int[,]? Matrix { get; set; } public Bag? Bag { get; set; }
            public (int, string) Pair { get; set; } public (long, long) Wide { get; set; } public System.Collections.Immutable.ImmutableArray<int> Immutable { get; set; }
        }
        public class Bag : System.Collections.IEnumerable { public System.Collections.IEnumerator GetEnumerator() => throw new Exception(); }
        public static class BagExtensions
        {
            private static int _field;
            public static void Add(this Bag bag, int item) { }
            public static ref int Reference(int id) { return ref _field; }
        }

        """;

    [Test]
    [Arguments("Text = s.Name[..1]", "an index or a range")]
    [Arguments("Id = s.Ids[^1]", "an index or a range")]
    [Arguments("Id = s.List[s.Last]", "an index or a range")]
    [Arguments("Size = s.Size with { Width = 2 }", "a 'with' expression")]
    [Arguments("Id = int.TryParse(s.Name, out var n) ? n : 0", "an 'out' variable")]
    [Arguments("Id = int.TryParse(s.Name, out int n) ? n : 0", "an 'out' variable")]
    [Arguments("Flag = int.TryParse(s.Name, out _)", "an 'out' variable")]
    [Arguments("Map = new() { [\"a\"] = s.Id }", "{ key, value }")]
    [Arguments("Map = new Dictionary<string, int> { [\"a\"] = s.Id }", "{ key, value }")]
    [Arguments("Pair = (s.Id, s.Name)", "a tuple")]
    [Arguments("Flag = s.Pair == (1, 2)", "a tuple")]
    [Arguments("Wide = s.Pair", "a conversion between tuple types")]
    [Arguments("Id = s.Id = 3", "an assignment")]
    [Arguments("Id = s.Id++", "an assignment")]
    [Arguments("Text = s.Name ??= \"a\"", "an assignment")]
    [Arguments("List = s.List.Select(x => { return x; }).ToList()", "a lambda with a block body")]
    [Arguments("List = s.List.Select(x => { var y = x + 1; return y; }).ToList()", "a lambda with a block body")]
    [Arguments("List = s.List.Select(delegate(int x) { return x; }).ToList()", "an anonymous method")]
    [Arguments("List = s.List.Select([Obsolete] (x) => x).ToList()", "a lambda with attributes")]
    [Arguments("Any = s.List.Select(async x => await System.Threading.Tasks.Task.FromResult(x)).ToList()", "an async lambda")]
    [Arguments("Any = (dynamic)s.Any + 1", "a 'dynamic' operation")]
    [Arguments("Text = (string)((dynamic)s.Any).Name", "a 'dynamic' operation")]
    [Arguments("Id = s.Id >>> 1", "the '>>>' operator")]
    [Arguments("Matrix = new int[,] { { 1, 2 } }", "a multidimensional array initializer")]
    [Arguments("Matrix = new[,] { { 1, 2 } }", "a multidimensional array initializer")]
    [Arguments("Id = s.Name.AsSpan().Length", "the ref struct 'ReadOnlySpan<char>'")]
    [Arguments("Id = \"abc\"u8.Length", "the ref struct 'ReadOnlySpan<byte>'")]
    [Arguments("Immutable = [.. s.List]", "a collection expression of type 'ImmutableArray<int>'")]
    [Arguments("Text = string.Join(\",\", s.Name, s.Name)", "pass an array")]
    [Arguments("Text = string.Create(System.Globalization.CultureInfo.InvariantCulture, $\"a{s.Id}\")", "an interpolated string handler")]
    [Arguments("Bag = new() { s.Id }", "an extension 'Add' method")]
    [Arguments("Bag = new Bag { s.Id }", "an extension 'Add' method")]
    [Arguments("Id = BagExtensions.Reference(s.Id)", "'Reference', which returns by reference")]
    public async Task Syntax_that_an_expression_tree_cannot_contain_reports_AM0027(string assignment, string expected)
    {
        var (generated, diagnostics) = await Generate(SyntaxModels +
            "public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { " + assignment + " }; }");

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0027"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains(expected);
        await Assert.That(diagnostics.Single().Location.SourceTree?.FilePath).IsEqualTo("CompanionCompilation.cs");
        await Assert.That(generated).DoesNotContain("MapExpression");
        await Assert.That(generated).Contains(" Map(global::Source s, global::Target dest)");
    }

    [Test]
    [Arguments("Flag = s.Ids.Contains(1)")]
    [Arguments("Text = s.Name.AsSpan().Slice(1).ToString()")]
    [Arguments("Text = string.Join(\",\", new[] { s.Name, s.Name })")]
    [Arguments("Text = $\"{s.Name}: {s.Id}\"")]
    [Arguments("Map = new() { { \"a\", s.Id } }")]
    [Arguments("Pair = new ValueTuple<int, string>(s.Id, s.Name)")]
    [Arguments("Id = s.Pair.A")]
    [Arguments("Any = (dynamic)s.Any")]
    [Arguments("List = [.. s.List, 1]")]
    [Arguments("List = s.List.Select(static x => x).ToList()")]
    [Arguments("Matrix = new int[1, 2]")]
    [Arguments("Id = Int32.Parse(s.Name)")]
    [Arguments("Id = new Int32()")]
    public async Task Syntax_that_an_expression_tree_can_contain_is_generated(string assignment)
    {
        var (generated, diagnostics) = await Generate(SyntaxModels +
            "public static partial class M { [Projectable, Updatable] public static Target Map(Source s) => new() { " + assignment + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapExpression");
    }

    [Test]
    public async Task Unsupported_syntax_of_a_helper_is_reported_where_it_is_written()
    {
        var (generated, diagnostics) = await Generate(SyntaxModels + """
            public static class Helpers { public static string First(string text) => text[..1]; }
            public static partial class M
            {
                [Projectable] public static Target Map(Source s) => new() { Text = Helpers.First(s.Name) };
                [Projectable] public static Target Other(Source s) => new() { Id = s.Id };
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0027"]);
        var location = diagnostics.Single().Location;
        await Assert.That(location.SourceTree!.ToString().Substring(location.SourceSpan.Start, location.SourceSpan.Length)).IsEqualTo("text[..1]");
        await Assert.That(generated).Contains("OtherExpression");
    }

    [Test]
    public async Task Unsupported_syntax_removes_only_the_expression_of_an_adaptation()
    {
        var (generated, diagnostics) = await Generate(SyntaxModels + """
            public class Other { public string Name { get; set; } = ""; }
            public static partial class M
            {
                [Adapt(typeof(Other), typeof(Target), Name = "MapOther", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
                public static Target Map(Source s) => new() { Id = int.TryParse(s.Name, out var n) ? n : 0 };
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0027"]);
        await Assert.That(generated).Contains(" MapOther(global::Other s) =>");
        await Assert.That(generated).Contains(" MapOther(global::Other s, global::Target dest)");
        await Assert.That(generated).DoesNotContain("Expression<global::System.Func<");
    }

    [Test]
    [Arguments("Id = Helpers.Parse(s.Name) + Helpers.Parse(s.Name)")]
    [Arguments("Id = Helpers.Parse(s.Name), Text = Helpers.Text(s.Any) + Helpers.Text(s.Name)")]
    [Arguments("Id = int.TryParse(s.Name, out var n) ? n + Helpers.Parse(s.Name) : 0")]
    [Arguments("Id = Helpers.Twice(int.TryParse(s.Name, out var n) ? n : 0)")]
    [Arguments("Id = Helpers.Nested(s.Name) + Helpers.Nested(s.Name)")]
    [Arguments("List = s.List.Select(n => Helpers.Parse(s.Name) + n).ToList()")]
    public async Task Variables_declared_by_inlined_helpers_have_unique_names(string assignments)
    {
        var (generated, diagnostics) = await Generate(SyntaxModels + """
            public static class Helpers
            {
                public static int Parse(string text) => int.TryParse(text, out int n) ? n : 0;
                public static string Text(object value) => value is string n ? n : "";
                public static int Twice(int value) => value + value;
                public static int Nested(string text) => int.TryParse(text, out var n) ? n + Parse(text) : 0;
            }

            """ + "public static partial class M { [Updatable] public static Target Map(Source s) => new() { " + assignments + " }; }");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("global::Target dest)");
    }

    [Test]
    [Arguments("public static partial class M { [Projectable, Updatable] public static ProductDto Map(Product @event) => new() { Id = @event.Id }; }")]
    [Arguments("public static partial class M { [Projectable, Updatable] public static ProductDto @new(Product p, int @int) => new() { Id = p.Id + @int }; }")]
    [Arguments("public static partial class M { [Projectable, Updatable] public static ProductDto Map<@for>(Product p, @for other) where @for : struct => new() { Id = p.Id }; }")]
    [Arguments("public static partial class @static { [Projectable, Updatable] public static ProductDto Map(Product p) => new() { Id = p.Id }; }")]
    [Arguments("public partial class @if<@int> { public partial class @record { [Projectable, Updatable] public static ProductDto Map(Product p) => new() { Id = p.Id }; } }")]
    [Arguments("namespace @event.@class { public static partial class M { [Projectable, Updatable] public static ProductDto Map(Product p) => new() { Id = p.Id }; } }")]
    [Arguments("public static partial class M { [Projectable] public static List<int> Map(Product p) => p.Images.Select(Year).ToList(); private static int Year(Image @in) => @in.Taken.Year; }")]
    [Arguments("public static partial class M { [Adapt(typeof(Image), typeof(ProductDto), Name = \"MapImage\", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)] public static ProductDto Map(ProductDto @event, int @int) => new() { Url = @event.Url, Id = @int }; }")]
    public async Task Names_that_are_keywords_are_escaped(string source)
    {
        var (generated, diagnostics) = await Generate(source);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Expression<global::System.Func<");
    }

    [Test]
    [Arguments("file static partial class M { [Projectable, Updatable] public static ProductDto Map(Product p) => new() { Id = p.Id }; }")]
    [Arguments("file static class Outer { public static partial class M { [Projectable] public static ProductDto Map(Product p) => new() { Id = p.Id }; } }")]
    public async Task File_local_mapper_reports_AM0021(string source)
    {
        var (generated, diagnostics) = await Generate(source);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0021"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'file' type");
        await Assert.That(generated).DoesNotContain("MapExpression");
    }

    [Test]
    public async Task File_local_helper_is_inlined_but_cannot_stay_in_generated_code()
    {
        var (generated, diagnostics) = await Generate("""
            file static class Helpers
            {
                public static int Next(int id) => id + 1;
                public static int Last(int id) { var last = id - 1; System.GC.KeepAlive(last); return last; }
            }
            public static partial class M
            {
                [Projectable, Updatable] public static ProductDto Map(Product p) => new() { Id = Helpers.Next(p.Id) };
                [Projectable] public static ProductDto Other(Product p) => new() { Id = Helpers.Last(p.Id) };
            }
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0026"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("'Other'");
        await Assert.That(diagnostics.Single().GetMessage()).Contains("declared in a 'file' type");
        await Assert.That(generated).Contains("Id = p.Id + 1");
    }

    private const string HelperModels = """
        public class Token { public int Id { get; set; } public string Hash { get; set; } = ""; public bool Paused { get; set; } public Token? Parent { get; set; } public List<Token> Children { get; set; } = []; }
        public class Settings { public bool Paused { get; set; } public static Settings From(Token t) => new() { Paused = t.Paused }; }
        public record InitSettings { public bool Paused { get; init; } public static InitSettings From(Token t) => new() { Paused = t.Paused }; }
        public class Money { private Money(int value) => Value = value; public int Value { get; } public static Money From(int value) => new Money(value); }
        public class Box<T> { public T? Value { get; set; } public static Box<T> Of(T value) => new() { Value = value }; }
        public class DbFunctionAttribute : Attribute { }
        public class Helpers
        {
            private static readonly string Prefix = "a";
            public static string Block(Token t) { var text = t.Hash; System.GC.KeepAlive(text); return text; }
            public static string Private(Token t) => Prefix + t.Hash;
            public static string PrivateText(string text) => Prefix + text;
            public static string Nested(string text) => Add(text) + "x";
            private static string Add(string text) => Prefix + text;
            public static string First(string text) => text[..1];
            public static string Double(double value) => value switch { double.NaN => "none", _ => "some" };
            public static int Depth(Token t) => t.Parent == null ? 0 : Depth(t.Parent) + 1;
            public static int Marker(int id) => throw new NotSupportedException();
            [DbFunction] public static int Mapped(int id) => id;
        }
        public static class StaticHelpers { public static int Marker(int id) => throw new NotSupportedException(); [DbFunction] public static int Mapped(int id) => id; }
        public class TokenDto
        {
            public int Id { get; set; } public string? Text { get; set; } public Settings? Settings { get; set; } public InitSettings? Init { get; set; } public Money? Money { get; set; }
            public Box<int>? Box { get; set; } public List<Settings>? Children { get; set; } public List<string>? Texts { get; set; }
        }

        """;

    private static Task<(string Generated, Diagnostic[] Diagnostics)> GenerateToken(string assignment) => Generate(HelperModels +
        "public static partial class M { [Projectable, Updatable] public static TokenDto Map(Token t) => new() { " + assignment + " }; }");

    [Test]
    [Arguments("Settings = Settings.From(t)", "Paused = t.Paused")]
    [Arguments("Settings = Settings.From(t.Parent!)", "Paused = t.Parent!.Paused")]
    [Arguments("Init = InitSettings.From(t)", "Paused = t.Paused")]
    [Arguments("Box = Box<int>.Of(t.Id)", "Value = t.Id")]
    [Arguments("Children = t.Children.Select(Settings.From).ToList()", "new global::Settings")]
    public async Task Helper_of_an_ordinary_type_is_inlined_without_an_attribute(string assignment, string expected)
    {
        var (generated, diagnostics) = await GenerateToken(assignment);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapExpression");
        await Assert.That(generated).Contains(expected);
        await Assert.That(generated).DoesNotContain("Settings.From");
        await Assert.That(generated).DoesNotContain(".Of(");
    }

    [Test]
    [Arguments("Money = Money.From(t.Id)", "global::Money.From(t.Id)")]
    [Arguments("Text = Helpers.PrivateText(t.Hash)", "global::Helpers.PrivateText(t.Hash)")]
    [Arguments("Text = Helpers.Nested(t.Hash)", "global::Helpers.Nested(t.Hash)")]
    [Arguments("Text = Helpers.First(t.Hash)", "global::Helpers.First(t.Hash)")]
    [Arguments("Text = Helpers.Double(t.Id)", "global::Helpers.Double(t.Id)")]
    [Arguments("Id = Helpers.Marker(t.Id)", "global::Helpers.Marker(t.Id)")]
    [Arguments("Id = Helpers.Mapped(t.Id)", "global::Helpers.Mapped(t.Id)")]
    [Arguments("Id = StaticHelpers.Marker(t.Id)", "global::StaticHelpers.Marker(t.Id)")]
    [Arguments("Id = StaticHelpers.Mapped(t.Id)", "global::StaticHelpers.Mapped(t.Id)")]
    public async Task Helper_whose_body_cannot_be_used_stays_a_call(string assignment, string expected)
    {
        var (generated, diagnostics) = await GenerateToken(assignment);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("MapExpression");
        await Assert.That(generated).Contains(expected);
    }

    [Test]
    [Arguments("Text = Helpers.Block(t)", "'Helpers.Block' with a whole 'Token'", "Helpers.Block(t)")]
    [Arguments("Text = Helpers.Block(t.Parent!)", "'Helpers.Block' with a whole 'Token'", "Helpers.Block(t.Parent!)")]
    [Arguments("Text = Helpers.Private(t)", "'Helpers.Private' with a whole 'Token'", "Helpers.Private(t)")]
    [Arguments("Id = Helpers.Depth(t)", "'Helpers.Depth' with a whole 'Token'", "Helpers.Depth(t)")]
    [Arguments("Texts = t.Children.Select(Helpers.Block).ToList()", "'Helpers.Block' with a whole 'Token'", "Helpers.Block")]
    [Arguments("Texts = t.Children.Select(c => Helpers.Private(c)).ToList()", "'Helpers.Private' with a whole 'Token'", "Helpers.Private(c)")]
    public async Task Call_that_receives_a_whole_object_reports_AM0028(string assignment, string message, string code)
    {
        var (generated, diagnostics) = await GenerateToken(assignment);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0028"]);
        var diagnostic = diagnostics.Single();
        await Assert.That(diagnostic.GetMessage()).Contains(message);
        await Assert.That(diagnostic.Location.SourceTree!.ToString().Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length)).IsEqualTo(code);
        await Assert.That(generated).Contains("MapExpression");
    }

    [Test]
    public async Task Extra_parameters_and_update_methods_do_not_report_AM0028()
    {
        var (generated, diagnostics) = await Generate(HelperModels + """
            public static partial class M
            {
                [Projectable] public static TokenDto Map(Token t, Token options) => new() { Id = t.Id, Text = Helpers.Block(options) };
                [Updatable] public static TokenDto Update(Token t) => new() { Text = Helpers.Block(t) };
            }
            """);

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Helpers.Block(options)");
        await Assert.That(generated).Contains("Helpers.Block(t)");
    }

    [Test]
    public async Task Adaptation_inlines_helpers_of_ordinary_types()
    {
        var (generated, diagnostics) = await GenerateAdaptedToken("Settings = Settings.From(t)");

        await Assert.That(diagnostics).IsEmpty();
        await Assert.That(generated).Contains("Expression<global::System.Func<global::Other, global::TokenDto>> MapOther()");
    }

    [Test]
    [Arguments("Text = Helpers.Private(t)")]
    [Arguments("Text = Helpers.Block(t)")]
    public async Task Adaptation_reports_a_call_that_does_not_accept_the_adapted_type(string assignment)
    {
        var (generated, diagnostics) = await GenerateAdaptedToken(assignment);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["AM0015"]);
        await Assert.That(diagnostics.Single().GetMessage()).Contains("does not accept 'Other'");
        await Assert.That(generated).DoesNotContain("MapOther");
    }

    private static Task<(string Generated, Diagnostic[] Diagnostics)> GenerateAdaptedToken(string assignment) => Generate(HelperModels + """
        public class Other { public string Hash { get; set; } = ""; public bool Paused { get; set; } }
        public static partial class M
        {
            [Adapt(typeof(Other), typeof(TokenDto), Name = "MapOther", Generate = AdaptGeneration.Map | AdaptGeneration.Expression | AdaptGeneration.Update)]
            public static TokenDto Map(Token t) => new() { 
        """ + assignment + " }; }");

    internal static async Task<(string Generated, Diagnostic[] Diagnostics)> Generate(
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
