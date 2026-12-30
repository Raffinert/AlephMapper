# Updating existing objects and null semantics

## Updatable companion

Annotate an expression-bodied mapping to generate an overload accepting the destination as a final argument.

~~~csharp
using AlephMapper;

public static partial class CustomerMapper
{
    [Updatable]
    public static Customer Map(CustomerUpdateDto source) => new()
    {
        FirstName = source.FirstName,
        LastName = source.LastName
    };
}

var existing = await db.Customers.FindAsync(id);
if (existing is null) return;

CustomerMapper.Map(request, existing); // generated update overload; preserves root instance
await db.SaveChangesAsync();
~~~

Use positional arguments: the current generator calls its destination parameter `dest`. The original one-argument `Map(request)` still creates a mapped value. Review nested reference and null semantics in the generated code; this is **not** EF `ExecuteUpdate`, a bulk SQL update, or an automatic patch engine.

C# 14 instance extension methods also support `[Updatable]` (Roslyn 5.0+).
The generated static overload treats the extension receiver as the source and
uses `dest` as its final parameter. Getter-only extension properties remain
projection-only.

Nested objects built with an object initializer are updated in place (created when `null`, members resolved including inherited ones). Nested objects with constructor arguments or `init`-only members, and struct members, are assigned as a whole. A root `cond ? new() { ... } : null` returns the existing `dest` unchanged when the condition yields no value. A root creation with constructor arguments or `init`-only members gets no update overload and reports `AM0023`.

Collections are skipped by default. Opt into `[Updatable(CollectionProperties = CollectionPropertiesPolicy.Update)]` only if collection mutation is genuinely required. Test tracked EF relationships and side effects before enabling it. Updating a non-nullable value-type destination produces diagnostic `AM0001` rather than useful update-in-place semantics.

## Null conditional policy for generated expressions

| `NullConditionalRewrite` | Generated expression behavior |
|---|---|
| `Ignore` | Removes `?.`; `source.Address?.City` becomes member access `source.Address.City`. Where the code needs a nullable value type, a cast keeps it: `(int?)source.Address.Number ?? -1`. The expression throws for a missing object when run in memory. Default before 0.10.0. |
| `Auto` (default) | `Ignore` for member paths when the mapping returns `bool` (a predicate for `Where`), otherwise `Rewrite`. Calls and counts, such as `source.Items?.Any()`, keep the null check. EF Core removes the check before the `Count` and `HasValue` properties and returns `0` or `false`, so in mappings used in queries write `a?.Items.Count()` instead of `a?.Items.Count`. |
| `Rewrite` | Emits explicit null checks, preserving the intended conditional semantics where supported. |
| `None` | Refuses unsupported `?.` expression generation with `AM0017` rather than emitting invalid expression trees. |

Use `[Projectable(NullConditionalRewrite = NullConditionalRewrite.Ignore)]` at the method or class only when removing the null check is intended. `[Adapt]` has its own setting: with `Auto`, the expression follows the rule above and the generated mapping method keeps `?.`; any other value applies to both. This setting affects generated expression behavior, not the original handwritten C# method.

For nullable extension mapping, the safe idiom is a stable receiver such as `person.Address?.ToDto()` with `Rewrite`. It is not interchangeable with calling `MapAddress(person.Address)`. LINQ queries such as `order.Lines.FirstOrDefault()?.ToDto()` are also supported; in memory they are evaluated twice. A receiver like `GetAddress()?.ToDto()` may be evaluated multiple times by a rewrite; AlephMapper skips unsafe expression generation with `AM0016`.

Do not introduce `?.` indiscriminately. Inspect generated source and test both null and non-null inputs.
