## Unshipped

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
AM0001 | AlephMapper | Warning | Updatable method has a value-type return.
AM0002 | AlephMapper | Warning | Projectable method has circular references.
AM0003 | AlephMapper | Warning | Updatable method has circular references.
AM0004 | AlephMapper | Error | Source generator crashed.
AM0005 | AlephMapper | Error | Adaptation has an invalid source or destination type.
AM0006 | AlephMapper | Error | Adaptation source member is missing.
AM0007 | AlephMapper | Error | Adaptation destination member is missing or not writable.
AM0008 | AlephMapper | Error | Adaptation has an incompatible type.
AM0009 | AlephMapper | Error | Adapted generated member conflicts with an existing member.
AM0010 | AlephMapper | Warning | Adaptation uses unsupported syntax.
AM0011 | AlephMapper | Error | Adaptation expression generation has no name.
AM0012 | AlephMapper | Error | Adaptation duplicates an explicit type pair.
AM0013 | AlephMapper | Warning | Adaptation has a circular helper reference.
AM0014 | AlephMapper | Error | Adaptation uses an open generic type.
AM0015 | AlephMapper | Error | Adapted generated member fails Roslyn rebinding.
AM0016 | AlephMapper | Warning | Null-conditional receiver cannot be safely rewritten.
AM0017 | AlephMapper | Warning | Null-conditional access is unsupported in expression trees.
AM0018 | AlephMapper | Warning | Adaptation of generic mapping methods is unsupported.
AM0019 | AlephMapper | Warning | Switch expression cannot be lowered without changing semantics.

AM0020 | AlephMapper | Warning | Extension member cannot generate companions; diagnostic supplies the unsupported reason.
AM0021 | AlephMapper | Warning | Mapper must be a static partial class with partial class enclosing types.
AM0022 | AlephMapper | Warning | Generated companion signature conflicts with another member.
AM0023 | AlephMapper | Warning | Mapping cannot update an existing destination in place.
AM0024 | AlephMapper | Error | Requested name of a generated member is not valid.
AM0025 | AlephMapper | Warning | Marked method has no source parameter, is async, or has a body that cannot be one expression.
AM0026 | AlephMapper | Warning | Mapping uses a file-local type that the generated file cannot use.
AM0027 | AlephMapper | Warning | Mapping contains syntax that an expression tree does not support.
AM0028 | AlephMapper | Warning | Expression calls a helper with a whole source object, because the helper is not inlined.
AM0029 | AlephMapper | Warning | Expression reads a calculated property of the source that is not inlined.
