using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Linq;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace AlephMapper.SyntaxRewriters;

internal sealed partial class InliningResolver
{
    public override SyntaxNode VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
    {
        var rewritten = (ObjectCreationExpressionSyntax)base.VisitObjectCreationExpression(node)!;
        if (CanQuerySemanticModel(node) && model.GetTypeInfo(node).Type is { } typeSymbol)
        {
            var typeName = CreatedTypeName(typeSymbol);
            rewritten = rewritten.WithType(ParseTypeName(typeName).WithTriviaFrom(rewritten.Type));
            ReportInaccessible(model.GetSymbolInfo(node).Symbol);
        }

        if (node.ArgumentList is null)
        {
            rewritten = AddOmittedArguments(node, rewritten);
        }

        return IsAnnotatedReturnCreation(node)
            ? rewritten.WithAdditionalAnnotations(new SyntaxAnnotation(InlinedReturnCreationAnnotation))
            : rewritten;
    }

    public override SyntaxNode VisitImplicitObjectCreationExpression(ImplicitObjectCreationExpressionSyntax implicitNew)
    {
        var typeSymbol = CanQuerySemanticModel(implicitNew)
            ? model.GetTypeInfo(implicitNew).Type
            : null;
        var type = typeSymbol == null
            ? null
            : CreatedTypeName(typeSymbol);

        if (type == null)
        {
            return base.VisitImplicitObjectCreationExpression(implicitNew);
        }

        var objectCreation = ObjectCreationExpression(ParseTypeName(type).WithTrailingTrivia(ElasticCarriageReturn));

        if (implicitNew.Initializer != null)
        {
            objectCreation = objectCreation.WithInitializer((InitializerExpressionSyntax)VisitInitializerExpression(implicitNew.Initializer));
        }

        if (implicitNew.Initializer == null || implicitNew.ArgumentList.Arguments.Count > 0)
        {
            objectCreation = objectCreation.WithArgumentList((ArgumentListSyntax)VisitArgumentList(implicitNew.ArgumentList));
        }

        ReportInaccessible(model.GetSymbolInfo(implicitNew).Symbol);
        if (objectCreation.ArgumentList is null)
        {
            objectCreation = AddOmittedArguments(implicitNew, objectCreation);
        }

        objectCreation = objectCreation.WithNewKeyword(Token(SyntaxKind.NewKeyword).WithTrailingTrivia(Space));
        return IsAnnotatedReturnCreation(implicitNew)
            ? objectCreation.WithAdditionalAnnotations(new SyntaxAnnotation(InlinedReturnCreationAnnotation))
            : objectCreation;
    }

    /// <summary>Returns the name of a type after <c>new</c>, where a tuple type cannot be written as <c>(int, string)</c>.</summary>
    private string CreatedTypeName(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsTupleType: true } tuple
            ? "global::System.ValueTuple<" + string.Join(", ", (tuple.TupleUnderlyingType ?? tuple).TypeArguments.Select(argument => TypeName(argument))) + ">"
            : TypeName(type, NullableAnnotation.NotAnnotated);

    private bool IsAnnotatedReturnCreation(ExpressionSyntax expression)
    {
        return returnTypeToAnnotate != null &&
               CanQuerySemanticModel(expression) &&
               SymbolEqualityComparer.Default.Equals(
                   model.GetTypeInfo(expression).Type ?? model.GetTypeInfo(expression).ConvertedType,
                   returnTypeToAnnotate);
    }
}
