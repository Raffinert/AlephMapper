# Projectable mapping and EF Core projections

Use these patterns only when they match the installed AlephMapper version. The original mapping remains callable C#; the generated `<MethodName>Expression` is the projection factory. `[Projectable(Name = "{0}Projection")]` on a class or method sets another name, where `{0}` is the name of the mapping (0.10.0 and later). Version 0.10.1 and later also replace `{1}` with the source type and `{2}` with the result type, and accept the named forms `{Name}`, `{Source}` and `{Destination}`: `[Projectable(Name = "{Name}{Source}Expression")]` on a class gives overloads such as `ToDto(Person)` and `ToDto(Order)` different names, which avoids `AM0022`. A name on a class must contain a placeholder.

## One mapping, two consumption modes

~~~csharp
using AlephMapper;

public static partial class CustomerMapper
{
    [Projectable(NullConditionalRewrite = NullConditionalRewrite.Rewrite)]
    public static CustomerDto ToDto(Customer customer, int currentYear) => new()
    {
        Id = customer.Id,
        DisplayName = FormatName(customer),
        YearsActive = currentYear - customer.StartYear,
        City = customer.Address?.City
    };

    private static string FormatName(Customer customer) =>
        customer.FirstName + " " + customer.LastName;
}

var one = CustomerMapper.ToDto(customer, currentYear); // executes handwritten method
var rows = await db.Customers
    .Select(CustomerMapper.ToDtoExpression(currentYear)) // generated factory
    .ToListAsync();
~~~

`ToDtoExpression(currentYear)` returns an `Expression<Func<Customer, CustomerDto>>`. The first mapping parameter is the source of the lambda; subsequent mapping parameters are bound through the generated factory. Supported expression-bodied helper invocations are inlined into the expression; this does not turn arbitrary CLR calls into translatable SQL. Keep mapped members and results consistent with real consumer model types.

## Predicates are projectable too

~~~csharp
public static partial class CustomerRules
{
    [Projectable]
    public static bool IsActive(Customer customer) => customer.IsActive;
}

var active = await db.Customers
    .Where(CustomerRules.IsActiveExpression())
    .ToListAsync();
~~~

This is useful for statically known business rules. Do not use it as a substitute for a dynamic runtime predicate builder when the condition's structure must change based on runtime input.

## Inlining and collection mappings

- Static helpers whose body can be one expression, calculated properties of entities (`Total => Price * Quantity`), traditional `this` extension methods, and C# 14 extension-block instance methods/getter-only properties can be inlined (C# 14 requires Roslyn 5.0+).
- `[NotInlined]` on a method or calculated property (0.12.0 and later) keeps it as a call, so EF Core runs it in memory in the final `Select`. Do not add it by default, and not merely because the provider cannot translate the body: EF Core runs such code in memory in the final `Select` anyway and reads only the needed columns. Use it when SQL gives another result than C# (letter case, comparison, rounding), when a LINQ query over a collection inside the helper makes EF Core throw, or when inlining repeats a subquery passed as an argument. A call that receives a whole entity loads all its columns and reports `AM0028`/`AM0029`, and its navigations stay empty without `Include`; prefer passing only the needed values, and set `SuppressFullLoadWarning = true` only when loading the entity is intended.
- `source.Addresses.Select(AddressMapper.ToDto).ToList()` and the collection-expression form `[.. source.Addresses.Select(AddressMapper.ToDto)]` are available composition patterns when the mapper helper is suitable for inlining (collection expressions are rewritten into array/list creations and `Enumerable` calls); inspect generated output and execute a provider test.
- Named arguments, including out-of-order ones, are supported in projections; generated expressions pass them by position and make omitted optional arguments of the same call explicit. Before C# 14, omitted optional arguments are made explicit in calls without named arguments too.
- Never assume arbitrary methods, unsupported extension-member forms (such as generic members), recursion, or unsupported C# syntax can be represented in an expression tree. See the [extension compatibility matrix](https://github.com/Raffinert/AlephMapper/blob/main/docs/extension-members-compatibility-matrix.md).
- `throw` in a mapping (`_ => throw ...`, `if (x == null) throw ...`) works in `Select`, where EF Core runs it in memory for the affected row, but not in `Where`.
- Do not rely on `Include` to repair a projection: verify navigation translation against the chosen EF Core provider.
- Validate observed rows and meaningful SQL behavior with SQLite/SQL Server tests, not just `IEnumerable` tests.
