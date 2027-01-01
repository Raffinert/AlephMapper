#nullable enable

using System;

using Microsoft.CodeAnalysis;

namespace AlephMapper;

/// <summary>
/// Configures how null-conditional operators are handled
/// </summary>
[Embedded]
internal enum NullConditionalRewrite
{
    /// <summary>
    /// Don't rewrite null conditional operators.
    /// Usage of null conditional operators is thereby not allowed
    /// </summary>
    None,

    /// <summary>
    /// Ignore null-conditional operators in the generated expression tree
    /// </summary>
    /// <remarks>
    /// <c>(A?.B)</c> is rewritten as expression: <c>(A.B)</c>. Where the code needs a nullable value type, a cast keeps it: <c>(int?)A.B ?? 0</c>
    /// </remarks>
    Ignore,

    /// <summary>
    /// Translates null-conditional operators into explicit null checks
    /// </summary>
    /// <remarks>
    /// <c>(A?.B)</c> is rewritten as expression: <c>(A != null ? A.B : null)</c>
    /// </remarks>
    Rewrite,

    /// <summary>
    /// Uses <see cref="Rewrite"/>, except for member paths in a mapping that returns <see cref="bool"/>, which use <see cref="Ignore"/>
    /// </summary>
    /// <remarks>
    /// Predicates are meant for <c>Where</c>. For a path such as <c>A?.B?.C</c>, SQL already returns NULL when an
    /// object is missing, and an extra null check only complicates the query. Calls and collection counts, such as
    /// <c>A?.Items.Any()</c>, need the check to give the same result as C#.
    /// </remarks>
    Auto
}

/// <summary>
/// Supports <c>throw</c> in generated expressions, which an expression tree cannot contain. Not intended for other use.
/// </summary>
[Embedded]
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
internal static class ExpressionThrow
{
    /// <summary>
    /// Throws the exception. <paramref name="cause"/> makes the call depend on the current row, so a LINQ provider
    /// does not run it before the query.
    /// </summary>
    public static T Throw<T>(object? cause, Exception exception) => throw exception;
}

/// <summary>
/// Marks a class to generate projectable companion methods.
/// </summary>
[Embedded]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
internal sealed class ProjectableAttribute : Attribute
{
    /// <summary>
    /// Get or set how null-conditional operators are handled
    /// </summary>
    public NullConditionalRewrite NullConditionalRewrite { get; set; } = NullConditionalRewrite.Auto;

    /// <summary>
    /// Gets or sets the name of the generated expression method. <c>{0}</c> or <c>{Name}</c> is the name of the original
    /// member, <c>{1}</c> or <c>{Source}</c> is its source type, and <c>{2}</c> or <c>{Destination}</c> is its result type.
    /// Use <c>{0}</c> alone to generate an overload with the same name. A name set on a class must contain a placeholder.
    /// </summary>
    /// <remarks>
    /// The expressions of <c>ToDto(User)</c> and <c>ToDto(Order)</c> have no source parameter, so they need different
    /// names. <c>{0}{1}Expression</c> or <c>{Name}{Source}Expression</c> generates <c>ToDtoUserExpression()</c> and
    /// <c>ToDtoOrderExpression()</c>.
    /// </remarks>
    public string Name { get; set; } = "{0}Expression";
}

/// <summary>
/// Marks a class to generate update companion methods.
/// </summary>
[Embedded]
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false, Inherited = false)]
internal sealed class UpdatableAttribute : Attribute
{
    /// <summary>
    /// Gets or sets the policy for handling collection updates during mapping operations
    /// </summary>
    public CollectionPropertiesPolicy CollectionProperties { get; set; } = CollectionPropertiesPolicy.Skip;

    /// <summary>
    /// Gets or sets the names of the destination members that the mapping sets, but an update must not change, for
    /// example <c>new[] { nameof(Order.Id) }</c>. A destination that does not exist yet is created with all members.
    /// </summary>
    public string[] Ignore { get; set; } = new string[0];
}

/// <summary>
/// Defines which adapted companions are generated for an <see cref="AdaptAttribute"/> declaration.
/// </summary>
[Embedded]
[Flags]
internal enum AdaptGeneration
{
    /// <summary>
    /// Generate a regular mapping method.
    /// </summary>
    Map = 1,

    /// <summary>
    /// Generate an expression companion method.
    /// </summary>
    Expression = 2,

    /// <summary>
    /// Generate an overload that updates an existing destination instance.
    /// </summary>
    Update = 4
}

/// <summary>
/// Reuses a mapping method as a compile-time template for one explicitly specified source/destination pair.
/// </summary>
[Embedded]
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
internal sealed class AdaptAttribute : Attribute
{
    /// <summary>
    /// Initializes a new adaptation from the template method to the specified source and destination types.
    /// </summary>
    public AdaptAttribute(Type sourceType, Type destinationType)
    {
        SourceType = sourceType;
        DestinationType = destinationType;
    }

    /// <summary>
    /// Gets the adapted source type.
    /// </summary>
    public Type SourceType { get; }

    /// <summary>
    /// Gets the adapted destination type.
    /// </summary>
    public Type DestinationType { get; }

    /// <summary>
    /// Gets or sets the exact name of the generated methods, which are overloads of each other.
    /// <c>{0}</c> or <c>{Name}</c> is replaced with the name of the original method, <c>{1}</c> or <c>{Source}</c> and
    /// <c>{2}</c> or <c>{Destination}</c> with the names of the adapted types.
    /// Required when expression generation is requested.
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets which adapted companions are generated.
    /// </summary>
    public AdaptGeneration Generate { get; set; } = AdaptGeneration.Map | AdaptGeneration.Expression;

    /// <summary>
    /// Gets or sets how null-conditional operators are handled.
    /// </summary>
    /// <remarks>
    /// <c>NullConditionalRewrite.Auto</c> applies to the generated expression; the generated mapping method keeps
    /// the null-conditional operators. Any other value applies to both.
    /// </remarks>
    public NullConditionalRewrite NullConditionalRewrite { get; set; } = NullConditionalRewrite.Auto;
}

/// <summary>
/// Keeps calls of a method, or reads of a calculated property, in the generated code. Without the attribute, they are
/// replaced with the body of the member.
/// </summary>
/// <remarks>
/// A LINQ provider does not see what the member does. It runs the member in memory in the final <c>Select</c>, and cannot
/// translate it elsewhere, for example in <c>Where</c>. The expression of a member that also has
/// <see cref="ProjectableAttribute"/> is still generated.
/// </remarks>
[Embedded]
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
internal sealed class NotInlinedAttribute : Attribute
{
    /// <summary>
    /// Gets or sets whether <c>AM0028</c> and <c>AM0029</c> are not reported for the member. Set it when reading all
    /// columns of the object that the member receives is intended.
    /// </summary>
    public bool SuppressFullLoadWarning { get; set; }
}

/// <summary>
/// Defines the policy for handling collection updates during mapping operations
/// </summary>
[Embedded]
internal enum CollectionPropertiesPolicy
{
    /// <summary>
    /// Skip collection updates - collections will not be modified during mapping
    /// </summary>
    Skip,

    /// <summary>
    /// Update collections - the mapped collection value is assigned to the destination (the existing collection is replaced, not merged)
    /// </summary>
    Update
}
