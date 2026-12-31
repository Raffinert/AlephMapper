#nullable enable

using System.Collections.Generic;
using System.Linq;
using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    private ExpressionSyntax PreserveArgumentConversion(ExpressionSyntax? original, ExpressionSyntax rewritten,
        ITypeSymbol? expectedType = null)
    {
        if (original is null || !CanQuerySemanticModel(original)) return rewritten;
        var info = model.GetTypeInfo(original);
        var converted = expectedType ?? info.ConvertedType;
        // default takes its type from the parameter, which is replaced.
        if (converted is null || SymbolEqualityComparer.Default.Equals(info.Type, converted) &&
            !Unwrap(original).IsKind(SyntaxKind.DefaultLiteralExpression)) return rewritten;
        return ParenthesizedExpression(CastExpression(ParseTypeName(TypeName(converted)), ParenthesizedExpression(rewritten)));
    }

    private bool TryBindCallArguments(InvocationExpressionSyntax node, IMethodSymbol invokedMethod, MappingAnalysis mapping,
        out Dictionary<IParameterSymbol, ExpressionSyntax> substitutions)
    {
        substitutions = new(SymbolEqualityComparer.Default);
        var receiverParameter = mapping.ReceiverSymbol;
        ITypeSymbol? receiverType = receiverParameter?.Type;
        if (receiverParameter is null && invokedMethod.ReducedFrom is not null)
        {
            receiverParameter = mapping.MethodSymbol.Parameters[0];
            receiverType = invokedMethod.ReceiverType ?? receiverParameter.Type;
        }
        if (receiverParameter is not null)
        {
            ExpressionSyntax receiver;
            var alreadyVisited = false;
            ExpressionSyntax? originalReceiver = null;
            if (node.Expression is MemberAccessExpressionSyntax access) receiver = access.Expression;
            else if (node.Expression is MemberBindingExpressionSyntax && _conditionalAccessExpressionsStack.Count > 0 &&
                     _conditionalAccessExpressionsStack.Peek() is { } conditionalReceiver)
            {
                receiver = conditionalReceiver;
                alreadyVisited = true;
                originalReceiver = (node.Parent as ConditionalAccessExpressionSyntax)?.Expression;
            }
            else return false;
            if (RepeatsDeclaration(receiver, receiverParameter, mapping)) return false;
            substitutions[receiverParameter] = AnnotateAdaptedPath(alreadyVisited ? originalReceiver : receiver,
                BindReceiver(receiver, alreadyVisited, receiverType!, originalReceiver), receiverType!);
        }
        foreach (var argument in node.ArgumentList.Arguments)
        {
            if (!CanQuerySemanticModel(argument) || GetParameter(node, argument) is not { } bound)
                return false;
            // Operations normally expose the unreduced static parameter. Account for
            // reduced symbols too; keys always belong to the original callee declaration.
            var ordinal = bound.Ordinal + (bound.ContainingSymbol is IMethodSymbol { ReducedFrom: not null } ? 1 : 0);
            if (ordinal >= mapping.MethodSymbol.Parameters.Length) return false;
            var parameter = mapping.MethodSymbol.Parameters[ordinal];
            if (substitutions.ContainsKey(parameter) || RepeatsDeclaration(argument.Expression, parameter, mapping)) return false;
            substitutions.Add(parameter, AnnotateAdaptedPath(argument.Expression,
                PreserveArgumentConversion(argument.Expression, VisitOnce(argument.Expression)), bound.Type));
        }
        // The default value of a generic helper can depend on its type arguments.
        if (!mapping.MethodSymbol.IsGenericMethod)
            foreach (var parameter in mapping.Parameters)
                if (!substitutions.ContainsKey(parameter) &&
                    PositionalArguments.TryCreateDefaultValue(parameter, options.NullablePolicy, out var value))
                    substitutions.Add(parameter, value);
        // Values that the compiler creates from the call, such as caller info and 'params' arrays, are not invented here.
        return substitutions.Count == mapping.Parameters.Count;
    }

    /// <summary>Returns the expression without parentheses and <c>!</c>.</summary>
    private static ExpressionSyntax Unwrap(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Unwrap(parenthesized.Expression),
        PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) => Unwrap(postfix.Operand),
        _ => expression
    };

    private static bool IsNullForgiving(ExpressionSyntax expression) =>
        expression is ParenthesizedExpressionSyntax parenthesized
            ? IsNullForgiving(parenthesized.Expression)
            : expression.IsKind(SyntaxKind.SuppressNullableWarningExpression);

    public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node)
    {
        var rewritten = base.VisitPostfixUnaryExpression(node);
        // An inserted argument can already end with !, and the compiler rejects x!!.
        return rewritten is PostfixUnaryExpressionSyntax postfix &&
               postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression) && IsNullForgiving(postfix.Operand)
            ? postfix.Operand.WithTriviaFrom(postfix)
            : rewritten;
    }

    private IParameterSymbol? GetParameter(InvocationExpressionSyntax call, ArgumentSyntax argument)
    {
        if (model.GetOperation(argument) is IArgumentOperation operation) return operation.Parameter;
        // The operation of F(x!) belongs to x, not to the argument.
        return (model.GetOperation(call) as IInvocationOperation)?.Arguments.FirstOrDefault(candidate =>
            candidate.ArgumentKind == ArgumentKind.Explicit && argument.Contains(candidate.Syntax))?.Parameter;
    }

    private ExpressionSyntax BindReceiver(ExpressionSyntax receiver, bool alreadyVisited, ITypeSymbol type,
        ExpressionSyntax? originalReceiver = null)
    {
        if (!alreadyVisited)
            return PreserveArgumentConversion(receiver, VisitOnce(receiver), type);
        // Use the original receiver to decide whether the rewritten receiver needs a conversion.
        // Identity casts obscure root accesses used by adaptation.
        if (originalReceiver is not null && CanQuerySemanticModel(originalReceiver))
            return PreserveArgumentConversion(originalReceiver, receiver, type);
        // Extension property receivers can lack original syntax; retain their declared conversion.
        return ParenthesizedExpression(CastExpression(ParseTypeName(TypeName(type)),
            ParenthesizedExpression(receiver)));
    }
}
