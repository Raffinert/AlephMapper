# Diagnostic catalog

These are the diagnostic IDs declared by the current generator in [`DiagnosticDescriptors.cs`](../source/Diagnostics/DiagnosticDescriptors.cs). Severity is the default; a consuming project can change it. Locations normally point to the marked mapping/member or the offending syntax. Some validation failures point to the `[Adapt]` declaration; [AM0004](#am0004) can have no source location. A warning suppressed by compiler configuration still leaves any skipped companion absent. Correct the cause before calling a missing generated member.

## AM0001

**Updatable method with value type return type · Warning.** `[Updatable]` on a mapping returning a value type, including `Nullable<T>` such as `Point?`, cannot update the caller's value by reference. For example, `[Updatable] static int Map(Source s) => s.Number;` has no update companion. Use the handwritten map as a value-returning operation, or return a reference-type destination. The ordinary method remains.

## AM0002

**Projectable method generation skipped due to circular references · Warning.** A projection/helper expansion cycle, such as `A(s) => B(s)` and `B(s) => A(s)`, cannot be inlined. Break the cycle or write a finite expression body. The expression companion is omitted; the handwritten method still has its ordinary C# behavior.

## AM0003

**Updatable method generation skipped due to circular references · Warning.** An update mapping's helper expansion cycles. Replace `Map(s) => Helper(s)` where `Helper` calls `Map` with a finite object initializer such as `Map(s) => new() { Name = s.Name }`, then rebuild. The update overload is omitted.

## AM0004

**Generator crash · Error.** An unexpected generator exception escaped analysis or emission. Reduce the mapper to a minimal reproducer and [open a bug report](https://github.com/Raffinert/AlephMapper/issues/new?labels=bug&title=Generator%20crash:%20AM0004) with the full diagnostic, SDK/compiler version, and source. There is no reliable generated companion from the failed callback. This is an implementation defect, not an invitation to suppress the error.

## AM0005

**Invalid adapted source or destination type · Error.** The adapted source and destination are both identical to the template's original pair, so the adaptation would duplicate the original mapping. Choose a different source or destination type, for example `[Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]`. Open generic types are reported separately as [AM0014](#am0014). The requested adaptation is omitted.

## AM0006

**Required adapted source member is missing · Error.** The template reads a source path that the adapted source lacks, such as `person.Address.City` when `Employee` has no `Address`. Add a compatible member or choose an adapted source with that path. The requested adaptation is omitted.

## AM0007

**Required adapted destination member is missing or not writable · Error.** The template assigns a destination member absent or read-only on the adapted destination. Add a writable corresponding member, for example `public string Name { get; set; } = "";`, or adapt to a compatible destination. The requested adaptation is omitted.

## AM0008

**Adapted expression or assignment has an incompatible type · Error.** A substituted source expression cannot be assigned to the destination member, for example a `string` source member for an `int` destination member. Align types or use a separate explicit mapping. The requested adaptation is omitted.

## AM0009

**Generated adapted method name or signature conflicts · Error.** The chosen `Name` produces a member already present or generated. Give the adaptation a distinct name, for example `Name = "MapEmployee"`. The conflicting adaptation members are omitted.

## AM0010

**Template contains unsupported adaptation syntax · Warning.** The template uses syntax the structural adapter cannot safely rebind. For a destination change, use a recognized construction such as `Map(Source s) => new Destination { Name = s.Name };`, or write the adapted mapping explicitly. The requested adaptation is omitted.

## AM0011

**Expression generation requested without a generated name · Error.** `[Adapt(typeof(Employee), typeof(EmployeeDto))]` defaults to `Map | Expression`, which requires `Name`. Add `Name = "MapEmployee"`, or request only `Generate = AdaptGeneration.Map`. The requested adaptation is omitted.

## AM0012

**Duplicate adaptation for the same explicit type pair · Error.** Two `[Adapt]` declarations on one template specify the same source/destination pair. Keep one `[Adapt(typeof(Employee), typeof(EmployeeDto), Name = "MapEmployee")]` declaration per pair; change its `Generate` flags if more companions are needed. The duplicate adaptation is omitted.

## AM0013

**Circular helper reference prevents adaptation · Warning.** The adapted template expands through a recursive helper chain. Break `A(s) => B(s)` / `B(s) => A(s)` or use a direct, finite expression such as `s.Name`. The affected adaptation is omitted.

## AM0014

**Adapted source or destination type is open generic · Error.** An argument such as `typeof(Box<>)` is not a concrete pair. Supply closed types such as `typeof(Box<Person>)`, where compatible. The adaptation is omitted.

## AM0015

**Generated adapted method fails Roslyn rebinding · Error.** After substitution, the proposed member fails compilation validation, for example when the adapted destination lacks the constructor used by `new Destination(value)`. For a constructor mismatch, the diagnostic points at the original `new ...` expression and names the adapted destination and rejected construction. Add a compatible constructor such as `EmployeeDto(string value)`, choose a compatible pair, or write an explicit mapping. The adaptation is omitted; report a minimal reproducer if the pair should be supported. It is also reported when a helper cannot be inlined, so its call would receive the adapted type, which it does not accept; give the helper a [supported body](advanced-usage.md#mapping-bodies) that does not use private members.

## AM0016

**Null-conditional receiver cannot be safely rewritten · Warning.** With `NullConditionalRewrite.Rewrite`, the default since 0.10.0 except for member paths in mappings that return `bool`, an unstable receiver such as `GetAddress()?.City` could be evaluated twice. Member paths, LINQ queries such as `items.FirstOrDefault()?.Name`, and calls to `string` and `Math` methods are supported, but your own methods, indexers and object creation are not, including inside the lambdas of a query. Use a member path, or give the method a body that AlephMapper can inline. `NullConditionalRewrite.Ignore` generates the companion without the null check. The affected expression/adapted companion is omitted.

## AM0017

**Null-conditional access is unsupported in expression trees · Warning.** `NullConditionalRewrite.None` preserves `?.` in a requested expression tree. Choose `NullConditionalRewrite.Rewrite` for a stable receiver, or deliberately choose `Ignore` only when dereferencing is safe. The affected expression companion is omitted.

## AM0018

**Adaptation of generic mapping methods is unsupported · Warning.** `[Adapt]` on `Map<T>(T source)` is not structurally adapted. Use the generic `[Projectable]` or `[Updatable]` companion directly, or write a closed non-generic template. Adapted companions are omitted; other requested companions may still be generated.

## AM0019

**Switch expression cannot be lowered without changing semantics · Warning.** An unsupported pattern, or a switch that does not handle every value, cannot safely become an expression tree. Add a final arm, such as `_ => fallback` or `_ => throw ...`, and consult the [switch matrix](switch-parity-matrix.md). The affected projection or adapted map/expression is omitted. An update-only adaptation can retain an ordinary C# switch.

## AM0020

**Extension member cannot generate companions · Warning.** The diagnostic message gives the specific reason, such as an unsupported extension shape, inaccessible dependency, or conflicting generated factory. Use a supported instance extension method or getter-only property, for example `extension(Person p) { [Projectable] public string Label => p.Name; }`, in a partial outer class; see the [extension matrix](extension-members-compatibility-matrix.md). The affected extension companion is omitted.

## AM0021

**Mapper declaration cannot contain generated companions · Warning.** The mapper declaration is ineligible, typically because the mapper or one of its enclosing types is not a `partial` class, record, or struct. Add `partial` to each of them. It is also reported for an attribute on an instance method; mapping methods must be `static`. A mapper with the `file` modifier is reported too, because no other file, including the generated one, can extend it; declare it `internal`. Its companions are omitted. C# 14 extension-member declaration failures report [AM0020](#am0020) instead.

## AM0022

**Generated companion conflicts with another member · Warning.** A requested classic projection/update signature already exists, such as a handwritten `MapExpression()` beside `[Projectable] Map(...)`, or the expression of another overload: `ToDto(Person)` and `ToDto(Order)` both need `ToDtoExpression()`. For overloads, set `[Projectable(Name = "{Name}{Source}Expression")]` on the class to add the source type to each name (see [expression names](advanced-usage.md#expression-names)). Otherwise, rename the existing method or mapping, or set another `Name`, so each signature is unique. The conflicting companion is omitted.

## AM0023

**Mapping cannot update an existing destination in place · Warning.** The update overload would have to set state that only exists at construction time, or replay an initializer that is not idempotent on an existing instance. The message names the reason: constructor arguments on the root creation (`new Target(id) { ... }`), an assigned `init`-only or read-only root member, a member that exists only on a derived type the mapping creates (`Animal Map(...) => new Dog { Barks = ... }`), or a nested collection initializer without `new` (`Tags = { ... }`) under `CollectionPropertiesPolicy.Update`. A name in `[Updatable(Ignore = ...)]` on a method that the mapping does not set is reported too. Make the members settable or add them to [`Ignore`](advanced-usage.md#members-that-an-update-must-not-change), move constructor state into the initializer, or keep only the regular mapping. The update overload is omitted; the regular mapping and other companions are unaffected. Nested objects with construction-only state do not report this diagnostic — they are replaced with the mapped instance (see [advanced usage](advanced-usage.md#updating-existing-objects)).

## AM0024

**Generated member name is not valid · Error.** The `Name` in `[Projectable]` or `[Adapt]`, after its [placeholders](advanced-usage.md#expression-names) are replaced with the names of the mapping and its types, is not a C# identifier, is a keyword, or is the name of the containing type. A mistake in the placeholder, such as `{3}Projection`, is reported too. The companion is omitted.

It is also reported when the `Name` in `[Projectable]` on a class contains no placeholder, because every mapping would get the same name. The expressions then keep their default names.

## AM0025

**Method cannot be used as a mapping · Warning.** `[Projectable]`, `[Updatable]` or `[Adapt]` marks a static method that has no source parameter, is `async`, or has a [body](advanced-usage.md#mapping-bodies) that cannot be written as one expression, for example `{ var dto = new PersonDto(); dto.Name = person.Name; return dto; }` or a loop. Write the body as `=> expression`, or use only variables that are not changed, `if` statements that end with `return` or `throw`, and a final `return`. It is also reported for a variable that is used more than once although its value cannot be calculated again, such as `var id = Guid.NewGuid();`, or whose value is [too large](advanced-usage.md#nested-and-extension-method-inlining). Load the data of an `async` method first and map it with a separate method. No companions are generated for the method; other mappings are not affected. An attribute on the class skips methods with other bodies without this warning, because a mapper can contain ordinary methods too.

## AM0026

**Generated code cannot use a member · Warning.** The mapping uses a type with the `file` modifier, for example it calls a method of a `file static class` that cannot be inlined. The generated code is in another file, so it cannot name that type, and the companion is skipped. Declare the type `internal`.

In 0.10.2 and earlier, this ID was also reported for a helper that uses a private member of its class. Such a helper now stays a call, see [AM0028](#am0028).

## AM0027

**Syntax is not supported in expression trees · Warning.** The mapping, or a helper that is inlined into it, uses C# that is valid in a method but that the compiler rejects in an expression tree. The warning points at the code and names the syntax. The expression is omitted; the update overload and an adapted `Map` method are still generated, because they are ordinary methods.

| Syntax | Use instead |
| --- | --- |
| `text[..5]`, `items[^1]` | `text.Substring(0, 5)`, `items[items.Count - 1]` |
| `size with { Width = 2 }` | `new Size { Width = 2, Height = size.Height }` |
| `new() { ["key"] = value }` | `new() { { "key", value } }` |
| `int.TryParse(text, out var number)` | a call to a method of an ordinary class, which stays in the expression as a call |
| `(a, b)` | a named type |
| `string.Join(",", a, b)` with `params ReadOnlySpan<string>` | `string.Join(",", new[] { a, b })` |
| lambda with `{ }`, `async` lambda, `delegate { }` | `x => expression` |

Assignments (`=`, `++`, `??=`), `dynamic` operations, `>>>`, spans and other ref structs, `stackalloc`, interpolated string handlers, members that return by reference, and initializers of multidimensional arrays are not supported either. Patterns are reported as [AM0019](#am0019), and `?.` as [AM0017](#am0017).

## AM0028

**Helper that receives a whole object is not inlined · Warning.** The generated expression contains a call such as `Settings.From(token)`, and `token` is an object of the query. EF Core cannot see which members the helper reads, so it loads all columns of `token`, including those that you did not intend to read, and it cannot translate the call in `Where`. The expression is still generated.

A helper is not inlined when it is marked with [`[NotInlined]`](advanced-usage.md#members-that-must-not-be-inlined), has a [body](advanced-usage.md#mapping-bodies) that cannot be one expression, belongs to another project, or uses private members of its class. Change the body and make the members `internal`, or pass only the values that it needs, such as `Settings.From(token.Paused)`. If reading the whole object is intended, or the expression is not used in a database query, set `[NotInlined(SuppressFullLoadWarning = true)]` on the helper, which turns off the warning for all its calls, or suppress the warning for one mapping.

## AM0029

**Calculated property is not inlined · Warning.** The generated expression reads a property such as `invoice.Title`, whose getter calculates the value in C#. EF Core does not know it, so it loads the whole `Invoice` to call the getter, without related objects that the query does not include, and it cannot translate the property in `Where`. The expression is still generated.

AlephMapper normally [replaces such a property with its body](advanced-usage.md#calculated-properties). It does not do that when the property is marked with [`[NotInlined]`](advanced-usage.md#members-that-must-not-be-inlined), is `virtual`, calls an instance method of its class, uses a private member that no accessible property returns, [caches the value in a field](advanced-usage.md#properties-that-read-a-field), refers to itself, belongs to a generic type, or has a body with a loop or other unsupported code, or one that is [too large](advanced-usage.md#nested-and-extension-method-inlining). Change the getter, for example to read `Images` instead of `_images`, or write the calculation in the mapping. If the property is mapped with `HasField`, loading the object is intended, or the expression is not used in a database query, set `[NotInlined(SuppressFullLoadWarning = true)]` on the property, or suppress the warning for one mapping.

The source of truth for diagnostic IDs is the descriptor declaration plus [analyzer release tracking](../source/AnalyzerReleases.Unshipped.md). For API shapes and troubleshooting, see the [generated API reference](generated-api-reference.md) and [advanced usage](advanced-usage.md#troubleshooting).
