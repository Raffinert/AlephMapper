# Advanced AlephMapper usage

For a short introduction, start with the [README](../README.md). AlephMapper creates companion methods at compilation from explicit, expression-bodied mappings. These examples use illustrative domain models.

## Generated companions

| Input | Generated API |
| --- | --- |
| `[Projectable]` on a classic mapping | `<MethodName>Expression(...)` returning an `Expression<Func<TSource, TResult>>`; see [expression names](#expression-names) |
| `[Updatable]` | An overload with a final destination parameter named `dest` |
| `[Adapt]` | Only the explicitly requested adapted map/expression/update members |

Classic mapping methods must be `static`, consist of a single expression (`=> expression` or `{ return expression; }`), and be contained in a `partial` class, record, or struct. The type itself does not have to be static; see [mappings declared on a DTO](#mappings-declared-on-a-dto). `[Projectable]` and `[Updatable]` can be applied to a classic method or its containing class. `[Adapt]` is method-level.

Generated expressions do not imply that every expression node is translatable by EF Core or its provider. Pass the generated factory's output to `Select`/`Where`, rather than assuming an ordinary call such as `Select(x => Mapper.Map(x))` will be translated.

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

Supported expression-bodied mapping and helper methods can call other supported methods. AlephMapper inlines their bodies at compile time, including extension methods and supported method groups such as `items.Select(MapLine)`.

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

C# 14 extension blocks support instance methods and expression-bodied getter-only instance properties with the documented restrictions. Supported instance methods may generate projection, update, and adaptation companions, while properties are projection-only. See the [extension compatibility matrix](extension-members-compatibility-matrix.md).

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
- Static methods of non-static types are inlined only when the type or one of its methods has an AlephMapper attribute. Ordinary factories, such as `Money.From(amount)`, stay as calls.
- An attribute on the type applies to all its supported static methods. Annotate individual methods when the type also has other static members.
- An inlined body must be usable from the mapper that inlines it, so avoid private constructors, setters and fields in mappings that other types call (`AM0026`). A private constant is replaced with its value.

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
- LINQ queries from `Enumerable` or `Queryable`, such as `order.Lines.OrderBy(line => line.Id).FirstOrDefault()?.Name`;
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

Unsupported or non-exhaustive switch patterns report `AM0019`. Check the [switch-pattern support matrix](switch-parity-matrix.md) for precise coverage. The resulting tree must still be translatable by the selected LINQ provider.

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

- **Missing generated method:** check that the mapper and its enclosing types are `partial`, the method is `static` with a single-expression body (`AM0025`), and the attribute placement. For C# 14 extension members, verify Roslyn 5.0+ and the supported member forms (`AM0020`).
- **Expression missing with `AM0016`:** a receiver such as `GetAddress()?.City` cannot be repeated for a null check. Use a member path, make the method a single expression that AlephMapper can inline, or select `NullConditionalRewrite.Ignore`. Member paths in mappings that return `bool` use `Ignore` by default and are not affected.
- **EF Core cannot translate a projection:** inspect the generated expression and the provider exception. A generated C# expression tree does not guarantee SQL translation.
- **Helper was not inlined:** use a supported, visible method with a single-expression body, in a static class or in a type with an AlephMapper attribute; cyclic helper calls are rejected (`AM0002`/`AM0003`).
- **Companion missing with `AM0026`:** an inlined helper of another class uses a member that only that class can access. Make the member `internal`, or move the helper into the mapper.
- **`[Experimental]` and `[Obsolete]` members:** suppress the compiler diagnostic where the mapping is written, for example with `#pragma warning disable`. The generated copy of the code does not report it again. Use of an `[Obsolete(..., error: true)]` member cannot be suppressed.
- **Null reference after `?.`:** `NullConditionalRewrite.Ignore` removes the null check, and mappings that return `bool` use it by default for member paths. Call the original method in memory, or select `Rewrite`.
- **Adaptation failed:** check used members, constructors, destination writeability, and `Name` for expression generation. See the [`[Adapt]` guide](Adapt-Attribute.md).
- **Generated member collision or invalid mapper class:** check diagnostics `AM0021`/`AM0022`.

See [installation and compiler compatibility](installation-and-compatibility.md) for package setup and [integration tests](../tests/AlephMapper.IntegrationTests) for executable behavior.
