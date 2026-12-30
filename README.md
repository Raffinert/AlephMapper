[![Stand With Ukraine](https://raw.githubusercontent.com/vshymanskyy/StandWithUkraine/main/banner2-direct.svg)](https://stand-with-ukraine.pp.ua)

# AlephMapper

**Write a mapping once as ordinary C#. Use it in memory, as an EF Core projection, or to update an existing object.**

AlephMapper is a compile-time C# source generator. It turns your handwritten, expression-bodied mapping methods into reusable `Expression<Func<...>>` factories, update-in-place overloads, and explicitly requested mappings for compatible types. Nested mapping and helper calls can be inlined into generated expressions—without a runtime mapping configuration or a second implementation to maintain.

[![NuGet](https://img.shields.io/nuget/v/AlephMapper.svg)](https://www.nuget.org/packages/AlephMapper)
[![NuGet Downloads](https://img.shields.io/nuget/dt/AlephMapper.svg)](https://www.nuget.org/packages/AlephMapper)
[![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/Raffinert/AlephMapper/blob/main/LICENSE)

Install it with `dotnet add package AlephMapper`, or see first what it replaces.

## Before and after

### Step 1: call the mapping inside `Select`

You already have a readable mapping, split into small helpers. The quickest way to use it in EF Core is to call it inside `Select` and add an `Include` for everything it touches:

```csharp
public static class OrderMapper
{
    public static OrderDto ToDto(Order order) => new()
    {
        Id = order.Id,
        Customer = FullName(order.Customer),
        Status = StatusLabel(order.Status),
        Lines = order.Lines.Select(ToLineDto).ToList(),
        Total = order.Lines.Sum(LineTotal)
    };

    private static OrderLineDto ToLineDto(OrderLine line) => new()
    {
        Product = line.Product.Name,
        UnitPrice = NetPrice(line),
        Total = LineTotal(line)
    };

    private static string FullName(Customer customer) =>
        customer.FirstName + " " + customer.LastName;

    private static double NetPrice(OrderLine line) =>
        line.Price * (1 - line.Discount);

    private static double LineTotal(OrderLine line) =>
        NetPrice(line) * line.Quantity;

    private static string StatusLabel(OrderStatus status) => status switch
    {
        OrderStatus.New => "Awaiting payment",
        OrderStatus.Paid => "Preparing",
        OrderStatus.Shipped => "On its way",
        _ => "Closed"
    };
}

var orders = await db.Orders
    .Include(o => o.Customer)
    .Include(o => o.Lines)
        .ThenInclude(l => l.Product)
    .Select(o => OrderMapper.ToDto(o))
    .ToListAsync();
```

It works, but EF Core cannot see inside `ToDto`:

- **It loads whole entities and maps on the client.** Every mapped column of all four tables is read, including ones the DTO never uses, such as `Order.Notes` and `Product.Description`.
- **The `Include` list has to match the mapping.** Without lazy loading, forgetting `Lines` silently returns an order with no lines and `Total = 0`. Forgetting `Customer` or `Product` throws a `NullReferenceException`.
- **The query cannot be composed further.** `.Where(dto => dto.Total > 100)` after this `Select` fails to translate.

### Step 2: optimize it with a handwritten expression

To move the work into SQL, you extract an `Expression`. EF Core cannot translate your helpers, and C# does not allow a `switch` expression in an expression tree, so everything has to be expanded by hand:

```csharp
public static Expression<Func<Order, OrderDto>> ToDtoExpression() => order => new OrderDto
{
    Id = order.Id,
    Customer = order.Customer.FirstName + " " + order.Customer.LastName,
    Status = order.Status == OrderStatus.New
        ? "Awaiting payment"
        : order.Status == OrderStatus.Paid
            ? "Preparing"
            : order.Status == OrderStatus.Shipped
                ? "On its way"
                : "Closed",
    Lines = order.Lines.Select(line => new OrderLineDto
    {
        Product = line.Product.Name,
        UnitPrice = line.Price * (1 - line.Discount),
        Total = line.Price * (1 - line.Discount) * line.Quantity
    }).ToList(),
    Total = order.Lines.Sum(line => line.Price * (1 - line.Discount) * line.Quantity)
};

var orders = await db.Orders
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

The query is now efficient, but the mapping exists twice:

- None of the five helpers can be reused here, and the `switch` has become nested ternaries.
- The discount formula appears three times here, plus once in `NetPrice`, which `ToDto` still uses for objects in memory.
- If you change one copy and forget the other, nothing fails to compile. The API just returns different values depending on which path it took.

### Step 3: keep only the expression and compile it

To get rid of the second copy, you can go expression-first: make the expression the only source and compile it for objects in memory.

```csharp
public static class OrderMapper
{
    public static readonly Expression<Func<Order, OrderDto>> ToDtoExpression = order => new OrderDto
    {
        // ... everything expanded, exactly as in step 2
    };

    private static readonly Func<Order, OrderDto> Compiled = ToDtoExpression.Compile();

    public static OrderDto ToDto(Order order) => Compiled(order);
}
```

`ToDto` and the query now agree, but other problems remain:

- **Exceptions are hard to trace.** The mapping body becomes a dynamic method with no file or line number. If `Customer` is `null`, the stack trace starts like this:

  ```text
  System.NullReferenceException: Object reference not set to an instance of an object.
     at lambda_method1(Closure, Order)
  ```

  The ordinary method from step 1 points to the helper that failed:

  ```text
  System.NullReferenceException: Object reference not set to an instance of an object.
     at OrderMapper.FullName(Customer customer) in OrderMapper.cs:line 20
  ```

- **The expression still has to be fully expanded.** Every mapping in the application is now limited to what an expression tree allows, even when it never reaches a database.
- **Logic is duplicated between expressions.** An `OrderSummaryDto` or `InvoiceDto` that needs the customer name, status label, or discount formula has to repeat it, because one expression cannot simply call another. Avoiding that usually takes a library that composes expressions at runtime.

### Step 4: let AlephMapper write the expression

Go back to the mapping from step 1, make the class `partial`, and add `[Projectable]`:

```csharp
public static partial class OrderMapper
{
    [Projectable]
    public static OrderDto ToDto(Order order) => new()
    // ... the same mapping and helpers as in step 1
}

var orders = await db.Orders
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

AlephMapper generates the expression from step 2 at compile time:

- The helpers stay small, the `switch` stays a `switch`, and no `Include` is needed.
- The discount formula lives in one place, and other mappings can call the same helpers.
- In memory, `ToDto` is still your ordinary method, so stack traces and breakpoints work as usual.

With EF Core 11 and SQLite, the handwritten and generated expressions produce exactly the same SQL:

```sql
SELECT "o"."Id", "c"."FirstName" || ' ' || "c"."LastName", CASE
    WHEN "o"."Status" = 0 THEN 'Awaiting payment'
    WHEN "o"."Status" = 1 THEN 'Preparing'
    WHEN "o"."Status" = 2 THEN 'On its way'
    ELSE 'Closed'
END, "s"."Product", "s"."UnitPrice", "s"."Total", "s"."Id", (
    SELECT COALESCE(SUM(("o1"."Price" * (1.0 - "o1"."Discount")) * CAST("o1"."Quantity" AS REAL)), 0.0)
    FROM "OrderLine" AS "o1"
    WHERE "o"."Id" = "o1"."OrderId")
FROM "Orders" AS "o"
INNER JOIN "Customer" AS "c" ON "o"."CustomerId" = "c"."Id"
LEFT JOIN (
    SELECT "p"."Name" AS "Product", "o0"."Price" * (1.0 - "o0"."Discount") AS "UnitPrice", ("o0"."Price" * (1.0 - "o0"."Discount")) * CAST("o0"."Quantity" AS REAL) AS "Total", "o0"."Id", "o0"."OrderId"
    FROM "OrderLine" AS "o0"
    INNER JOIN "Product" AS "p" ON "o0"."ProductId" = "p"."Id"
) AS "s" ON "o"."Id" = "s"."OrderId"
ORDER BY "o"."Id"
```

## Quick start

```shell
dotnet add package AlephMapper
```

Add `[Projectable]` to a `static` method with a single-expression body in a `partial` type, such as a mapper class or [the DTO itself](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md#mappings-declared-on-a-dto):

```csharp
using AlephMapper;

public static partial class EmployeeMapper
{
    [Projectable]
    public static EmployeeDto ToDto(Employee employee) => new()
    {
        Id = employee.Id,
        Name = FullName(employee)
    };

    private static string FullName(Employee employee) =>
        employee.FirstName + " " + employee.LastName;
}
```

Use the original mapping in memory **or** the generated expression in EF Core:

```csharp
var dto = EmployeeMapper.ToDto(employee);

var employees = await db.Employees
    .Select(EmployeeMapper.ToDtoExpression())
    .ToListAsync();
```

AlephMapper inlines the `FullName` helper into the generated expression, so EF Core receives the mapping logic rather than a call to an arbitrary C# method. The database provider still determines which expression nodes it can translate.

## One mapping, several capabilities

| Attribute | What it generates |
| --- | --- |
| `[Projectable]` | An `<MethodName>Expression(...)` factory for LINQ and EF Core. |
| `[Updatable]` | An overload that updates an existing destination object. |
| `[Adapt]` | Explicit map, projection, and optionally update methods for another compatible source/destination pair. |

### Update an existing object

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

var person = await db.People.FindAsync(id);
PersonMapper.Map(request, dest: person!); // Generated overload.
await db.SaveChangesAsync();
```

This reuses the handwritten assignments without replacing the tracked entity. Collection updates are opt-in; see [advanced usage](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md).

### Adapt a mapping to compatible types

```csharp
public static partial class PersonMapper
{
    [Adapt(typeof(Employee), typeof(EmployeeDto), Name = "ToEmployeeDto")]
    public static PersonDto ToPersonDto(Person person) => new()
    {
        Id = person.Id,
        Name = person.Name
    };
}

var employeeDto = PersonMapper.ToEmployeeDto(employee);
var query = db.Employees.Select(PersonMapper.ToEmployeeDtoExpression());
```

`[Adapt]` generates only the explicitly requested compatible pairs; it does not discover mappings by convention. See the [adaptation guide](https://github.com/Raffinert/AlephMapper/blob/main/docs/Adapt-Attribute.md).

## Compose mappings and predicates

Supported expression-bodied helpers and nested mappings can be inlined at compile time:

```csharp
public static partial class OrderMapper
{
    [Projectable]
    public static OrderDto ToDto(Order order) => new()
    {
        Id = order.Id,
        Lines = order.Lines.Select(ToLineDto).ToList()
    };

    private static OrderLineDto ToLineDto(OrderLine line) => new()
    {
        ProductId = line.ProductId,
        Quantity = line.Quantity
    };
}

var orders = await db.Orders
    .Select(OrderMapper.ToDtoExpression())
    .ToListAsync();
```

A `[Projectable]` method returning `bool` also generates an `Expression<Func<T, bool>>` factory for `Where`. AlephMapper expands **statically known** composition during compilation; for dynamic runtime composition, use an expression-building library such as [Raffinert.Expressions](https://github.com/Raffinert/Expressions).

## Modern C# support

AlephMapper supports compatible C# `switch` expressions, collection expressions, and C# 14 instance extension methods and getter-only expression properties.

Collection expressions such as `[]`, `[a, b]` and `[.. order.Lines.Select(ToLineDto)]` are not allowed in expression trees, so generated expressions rewrite them into array or list creations and `Enumerable.Concat`/`ToList`/`ToArray` calls, based on the target type (arrays, `List<T>`, `IEnumerable<T>`/`IReadOnlyList<T>`/`IList<T>`-style interfaces, and concrete collections with an `IEnumerable<T>` constructor or collection initializer).

Named arguments, such as `new OrderDto(Id: order.Id, Name: order.Name)`, are rewritten into positional arguments in generated expressions for the same reason.

For example:

```csharp
public static partial class OrderExtensions
{
    extension(Order order)
    {
        [Projectable]
        public decimal AmountWithTax => order.Amount * 1.25m;
    }
}

var amounts = db.Orders
    .Select(OrderExtensions.AmountWithTaxExpression());
```

C# 14 extension methods support projections, updates, and adaptations. Extension properties support projections only.

`switch` lowering can re-evaluate an input or inlined arguments; use side-effect-free expressions. Not every pattern or generated expression is supported by every provider. Check the [extension-member compatibility matrix](https://github.com/Raffinert/AlephMapper/blob/main/docs/extension-members-compatibility-matrix.md) and [switch-pattern support matrix](https://github.com/Raffinert/AlephMapper/blob/main/docs/switch-parity-matrix.md).

## Null handling

**Important:** `NullConditionalRewrite.Ignore` is the default for generated expressions, so it removes `?.`. To preserve null-conditional behavior in projections, opt into rewriting:

```csharp
[Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite)]
public static partial class PersonMapper
{
    public static PersonDto ToDto(Person person) => new()
    {
        City = person.Address?.City
    };
}
```

This preserves the null check in the generated expression. The original mapping method continues to follow ordinary C# semantics. See [advanced usage](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md) for the null policies and their limits.

## How it compares

These libraries overlap, but start from different places. The main question is what you want to write by hand.

| Library | You write | EF Core projection | Update an existing object |
| --- | --- | --- | --- |
| **AlephMapper** | The mapping, as an ordinary C# method | Generated from that method; pass it to `Select` | `[Updatable]` generates an overload from the same method |
| [Mapperly](https://github.com/riok/mapperly) | A partial method declaration, plus configuration where members differ | Generated `IQueryable<T>` or `Expression<Func<...>>` mapping; can inline expression-bodied custom methods | Yes, through a separately declared method |
| [Facet](https://github.com/Tim-Maes/Facet) | An attribute that selects members; the DTO itself is generated | Generated `Projection` expression | Yes, through extension packages |
| [Projectables](https://github.com/EFNext/EntityFrameworkCore.Projectables) | Computed properties, methods, and constructors | Calls inside a query are expanded at runtime after `UseProjectables()` | Not a documented feature |
| [ExpressiveSharp](https://github.com/EFNext/ExpressiveSharp) | Computed members and queries in modern C# | Members are expanded at runtime, with EF Core integration available | Not a documented feature |

**Choose AlephMapper** when you want to keep explicit mapping code and reuse it for projections and updates.

**Choose something else** when:

- **You want members matched by name.** Mapperly does this and reports members it could not map. AlephMapper maps only what you assign and does not warn about a forgotten DTO property.
- **You do not want to write DTOs.** Facet generates them from your domain model.
- **You want to call computed members directly inside any query.** Projectables and its successor ExpressiveSharp do this. With AlephMapper, you pass a generated expression to the query explicitly.

Compared with each project's public documentation in December 2026. Corrections are welcome as [issues](https://github.com/Raffinert/AlephMapper/issues).

## AI agent skill

Use the portable skill to help coding agents apply the correct generated APIs and expansion rules:

```shell
npx skills add Raffinert/AlephMapper --skill alephmapper
```

The skill is stored in [`.agents/skills/alephmapper/`](https://github.com/Raffinert/AlephMapper/tree/main/.agents/skills/alephmapper/).

## Documentation

- [Installation, compiler compatibility, and package references](https://github.com/Raffinert/AlephMapper/blob/main/docs/installation-and-compatibility.md)
- [Generated API reference and runnable examples](https://github.com/Raffinert/AlephMapper/blob/main/docs/generated-api-reference.md)
- [Diagnostic catalog](https://github.com/Raffinert/AlephMapper/blob/main/docs/diagnostics.md)
- [Advanced usage, null handling, and troubleshooting](https://github.com/Raffinert/AlephMapper/blob/main/docs/advanced-usage.md)
- [`[Adapt]` reference](https://github.com/Raffinert/AlephMapper/blob/main/docs/Adapt-Attribute.md)
- [C# 14 extension-member compatibility](https://github.com/Raffinert/AlephMapper/blob/main/docs/extension-members-compatibility-matrix.md)
- [Switch-pattern support and evaluation semantics](https://github.com/Raffinert/AlephMapper/blob/main/docs/switch-parity-matrix.md)
- [Sample application](https://github.com/Raffinert/AlephMapper/tree/main/examples/SampleApp)
- [Contributing and architecture](https://github.com/Raffinert/AlephMapper/blob/main/CONTRIBUTING.md)
- [Releasing and support](https://github.com/Raffinert/AlephMapper/blob/main/docs/releasing-and-support.md)

AlephMapper is [MIT licensed](https://github.com/Raffinert/AlephMapper/blob/main/LICENSE). Thanks to the [contributors](https://github.com/Raffinert/AlephMapper/graphs/contributors). See also our [statement on Russia's war against Ukraine](https://github.com/Raffinert/AlephMapper/blob/main/docs/terms-of-use.md). [Feedback and issues](https://github.com/Raffinert/AlephMapper/issues) are welcome.
