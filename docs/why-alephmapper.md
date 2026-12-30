# Why AlephMapper: one mapping, four approaches

Reusing a handwritten mapping in EF Core usually goes through the same stages. Each one fixes the previous problem and introduces another:

| Approach | What it fixes | What remains |
| --- | --- | --- |
| [1. `Include` and a method call in `Select`](#step-1-call-the-mapping-inside-select) | – | Unneeded columns, and wrong data when an `Include` is forgotten |
| [2. Handwritten expression](#step-2-optimize-it-with-a-handwritten-expression) | Efficient SQL | Two copies of the mapping, one fully expanded |
| [3. Expression compiled for in-memory use](#step-3-keep-only-the-expression-and-compile-it) | One copy | Opaque stack traces, full expansion, logic repeated between expressions |
| [4. AlephMapper](#step-4-let-alephmapper-write-the-expression) | All of the above | The [limits of the generator](#limits) |

## Step 1: call the mapping inside `Select`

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

## Step 2: optimize it with a handwritten expression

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

## Step 3: keep only the expression and compile it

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

## Step 4: let AlephMapper write the expression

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

## Limits

- The database provider still decides which generated expression nodes it can translate. Check the SQL for queries that matter.
- In projections, `?.` becomes a null check that repeats the receiver, so a receiver that calls your own method, such as `GetAddress()?.City`, is not supported by default. LINQ queries such as `order.Lines.FirstOrDefault()?.Name` are. For member paths, mappings that return `bool` drop `?.` instead. See [null-conditional expressions](advanced-usage.md#null-conditional-expressions).
- Not every `switch` pattern is supported; see the [switch-pattern matrix](switch-parity-matrix.md).
- AlephMapper does not warn about a DTO property you forgot to assign.

For the attributes and generated signatures, continue with the [generated API reference](generated-api-reference.md).
