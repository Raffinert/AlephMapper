# Advanced AlephMapper usage

For a short introduction, start with the [README](../README.md). AlephMapper creates companion methods at compilation from explicit, expression-bodied mappings. These examples use illustrative domain models.

## Generated companions

| Input | Generated API |
| --- | --- |
| `[Projectable]` on a classic mapping | `<MethodName>Expression(...)` returning an `Expression<Func<TSource, TResult>>`; see [expression names](#expression-names) |
| `[Updatable]` | An overload with a final destination parameter named `dest` |
| `[Adapt]` | Only the explicitly requested adapted map/expression/update members |

Classic mapping methods must be `static`, have a body that can be written as [one expression](#mapping-bodies), and be contained in a `partial` class, record, or struct. The type itself does not have to be static; see [mappings declared on a DTO](#mappings-declared-on-a-dto). `[Projectable]` and `[Updatable]` can be applied to a classic method or its containing class. `[Adapt]` is method-level.

Generated expressions do not imply that every expression node is translatable by EF Core or its provider. Pass the generated factory's output to `Select`/`Where`, rather than assuming an ordinary call such as `Select(x => Mapper.Map(x))` will be translated.

## Mapping bodies

A mapping or helper can be `=> expression`, `{ return expression; }`, or a block that contains only:

- variables with a value that is not changed later;
- `if` statements that end with `return` or `throw`, with or without `else`;
- a final `return`.

```csharp
[Projectable]
public static PersonDto? ToDto(Person? person)
{
    if (person == null) return null;

    var address = person.Address;
    return new PersonDto { Name = person.Name, City = address == null ? "" : address.City };
}
```

The expression is `person == null ? null : new PersonDto { ... }`, and `address` is replaced with `person.Address`. A variable that is used more than once must therefore have a value that can be read again: member paths, LINQ queries, and `string` and `Math` methods. `var id = Guid.NewGuid();` can be used once.

Loops, `switch` statements, `try`, and changes of variables or properties (`dto.Name = ...;`) are not supported. On a marked method they report [`AM0025`](diagnostics.md#am0025). A helper with such a body stays a call.

`throw` works too, both in `if (person == null) throw ...;` and in `_ => throw ...` or `?? throw ...`. An expression tree cannot contain it, so the expression calls `AlephMapper.ExpressionThrow.Throw`, a small method that is generated into your project. EF Core runs it in memory, only for rows that reach it. It works in `Select`, but EF Core cannot translate it in `Where` or `OrderBy`.

## Expression names

By default, the expression for `Map` is `MapExpression()`. `[Projectable]` can change that:

```csharp
[Projectable(Name = "{0}Projection")]
public static partial class PersonMapper
{
    // MapProjection()
    public static PersonDto Map(Person person) => new() { Name = person.Name };

    // ToListItem()
    [Projectable(Name = "ToListItem")]
    public static PersonListItem MapListItem(Person person) => new() { Name = person.Name };
}
```

The name can contain placeholders, either positional or named:

| Positional | Named | Value |
| --- | --- | --- |
| `{0}` | `{Name}` | Name of the mapping |
| `{1}` | `{Source}` | Name of the source type |
| `{2}` | `{Destination}` | Name of the result type |

| Setting | Name of the expression for `Map` |
| --- | --- |
| `Name = "{0}Expression"` (default) | `MapExpression()` |
| `Name = "{0}Projection"` | `MapProjection()` |
| `Name = "{0}"` | `Map()`, an overload without the source parameter |
| `Name = "{0}{1}Expression"` or `"{Name}{Source}Expression"` | `MapPersonExpression()` |
| `Name = "{1}To{2}"` or `"{Source}To{Destination}"` | `PersonToPersonDto()` |
| `Name = "ToListItem"` | `ToListItem()` |

A name on a method or property overrides the name on the class. A name on the class must contain a placeholder, because it applies to every mapping. Otherwise, or if the resulting name is not valid, [`AM0024`](diagnostics.md#am0024) is reported.

Overloads that differ only in their source type need different names, because the expression has no source parameter. One name on the class is enough:

```csharp
[Projectable(Name = "{Name}{Source}Expression")]
public static partial class Mapper
{
    // ToDtoPersonExpression()
    public static PersonDto ToDto(this Person person) => new() { Name = person.Name };

    // ToDtoOrderExpression()
    public static OrderDto ToDto(this Order order) => new() { Id = order.Id };
}
```

With the default name, only the first of them gets an expression, and [`AM0022`](diagnostics.md#am0022) is reported for the second. Names of other types are written without symbols: `int?` is `NullableInt32`, `Person[]` is `PersonArray`, and `List<Person>` is `ListOfPerson`.

With `Name = "{0}"`, a mapping with extra parameters can match another overload: the expression for `Map(Person, Person)` is `Map(Person)`. If that method exists, the expression is not generated and `AM0022` is reported.

In `[Adapt]`, `Name` is the name of every generated method and can contain the same placeholders. The source and result types are the adapted types there.

## Context parameters

Parameters after the source parameter become arguments of the generated expression factory:

```csharp
public static partial class EmployeeMapper
{
    [Projectable]
    public static EmployeeDto ToDto(Employee employee, int currentYear) => new()
    {
        Id = employee.Id,
        YearsOfExperience = currentYear - employee.StartYear
    };
}

var rows = await db.Employees
    .Select(EmployeeMapper.ToDtoExpression(DateTime.UtcNow.Year))
    .ToListAsync();
```

The expression is still a single-source-parameter `Expression<Func<Employee, EmployeeDto>>`.

## Nested and extension-method inlining

Mapping and helper methods with [supported bodies](#mapping-bodies) can call other supported methods. AlephMapper inlines their bodies at compile time, including extension methods and supported method groups such as `items.Select(MapLine)`.

Generic helpers are inlined with the types of the call: `Box<T>.Default` in the helper becomes `Box<int>.Default`. The call stays as it is when the body cannot be used with these types: it calls a static member of a type parameter (`T.Parse(text)`), it names a type parameter that is an anonymous type, or it compares references with `==` and the actual type has its own `==` operator, such as `string`.

```csharp
public static class ProductExtensions
{
    public static string FormatPrice(this Product product, string prefix) =>
        prefix + product.Price;
}

public static partial class ProductMapper
{
    [Projectable]
    public static ProductDto ToDto(Product product) => new()
    {
        Name = product.Name,
        FormattedPrice = product.FormatPrice("$")
    };
}
```

The generated projection substitutes the extension body instead of leaving an opaque `FormatPrice` call.

An omitted optional argument is replaced with its default value. A call in the `params` form, such as `Join(a, b)`, stays a call.

Inlining stops when the code that replaces one call, property or variable is longer than 50,000 characters, or contains more than 500 inlined calls. This happens when every helper uses the previous one twice, because the code then doubles at each step. The call or property stays as it is, and a variable reports `AM0025`.

C# 14 extension blocks support instance methods and getter-only instance properties with the documented restrictions. Supported instance methods may generate projection, update, and adaptation companions, while properties are projection-only. See the [extension compatibility matrix](extension-members-compatibility-matrix.md).

## Calculated properties

A property that is calculated from other properties is replaced with its body:

```csharp
public class Invoice
{
    public Money Subtotal { get; set; }
    public List<Line> Lines { get; set; } = [];
    public string Currency => Subtotal.Currency;
    public decimal Total { get { return Lines.Sum(line => line.Total); } }
}
```

`invoice.Currency` becomes `invoice.Subtotal.Currency` in the expression. EF Core does not know such a property. It would load the whole invoice to calculate it, and could not use it in `Where`.

- The property needs no attribute, but it must belong to the same project.
- A property that has a setter, or that is [stored in a field](#properties-that-read-a-field), is not changed, because EF Core can map it to a column or a relationship.
- To keep a property that could be inlined, or to turn off the warning below, use [`[NotInlined]`](#members-that-must-not-be-inlined).
- A property stays as it is, and [`AM0029`](diagnostics.md#am0029) is reported, when it is `virtual`, calls an instance method of its class, uses a private member that no accessible property returns, or has a body that AlephMapper does not support.
- Expressions generated by `[Adapt]` keep the property, because the adapted type can store it.
- Update methods and mapping methods read the property as usual.

### Properties that read a field

An entity often keeps its data in private fields:

```csharp
public class Product
{
    private readonly List<ProductImage> _images = [];
    private string? _name;
    private decimal? _total;

    public string Name => _name ?? "";
    public IReadOnlyList<ProductImage> Images => _images;
    public string? ThumbnailUrl => _images.FirstOrDefault(image => image.IsThumbnail)?.Url;
    public decimal Total => _total ??= Images.Sum(image => image.Price);
}
```

AlephMapper cannot see the EF Core model, so it decides from the getter:

| Getter | Example | In the expression |
| --- | --- | --- |
| Only returns a field, or `_field.AsReadOnly()` | `Images` | Stays, without a warning |
| Reads the field with the name of the property | `Name` | Stays, without a warning |
| Calculates a value from another field | `ThumbnailUrl` | Replaced with its body, which reads `Images` instead of `_images` |
| Keeps a value that it calculates from other members | `Total` | Stays, with `AM0029` |

- **Field with the name of the property.** For `Name`, these are `_name`, `m_name` and `name`, in any letter case, and the C# 14 `field` keyword. EF Core looks for backing fields in a similar way and can map the property to a column, so `Name => _name ?? ""` and `Tags => _tags ??= []` are not reported. The types must be compatible too: `Weight => _weight.Value` with a `Lazy<decimal>` field is a calculated property. If EF Core does not map a property such as `Name`, it still loads the whole object, and AlephMapper does not warn about it.
- **Another field.** The body can be used only if exactly one property that the mapper can access returns the field, the property cannot be overridden and is not hidden by another member, and the code means the same with the type of that property. For example, `_images.Find(...)` does not work with `IReadOnlyList`, and `_images == null` does not work with a property that returns `_images.AsReadOnly()`. Otherwise `AM0029` is reported. If you map such a property yourself with `HasField`, [turn off the warning](#members-that-must-not-be-inlined).
- **Cached values.** A getter that assigns its field a value calculated from other members of the object, such as `_total ??= ...` or `field ??= ...`, is never replaced, because an expression tree cannot contain an assignment.
- A parameter of a primary constructor that a getter reads is treated as a field.

## Mappings declared on a DTO

A mapping can live on the type it creates. Make the type `partial` and annotate the static method:

```csharp
public partial record UserGroupDto : BaseAuditableEntityDto
{
    public string Label { get; init; } = string.Empty;

    [Projectable]
    public static UserGroupDto? GetProjection(UserGroup? entity)
    {
        return entity == null ? null : new UserGroupDto
        {
            Id = entity.Id,
            Label = entity.Label
        };
    }
}
```

This generates `UserGroupDto.GetProjectionExpression()`. A handwritten factory such as `entity => GetProjection(entity)` can return it instead: that lambda contains only an opaque method call, which a database provider cannot translate.

- Other mappings inline it, including `UserGroupDto.GetProjection(user.Group)` and `user.Groups.Select(UserGroupDto.GetProjection)`.
- It is enough to mark the mapping that starts the projection. Static methods with a [supported body](#mapping-bodies) are inlined from any class, record or struct of the project; the type needs neither an attribute nor `partial`.
- An attribute on the type applies to all its supported static methods. Annotate individual methods when the type also has other static members.
- A helper stays a call when its body cannot be used in the mapper, for example `Money.From(amount)` with a private constructor, or a method that reads a private field. A private constant is replaced with its value.
- A helper of another project stays a call, even in the same solution, because the compiler gives the generator only its compiled assembly. Move the helper to the project of the mapper, for example as a linked file, or write that part in the mapping.
- To keep a helper as a call on purpose, add [`[NotInlined]`](#members-that-must-not-be-inlined), or `[DbFunction]` when the database implements it.
- A helper with several statements stays a call when one of them cannot be used in an expression.
- A helper of a type that has no AlephMapper attribute and is not a static class also stays a call when its body contains code that an expression does not support. In static classes and marked types such code is reported (`AM0016`, `AM0019`, `AM0027`).
- Methods with `[DbFunction]`, and helpers whose body only throws, stay calls, so EF Core can replace them with a database function. If you register a function with `HasDbFunction` and it has a real body, add `[DbFunction]` to it.
- A call that stays in an expression and receives a whole object, such as `Settings.From(token)`, makes EF Core read all columns of that object. `AM0028` reports it.

An update method treats an inlined object like one written in the mapping: `dest.Settings` is created when it is missing, and its members are assigned. If the helper stays a call, or the object has `init` members, `dest.Settings` is replaced.

## Members that must not be inlined

Most helpers do not need this section. Inlining lets EF Core read only the columns that a helper uses. Code that the database cannot run, such as `Convert.ToHexString(...)`, is not a reason to avoid it: in the final `Select`, EF Core runs that part in memory anyway.

`[NotInlined]` keeps the call of a method, or the read of a calculated property, in the generated code. EF Core then runs the whole member in memory:

```csharp
public static class ArticleHelpers
{
    [NotInlined]
    public static string Heading(string title) => title.ToUpper();

    [NotInlined(SuppressFullLoadWarning = true)]
    public static string Describe(Article article) => string.Format("{0} ({1})", article.Title, article.CreatedAt);
}
```

Use it when:

- **The database gives another result than C#.** SQLite translates `title.ToUpper()` to `upper(...)`, which changes only ASCII letters: `éa` becomes `éA`. The kept call returns `ÉA`. Letter case, string comparison, rounding and dates can differ in other databases too.
- **EF Core cannot translate a query inside the helper.** It throws for `tags.Where(tag => tag.Name.Normalize() != "draft")`, even in the final `Select`. Keep the helper and pass it the collection, `JoinNames(article.Tags)`, so that EF Core loads the items.
- **An inlined argument is calculated several times.** With `Level(article.Tags.Sum(tag => tag.Weight))`, a helper that compares its parameter with three limits puts three subqueries into the SQL. The kept call needs one.
- **Loading the whole object is intended.** `SuppressFullLoadWarning = true` turns off the warning described below, also for members that AlephMapper cannot inline anyway, such as a helper with a loop or a `virtual` property.

Keep in mind:

- The attribute works for static methods, `this` extension methods, C# 14 extension methods and properties, and calculated properties of an object. It has no effect on a property that is not calculated.
- EF Core runs the member in the final `Select`. It cannot translate it in `Where` or `OrderBy`.
- EF Core does not see what the member reads, so it loads all columns of an object that the member receives. [`AM0028`](diagnostics.md#am0028) or [`AM0029`](diagnostics.md#am0029) reports it. Pass only the needed values, such as `Heading(article.Title)`, or set `SuppressFullLoadWarning = true`. This turns off the warning for every use of the member, also when the member belongs to another project that uses AlephMapper.
- Related objects of that object are not loaded, and there is no error: `article.Tags` is empty in the member, unless the query has `Include(article => article.Tags)`.
- With `[Projectable]` on the same method, its own expression is still generated, and other mappings call the method.
- Update methods call the member too, so an object that it returns replaces the one in the destination.
- An expression tree cannot contain a C# 14 extension property, so the generated code calls its getter: `token.Label` becomes `TokenExtensions.get_Label(token)`.

## Null-conditional expressions

Expression trees do not allow `?.`, so generated expressions replace it according to `NullConditionalRewrite`. The default is `Auto`, which uses `Rewrite`, except for member paths in a mapping that returns `bool`, where it uses `Ignore`. `Ignore` was the default for all mappings before 0.10.0.

| Policy | Generated behavior |
| --- | --- |
| `Auto` (default) | `Ignore` for member paths, such as `person.Address?.Country?.Name`, when the mapping returns `bool`; otherwise `Rewrite` |
| `Rewrite` | Generates an explicit null check and conditional result; reports `AM0016` when the receiver cannot be repeated safely |
| `Ignore` | Removes `?.`: `person.Address?.City` becomes `person.Address.City`. Where the code needs a nullable value type, a cast keeps it: `person.Address?.Number ?? -1` becomes `(int?)person.Address.Number ?? -1` |
| `None` | Does not generate the expression for unsupported null-conditional syntax; reports `AM0017` |

```csharp
[Projectable]
public static partial class PersonMapper
{
    public static PersonDto ToDto(Person person) => new()
    {
        City = person.Address?.City
    };
}
```

Why the two cases differ:

- **Projections need the check.** Without it, `Address = person.Address?.ToDto()` creates a DTO for an address that does not exist, and EF Core throws while reading its non-nullable columns.
- **Member paths in predicates do not.** SQL already returns NULL for `person.Address?.Country?.Name` when an object is missing. The check would add a `CASE` expression to the `WHERE` clause without changing the matched rows.
- **Other values in predicates do.** `order.Customer?.Orders.Any() == false` is `false` in C# for an order without a customer, but SQL finds no orders and returns the row. The same applies to counts, method calls such as `StartsWith`, and `HasValue`, so `Auto` keeps the check for them.

EF Core removes a null check when only properties follow the receiver. To keep it, `Rewrite` generates `Enumerable.Count(items)` for `items.Count` and `value != null` for `value.HasValue`. The first applies only to the `Count` of `ICollection<T>` or `IReadOnlyCollection<T>`. A `Count` with another meaning, such as the total in a page of results, is not changed.

Keep in mind:

- An expression generated with `Ignore` throws `NullReferenceException` for a missing object when it runs in memory, for example after `Compile()` or with the EF Core in-memory provider. Call the original method, or select `Rewrite`.
- The policy of the outer mapping applies to everything inlined into it. A `bool` helper called from a projection gets null checks there.
- Mapping methods generated by `[Adapt]` are ordinary C#, so with `Auto` they keep `?.`. When a helper after `?.` is inlined, they check its receiver for `null` instead.
- With `Ignore`, `[Adapt]` adds the nullable cast only for direct member paths whose type is the same in the adapted source.
- `[Adapt]` can replace a class with a struct, and `?.` is then removed from the source, its members, and helpers that receive them. The items of a collection are not recognized: if `Items` contains structs in the adapted source, `source.Items.Select(item => item?.Name)` does not compile. Select `Ignore` for that `[Adapt]`.

Null-safe extension mappings can place a conditional at the call site:

```csharp
Address = person.Address?.ToDto()
```

Unlike an ordinary static method call, this skips invocation for a null receiver. The null check repeats the receiver, so `Rewrite` accepts only receivers that are safe to evaluate twice:

- member paths, such as `person.Address`;
- LINQ queries from `Enumerable` or `Queryable`, such as `order.Lines.OrderBy(line => line.Id).FirstOrDefault()?.Name`. A `?.` after an operator that never returns null, such as `Select(...)?.ToList()`, is removed;
- calls to `string` and `Math` methods, such as `person.Name.Trim()`.

Your own methods, indexers and object creation are rejected with `AM0016`, for example `GetAddress()?.ToDto()`. The same applies to other method calls, indexers and object creation in the lambdas of a LINQ query, unless AlephMapper inlines the method, and to a delegate or method group passed instead of a lambda.

Property getters and operators, including overloaded ones, are assumed to have no side effects, so they can be repeated: `(order.Total + order.Tax)?.Currency` calls `+` twice. EF Core makes the same assumption and repeats the receiver when it reads a member in a projection.

For a simple member, EF Core translates a repeated LINQ query to a single subquery. For a nested object, each selected member already needs its own subquery, and the check adds an `EXISTS`. When a compiled expression runs in memory, the query is evaluated twice.

In memory, a sequence before `?.` must therefore return the same items every time it is read. Collections, LINQ queries over them, and ordinary iterator methods do. A sequence that consumes its source, such as `BlockingCollection<T>.GetConsumingEnumerable()` or an iterator over an open `StreamReader`, does not: `source.Items.FirstOrDefault()?.Name` can return the second item, or throw when there is none. Copy such a sequence to a list before mapping, or call the original method.

`None` deliberately does not silently inline through an unsupported conditional extension call.

## Updating existing objects

`[Updatable]` generates a method that updates the existing destination instance, useful for tracked entities:

```csharp
public static partial class PersonMapper
{
    [Updatable]
    public static Person Map(PersonUpdateDto source) => new()
    {
        FirstName = source.FirstName,
        LastName = source.LastName
    };
}

PersonMapper.Map(request, dest: person);
```

How the initializer is applied to an existing destination:

- **Nested objects** created with an object initializer are updated member by member; the existing nested instance is kept and is created first when it is `null`. Members are resolved on the declared member type, including inherited members.
- **Nested objects that cannot be updated in place** — created with constructor arguments, setting `init`-only members, without an object initializer, or creating a type other than the member's declared type (`Pet = new Dog { ... }` for an `Animal Pet`) — are replaced with the mapped instance, so their values and runtime type match the regular mapping.
- **Value-type members** (structs and `Nullable<T>`) and members typed by a type parameter without a `class` constraint are assigned as a whole, because a struct property returns a copy.
- **Conditional members** are split into `if`/`else` only when a branch is updated in place; otherwise the whole conditional is assigned, so its natural type is preserved (`c ? 5 : default` assigns `0` to an `int?`, as in the mapping).
- **Types with `required` members** (or without an accessible parameterless constructor) are created with the mapping's own expression when missing and updated member by member otherwise.
- **Nested initializers without `new`** (`Address = { City = source.City }`) update the instance the destination already holds, as in C#.
- **A root conditional** such as `source.IsActive ? new() { ... } : null` (also `null!` or `default`) becomes a guard: when the mapping yields no value, the existing destination is returned unchanged.
- A root that creates a derived type (`Animal Map(...) => new Dog { ... }`) creates that type when the destination is `null` and otherwise updates the members declared on the destination type.
- A root `source == null ? throw ... : new() { ... }` keeps throwing for a `null` source instead of returning the destination.
- The root creation itself must be updatable in place; otherwise the overload is omitted with [AM0023](diagnostics.md#am0023).

### Members that an update must not change

`Ignore` names the members that are set only when the object is created:

```csharp
[Updatable(Ignore = new[] { nameof(Order.Id), nameof(Order.CreatedAt) })]
public static Order Map(OrderRequest source) => new()
{
    Id = source.Id ?? Guid.NewGuid(),
    CreatedAt = DateTime.UtcNow,
    Comment = source.Comment
};
```

`Map(source, dest)` changes only `Comment`. If `dest` is `null`, a new `Order` is created with all members. An ignored member can be `init`-only. The names are members of the destination itself, not of its nested objects. On a class, `Ignore` applies to every mapping that has such a member; on a method, a name that the mapping does not set reports [AM0023](diagnostics.md#am0023). Update methods generated by `[Adapt]` follow the same setting.

### Collections

Collection properties are skipped by default. Updating them is opt-in:

```csharp
[Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]
public static Order Map(OrderRequest source) => new()
{
    Lines = source.Lines.Select(MapLine).ToList()
};
```

`Skip` leaves a mapped collection property on the existing destination untouched, including its reference and contents. `Update` emits the initializer's assignment; it does not merge by key or mutate the existing list in place. If the right-hand side is `source.Lines`, the destination receives that same collection reference. If it is `source.Lines.Select(MapLine).ToList()`, the destination receives a new list and new mapped child objects. An empty mapped source produces an empty replacement list. A guarded nullable source expression can assign `null` without dereferencing it. Properties absent from the initializer retain their destination values. A null source object returns the existing destination without assignments.

The [collection contract tests](../tests/AlephMapper.IntegrationTests/CollectionContractTests.cs) verify these cases. In their specific required SQLite one-to-many relationship, replacing a tracked employee's address list marks the old child deleted and the new child added after change detection; save/reload persists the replacement. Other relationship configurations can behave differently, so inspect tracking states and persistence in your model. Update-in-place generation for non-nullable value-type destinations is not supported (`AM0001`).

## Switch expressions and side effects

Supported C# `switch` patterns are lowered to conditional expressions. The input can be evaluated **more than once** after lowering, unlike a native C# switch. Inlined helper arguments can also be duplicated, skipped, or reordered. Use stable, side-effect-free inputs and arguments in projection code.

Unsupported patterns and a `switch` that does not handle every value report `AM0019`. A last arm such as `false` or `null` is enough when the other arms handle all remaining values. The variables of `is` patterns, such as `order.Date is { } date ? date.Year : 0`, are replaced with their values. Check the [switch-pattern support matrix](switch-parity-matrix.md) for precise coverage. The resulting tree must still be translatable by the selected LINQ provider.

For tested computed projections, predicates, null navigation, and nested mapping on EF Core SQLite 11.0.0, see the [SQL translation evidence](sqlite-translation-evidence.md). This evidence is scoped to those shapes and provider version.

## Inspect generated code

Enable generated files in the consuming project:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>
    $(BaseIntermediateOutputPath)Generated
  </CompilerGeneratedFilesOutputPath>
</PropertyGroup>
```

Inspect the generated source for inlined helpers, adapted members, null handling, and the tree passed to EF Core. The generated file follows the consuming project's nullable configuration; it uses `#nullable restore` rather than preserving source-local nullable directives.

## Troubleshooting

For every `AMxxxx` ID, default severity, cause, fix, and missing-companion consequence, use the [diagnostic catalog](diagnostics.md). For exact companion signatures, see the [generated API reference](generated-api-reference.md).

- **Missing generated method:** check that the mapper and its enclosing types are `partial`, the method is `static` with a [supported body](#mapping-bodies) (`AM0025`), and the attribute placement. For C# 14 extension members, verify Roslyn 5.0+ and the supported member forms (`AM0020`).
- **Expression missing with `AM0016`:** a receiver such as `GetAddress()?.City` cannot be repeated for a null check. Use a member path, give the method a body that AlephMapper can inline, or select `NullConditionalRewrite.Ignore`. Member paths in mappings that return `bool` use `Ignore` by default and are not affected.
- **EF Core cannot translate a projection:** inspect the generated expression and the provider exception. A generated C# expression tree does not guarantee SQL translation.
- **Helper was not inlined (`AM0028`):** use a static method of the same project with a [supported body](#mapping-bodies), which does not use private members of its class; cyclic helper calls are rejected (`AM0002`/`AM0003`). If the call is intended, use [`[NotInlined(SuppressFullLoadWarning = true)]`](#members-that-must-not-be-inlined).
- **EF Core loads the whole object for one property (`AM0029`):** the property is calculated in C# and [cannot be inlined](#calculated-properties).
- **Companion missing with `AM0026`:** the mapping uses a type with the `file` modifier. Declare the type `internal`.
- **Expression missing with `AM0027`:** the mapping or an inlined helper uses C# that an expression tree cannot contain, such as `text[..5]`, `with`, `out var` or `["key"] = value`. The [diagnostic catalog](diagnostics.md#am0027) lists replacements. Update overloads are not affected.
- **`[Experimental]` and `[Obsolete]` members:** suppress the compiler diagnostic where the mapping is written, for example with `#pragma warning disable`. The generated copy of the code does not report it again. Use of an `[Obsolete(..., error: true)]` member cannot be suppressed.
- **Null reference after `?.`:** `NullConditionalRewrite.Ignore` removes the null check, and mappings that return `bool` use it by default for member paths. Call the original method in memory, or select `Rewrite`.
- **Adaptation failed:** check used members, constructors, destination writeability, and `Name` for expression generation. See the [`[Adapt]` guide](Adapt-Attribute.md).
- **Generated member collision or invalid mapper class:** check diagnostics `AM0021`/`AM0022`.

See [installation and compiler compatibility](installation-and-compatibility.md) for package setup and [integration tests](../tests/AlephMapper.IntegrationTests) for executable behavior.
