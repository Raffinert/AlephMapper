# Explicit Adapt and troubleshooting

## Reuse an existing mapping as an explicit template

`[Adapt]` belongs on a mapping method and declares a specific compatible source/destination pair. It does **not** search for compatible classes automatically.

~~~csharp
using AlephMapper;

public static partial class PersonMapper
{
    [Adapt(
        typeof(Employee),
        typeof(EmployeeDto),
        Name = "MapEmployee",
        Generate = AdaptGeneration.Map | AdaptGeneration.Expression)]
    public static PersonDto MapPerson(Person source) => new()
    {
        Id = source.Id,
        Name = source.FirstName + " " + source.LastName
    };
}

// Generated when the adapted members/types are compatible:
var one = PersonMapper.MapEmployee(employee);
var rows = await db.Employees
    .Select(PersonMapper.MapEmployee())
    .ToListAsync();
~~~

C# 14 instance extension methods can also declare `[Adapt]`. The generated
map, projection, and optional update are static methods of the outer partial class;
the extension receiver is substituted with the requested adapted source type.
Computed extension properties are projection-only. C# 14 requires Roslyn 5.0+.

Here `Employee` and `EmployeeDto` must expose the members actually used by the template, with compatible construction and assignments. `Name` is the exact name of every generated method (before 0.10.0, the expression had an extra `Expression` suffix) and is mandatory when `Generate` includes `Expression`. Default flags are `Map | Expression`; explicitly add `Update` when wanted. Extra mapping parameters are preserved; check generated factory signatures. Adaptation of generic mapping methods is unsupported (`AM0018`). See repository `docs/Adapt-Attribute.md` for detailed validation constraints.

## Diagnostic-led troubleshooting

| Symptom | First things to check |
|---|---|
| Missing generated companion | `partial` mapper class, record, or struct; for a nested classic mapper, `partial` on every enclosing type (`AM0021`); classic `static` method with a source parameter and a body that can be one expression (`=> expression`, or a block with only unchanged variables, `if` that ends with `return`/`throw`, and a final `return`) (`AM0025` when the method itself is marked) or supported C# 14 instance extension member; appropriate attributes, source receiver, installed analyzer and compiler compatibility |
| Generated query fails EF translation | Inspect `MapExpression()`'s generated expression; verify provider support. This is distinct from C# compilation. |
| Missing adapted member | `AM0005`–`AM0015`: inspect explicitly requested types, accessed source-member paths, destination writable members, constructor compatibility, generated name/signature conflicts and `Name` requirements |
| Helper recursion or unsupported conditional receiver | `AM0002`, `AM0003`, `AM0013` for circular composition; `AM0016` for unsafe null-conditional receiver; `AM0017` for unsupported null-conditional policy |
| Helper stays a call and EF reads too many columns | `AM0028`: the helper has a loop or changes variables, is in another project, or uses private members of its class; rewrite its body as one expression, or pass only the needed values. If the call is intended, add `[NotInlined(SuppressFullLoadWarning = true)]` to the helper (0.12.0 and later) |
| EF loads a whole entity for one property | `AM0029`: the property is calculated in C# and is `virtual`, reads a private field that no accessible property returns, caches its value, uses instance methods, or has an unsupported body; change the getter or write the calculation in the mapping. If loading the entity is intended, add `[NotInlined(SuppressFullLoadWarning = true)]` to the property (0.12.0 and later) |
| Mapping uses a `file` type | `AM0026`: declare the type `internal` |
| Expression is missing, but the update overload exists | `AM0027`: the mapping or an inlined helper uses syntax that expression trees do not support, such as ranges, `with`, `out var`, tuples or `["key"] = value`; rewrite that part |
| Generated member names collide | For `AM0022`, inspect declared mapper members and other generated companions; for adapted names also inspect `AM0009`. Do not invent fallback suffixes |

## Inspect generated files

In the consuming project's `.csproj`, temporarily enable:

~~~xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
  <CompilerGeneratedFilesOutputPath>$(BaseIntermediateOutputPath)Generated</CompilerGeneratedFilesOutputPath>
</PropertyGroup>
~~~

Read the actual emitted C# to confirm inlining, argument capture, nullable behavior, adaptation, and destination updates. Avoid treating the source generator as a runtime service; generated mappings compile into the consuming application.
