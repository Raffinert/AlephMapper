#nullable enable

using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;

namespace AlephMapper.SyntaxRewriters;

/// <summary>The kind of member that receives the inlined body.</summary>
internal enum GenerationTarget
{
    /// <summary>An expression tree, which supports only a part of C#.</summary>
    Expression,

    /// <summary>An ordinary C# method that returns a new object.</summary>
    Method,

    /// <summary>The assignments of an ordinary C# method that updates an existing object.</summary>
    Update
}

/// <summary>Settings of a single expansion tree. They come from the outer mapping and apply to every inlined helper.</summary>
internal sealed class InliningOptions(
    GenerationTarget target,
    NullConditionalRewrite nullPolicy,
    NullablePolicy nullablePolicy)
{
    public GenerationTarget Target { get; } = target;
    public NullConditionalRewrite NullPolicy { get; } = nullPolicy;
    public NullablePolicy NullablePolicy { get; } = nullablePolicy;

    /// <summary>The source parameter of an adapted template and the type that replaces its declared type.</summary>
    public (IParameterSymbol Parameter, INamedTypeSymbol Type)? AdaptedSource { get; set; }
}
