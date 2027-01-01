#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>A call of a helper that stays in an expression and receives an object of the source.</summary>
internal sealed class OpaqueCallInfo(Location location, IMethodSymbol method, ITypeSymbol argumentType)
{
    public Location Location { get; } = location;
    public IMethodSymbol Method { get; } = method;
    public ITypeSymbol ArgumentType { get; } = argumentType;

    /// <summary>The name in the user's code. The members of an extension block belong to a type without a name.</summary>
    public string Name { get; } = GetName(method);

    public static string GetName(IMethodSymbol method) =>
        (RoslynCompatibility.IsExtensionType(method.ContainingType) ? method.ContainingType.ContainingType : method.ContainingType).Name +
        "." + (method.AssociatedSymbol ?? method).Name;
}

/// <summary>
/// Finds helpers that are not inlined although they receive a whole object, such as <c>Settings.From(token)</c>. A LINQ
/// provider does not see which members they read, so it silently loads all of them.
/// </summary>
internal sealed partial class InliningResolver
{
    public IEnumerable<OpaqueCallInfo> OpaqueCalls => _context.OpaqueCalls;
    public IReadOnlyList<(Location Location, string Reason)> IncompatibleCalls => _context.IncompatibleCalls;

    /// <summary>Leaves a call of a method whose body is not used.</summary>
    private SyntaxNode? KeepCall(InvocationExpressionSyntax node, IMethodSymbol method)
    {
        if (options.Target == GenerationTarget.Expression) FindOpaqueCalls(node, method);
        if (options.AdaptedSource is not null && IsHelper(method)) FindIncompatibleArguments(node, method, GetArguments(node, method));
        return base.VisitInvocationExpression(node);
    }

    private void FindOpaqueCalls(InvocationExpressionSyntax node, IMethodSymbol method)
    {
        if (IsHelper(method) && !InliningOptOut.SuppressesWarning(method))
        {
            foreach (var argument in GetArguments(node, method))
                if (TryAddOpaqueCall(node, method, argument)) break;
        }

        // A method group, such as Select(Settings.From), is called with every item.
        foreach (var argument in node.ArgumentList.Arguments)
        {
            if (argument.Expression is SimpleNameSyntax or MemberAccessExpressionSyntax &&
                ResolveMethodGroupSymbol(argument.Expression) is { Parameters.Length: > 0 } group &&
                IsHelper(group) && !InliningOptOut.SuppressesWarning(group) && IsSourceObject(group.Parameters[0].Type))
                _context.OpaqueCalls.Add(new OpaqueCallInfo(argument.Expression.GetLocation(), group, group.Parameters[0].Type));
        }
    }

    /// <summary>Checks a getter of an extension block that stays a call. The receiver of <c>?.</c> is before the operator.</summary>
    private void CheckKeptGetter(ExpressionSyntax node, IMethodSymbol getter, ExpressionSyntax receiver)
    {
        if (node is MemberBindingExpressionSyntax)
        {
            if (node.Parent is not ConditionalAccessExpressionSyntax access) return;
            receiver = access.Expression;
        }
        if (options.Target == GenerationTarget.Expression && !InliningOptOut.SuppressesWarning(getter)) TryAddOpaqueCall(node, getter, receiver);
        if (options.AdaptedSource is not null) FindIncompatibleArguments(node, getter, [receiver]);
    }

    private bool TryAddOpaqueCall(ExpressionSyntax node, IMethodSymbol method, ExpressionSyntax argument)
    {
        if (!CanQuerySemanticModel(argument) || !IsSourcePath(argument) || model.GetTypeInfo(argument).Type is not { } type || !IsSourceObject(type)) return false;
        _context.OpaqueCalls.Add(new OpaqueCallInfo(node.GetLocation(), method, type));
        return true;
    }

    /// <summary>Finds arguments that have another type in an adapted mapping. An inlined body does not need the original type.</summary>
    private void FindIncompatibleArguments(ExpressionSyntax node, IMethodSymbol method, IEnumerable<ExpressionSyntax> arguments)
    {
        // The compiler can choose other type arguments or another overload for the adapted type.
        if (method.IsGenericMethod || method.ContainingType.GetMembers(method.Name).Length > 1) return;
        foreach (var argument in arguments)
        {
            if (TryGetSourcePath(argument) is null || GetActualType(argument) is not { } actual ||
                model.GetTypeInfo(argument).ConvertedType is not { } expected ||
                model.Compilation.ClassifyConversion(actual, expected) is { IsImplicit: true }) continue;
            _context.IncompatibleCalls.Add((node.GetLocation(),
                $"the helper '{OpaqueCallInfo.GetName(method)}' is not inlined and does not accept '{actual.ToDisplayString()}'"));
            return;
        }
    }

    private static IEnumerable<ExpressionSyntax> GetArguments(InvocationExpressionSyntax node, IMethodSymbol method)
    {
        var arguments = node.ArgumentList.Arguments.Select(static argument => argument.Expression);
        return (method.ReducedFrom is not null || RoslynCompatibility.IsExtensionType(method.ContainingType)) && node.Expression is MemberAccessExpressionSyntax access ? arguments.Prepend(access.Expression) : arguments;
    }

    /// <summary>Whether the method is not known to LINQ providers.</summary>
    private static bool IsHelper(IMethodSymbol method) =>
        (method.IsStatic || method.ReducedFrom is not null || RoslynCompatibility.IsExtensionType(method.ContainingType)) && !IsFrameworkType(method.ContainingType) &&
        !(method.ReducedFrom ?? method).GetAttributes().Any(static attribute => attribute.AttributeClass?.Name == "DbFunctionAttribute");

    /// <summary>Whether the expression is a parameter, or an object that is read from it.</summary>
    private bool IsSourcePath(ExpressionSyntax expression) => expression switch
    {
        // The parameters after the source, such as Map(Order order, Options options), are not a part of the query.
        IdentifierNameSyntax => model.GetSymbolInfo(expression).Symbol is IParameterSymbol parameter &&
                                (parameter.Ordinal == 0 || parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction }),
        ThisExpressionSyntax => _instance is not null,
        MemberAccessExpressionSyntax access => IsSourcePath(access.Expression),
        ParenthesizedExpressionSyntax parenthesized => IsSourcePath(parenthesized.Expression),
        PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) => IsSourcePath(postfix.Operand),
        _ => false
    };

    /// <summary>Whether the type has members that the helper may not need. Values such as strings do not.</summary>
    private static bool IsSourceObject(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array) return IsSourceObject(array.ElementType);
        if (type.SpecialType != SpecialType.None && type is not INamedTypeSymbol { IsGenericType: true }) return false;
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } collection &&
            type.AllInterfaces.Concat([type]).Any(static @interface => @interface.SpecialType == SpecialType.System_Collections_IEnumerable ||
                @interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T))
            return IsSourceObject(collection.TypeArguments[0]);
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Interface, IsAnonymousType: false } || IsFrameworkType(type))
            return false;

        var properties = 0;
        for (var current = type; current is not null; current = current.BaseType)
            properties += current.GetMembers().Count(static member => member is IPropertySymbol
                { IsStatic: false, IsIndexer: false, DeclaredAccessibility: Accessibility.Public, GetMethod: not null });
        return properties > 1;
    }

    private static bool IsFrameworkType(ITypeSymbol type)
    {
        var @namespace = type.ContainingNamespace;
        while (@namespace is { IsGlobalNamespace: false, ContainingNamespace.IsGlobalNamespace: false }) @namespace = @namespace.ContainingNamespace;
        return @namespace is { Name: "System" or "Microsoft" };
    }
}
