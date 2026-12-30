#nullable enable

using AlephMapper.Helpers;
using AlephMapper.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AlephMapper.Generation;

internal static class MappingAnalysisFactory
{
    public static MappingAnalysis? Create(
        SemanticModel semanticModel,
        MethodDeclarationSyntax methodDeclaration,
        CancellationToken cancellationToken)
    {
        if (MapperDeclarationValidator.AsMapperDeclaration(methodDeclaration.Parent) is null ||
            semanticModel.GetDeclaredSymbol(methodDeclaration, cancellationToken) is not
                { IsStatic: true, Parameters.Length: > 0, ContainingType: { } classSymbol } methodSymbol ||
            !IsMapper(classSymbol))
        {
            return null;
        }

        var bodyExpression = ExtractBodyExpression(methodDeclaration);
        if (bodyExpression == null)
        {
            return null;
        }

        return new MappingAnalysis(
            classSymbol,
            methodSymbol,
            methodSymbol.Name,
            methodSymbol.Parameters,
            methodSymbol.ReturnType,
            bodyExpression,
            semanticModel,
            HasAttribute(classSymbol, methodSymbol, typeof(ProjectableAttribute).FullName),
            HasAttribute(classSymbol, methodSymbol, typeof(UpdatableAttribute).FullName),
            GetNullStrategy(methodSymbol) ?? GetNullStrategy(classSymbol) ?? NullConditionalRewrite.Auto,
            GetProjectionName(methodSymbol, classSymbol, methodSymbol.Parameters[0].Type, methodSymbol.ReturnType),
            GetCollectionPropertiesPolicy(methodSymbol) ?? GetCollectionPropertiesPolicy(classSymbol) ?? CollectionPropertiesPolicy.Skip,
            ExtractUsingDirectives(methodDeclaration),
            GetAdaptations(methodSymbol));
    }

    /// <summary>
    /// Every static class can provide mappings and helpers. Other types are ordinary code whose static methods,
    /// such as factories that call private constructors, stay as calls unless the type opts in with an attribute.
    /// </summary>
    private static bool IsMapper(INamedTypeSymbol type) =>
        type.IsStatic ||
        ((HasMappingAttribute(type) || type.GetMembers().Any(static member => member is IMethodSymbol && HasMappingAttribute(member))) &&
         MapperDeclarationValidator.IsEligible(type));

    internal static bool HasMappingAttribute(ISymbol symbol) =>
        SymbolHelpers.HasAttribute(symbol, typeof(ProjectableAttribute).FullName) ||
        SymbolHelpers.HasAttribute(symbol, typeof(UpdatableAttribute).FullName) ||
        SymbolHelpers.HasAttribute(symbol, typeof(AdaptAttribute).FullName);

    /// <summary>Explains why <see cref="Create"/> ignores a static method that has a mapping attribute.</summary>
    internal static string? UnsupportedMethodReason(IMethodSymbol method, CancellationToken cancellationToken)
    {
        if (method.Parameters.Length == 0) return MapperDeclarationValidator.RequiredSourceParameter;
        var declarations = (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences;
        return declarations.Any(reference => reference.GetSyntax(cancellationToken) is MethodDeclarationSyntax declaration &&
                                             ExtractBodyExpression(declaration) is not null)
            ? null
            : MapperDeclarationValidator.RequiredSingleExpression;
    }

    internal static string? ExtensionUnsupportedReason(ISymbol member, bool requirePartial = true)
    {
        var type = member.ContainingType;
        var receiver = RoslynCompatibility.GetExtensionReceiver(type);
        if (member.IsStatic || receiver is null) return "static members or unnamed receivers are unsupported";
        if (type.TypeParameters.Length != 0 || member is IMethodSymbol { IsGenericMethod: true })
            return "generic extension blocks and methods are not supported yet";
        if (receiver.RefKind != RefKind.None || receiver.Type.IsRefLikeType)
            return "ref/in/out or ref-like receivers cannot be projected";
        if (member is IMethodSymbol { IsAsync: true }) return "async methods are unsupported";
        if (requirePartial && !MapperDeclarationValidator.IsEligible(type.ContainingType))
            return MapperDeclarationValidator.RequiredDeclaration;
        if (member is IMethodSymbol method && (method.ReturnsVoid || method.ReturnsByRef || method.ReturnsByRefReadonly ||
            method.Parameters.Any(p => p.RefKind != RefKind.None || p.IsOptional || p.IsParams)))
            return "void/ref returns, ref parameters, optional parameters and params are unsupported";
        if (member is IPropertySymbol property && (property.ReturnsByRef || property.ReturnsByRefReadonly || property.SetMethod is not null))
            return "only value-returning getter-only properties are supported";
        var syntax = member.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        if (syntax is not MethodDeclarationSyntax { ExpressionBody: not null } and
            not PropertyDeclarationSyntax { ExpressionBody: not null })
            return "an expression body is required";
        if (syntax.DescendantNodes().OfType<QueryExpressionSyntax>().Any())
            return "query syntax is unsupported in extension bodies; use LINQ method syntax";
        if (syntax.DescendantNodes().OfType<AnonymousFunctionExpressionSyntax>().Any(lambda => lambda.Body is BlockSyntax || lambda.AsyncKeyword.IsKind(SyntaxKind.AsyncKeyword)))
            return "block-bodied or async anonymous functions cannot be projected";
        return null;
    }

    internal static MappingAnalysis? CreateExtension(SemanticModel model, SyntaxNode syntax, CancellationToken token)
    {
        if (!RoslynCompatibility.IsExtensionMember(syntax) || model.GetDeclaredSymbol(syntax, token) is not { } member ||
            ExtensionUnsupportedReason(member, SymbolHelpers.HasAttribute(member, typeof(ProjectableAttribute).FullName) ||
                SymbolHelpers.HasAttribute(member.ContainingType.ContainingType, typeof(ProjectableAttribute).FullName)) is not null) return null;
        var receiver = RoslynCompatibility.GetExtensionReceiver(member.ContainingType)!;
        var outer = member.ContainingType.ContainingType;
        var method = member as IMethodSymbol ?? ((IPropertySymbol)member).GetMethod!;
        var body = syntax is MethodDeclarationSyntax m ? m.ExpressionBody!.Expression : ((PropertyDeclarationSyntax)syntax).ExpressionBody!.Expression;
        return new MappingAnalysis(outer, method, member.Name,
            new[] { receiver }.Concat(method.Parameters).ToArray(), method.ReturnType, body, model,
            SymbolHelpers.HasAttribute(member, typeof(ProjectableAttribute).FullName) || SymbolHelpers.HasAttribute(outer, typeof(ProjectableAttribute).FullName),
            member is IMethodSymbol && SymbolHelpers.HasAttribute(member, typeof(UpdatableAttribute).FullName),
            GetNullStrategy(member) ?? GetNullStrategy(outer) ?? NullConditionalRewrite.Auto,
            GetProjectionName(member, outer, receiver.Type, method.ReturnType),
            member is IMethodSymbol ? GetCollectionPropertiesPolicy(member) ?? CollectionPropertiesPolicy.Skip : CollectionPropertiesPolicy.Skip,
            ExtractUsingDirectives(syntax), member is IMethodSymbol ? GetAdaptations(method) : [], member, receiver);
    }

    private static bool HasAttribute(INamedTypeSymbol classSymbol, IMethodSymbol methodSymbol, string attributeName)
    {
        return SymbolHelpers.HasAttribute(classSymbol, attributeName) ||
               SymbolHelpers.HasAttribute(methodSymbol, attributeName);
    }

    private static IReadOnlyList<AdaptationAnalysis> GetAdaptations(IMethodSymbol methodSymbol)
    {
        var adaptations = new List<AdaptationAnalysis>();
        foreach (var attribute in methodSymbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != typeof(AdaptAttribute).FullName ||
                attribute.ConstructorArguments.Length < 2 ||
                attribute.ConstructorArguments[0].Value is not INamedTypeSymbol sourceType ||
                attribute.ConstructorArguments[1].Value is not INamedTypeSymbol destinationType)
            {
                continue;
            }

            string? name = null;
            var generation = AdaptGeneration.Map | AdaptGeneration.Expression;
            var nullStrategy = NullConditionalRewrite.Auto;
            foreach (var namedArgument in attribute.NamedArguments)
            {
                if (namedArgument.Key == nameof(AdaptAttribute.Name))
                {
                    name = namedArgument.Value.Value as string;
                }
                else if (namedArgument.Key == nameof(AdaptAttribute.Generate) && namedArgument.Value.Value is int generationValue)
                {
                    generation = (AdaptGeneration)generationValue;
                }
                else if (namedArgument.Key == nameof(AdaptAttribute.NullConditionalRewrite) && namedArgument.Value.Value is int nullStrategyValue)
                {
                    nullStrategy = (NullConditionalRewrite)nullStrategyValue;
                }
            }

            adaptations.Add(new AdaptationAnalysis(
                sourceType,
                destinationType,
                name,
                generation,
                nullStrategy,
                SourceLocationModel.FromSyntax(attribute.ApplicationSyntaxReference)));
        }

        return adaptations;
    }

    private static string GetProjectionName(ISymbol member, INamedTypeSymbol mapper, ITypeSymbol source, ITypeSymbol destination)
    {
        var name = GetProjectableArgument(member, nameof(ProjectableAttribute.Name)) as string;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = GetProjectableArgument(mapper, nameof(ProjectableAttribute.Name)) as string;
            if (name is null || !GeneratedName.HasPlaceholder(name))
            {
                name = GeneratedName.DefaultExpression;
            }
        }

        return GeneratedName.Resolve(name!, member.Name, source, destination);
    }

    private static object? GetProjectableArgument(ISymbol symbol, string argumentName) =>
        SymbolHelpers.GetAttributeArgumentValue(symbol, typeof(ProjectableAttribute).FullName, argumentName);

    private static NullConditionalRewrite? GetNullStrategy(ISymbol symbol)
    {
        var value = GetProjectableArgument(symbol, nameof(ProjectableAttribute.NullConditionalRewrite));
        return value is int intValue ? (NullConditionalRewrite)intValue : null;
    }

    private static CollectionPropertiesPolicy? GetCollectionPropertiesPolicy(ISymbol symbol)
    {
        var value = SymbolHelpers.GetAttributeArgumentValue(
            symbol,
            typeof(UpdatableAttribute).FullName,
            nameof(UpdatableAttribute.CollectionProperties));
        return value is int intValue ? (CollectionPropertiesPolicy)intValue : null;
    }

    /// <summary>
    /// Returns the expression of an <c>=> expression</c> or <c>{ return expression; }</c> body. An async body is
    /// ignored, because <c>await</c> is allowed neither in an expression tree nor in the generated methods.
    /// </summary>
    internal static ExpressionSyntax? ExtractBodyExpression(MethodDeclarationSyntax methodDeclaration)
    {
        if (methodDeclaration.Modifiers.Any(SyntaxKind.AsyncKeyword))
            return null;

        if (methodDeclaration.ExpressionBody is { } expressionBody)
            return expressionBody.Expression;

        return methodDeclaration.Body is { Statements.Count: 1 } block &&
               block.Statements[0] is ReturnStatementSyntax { Expression: { } expression and not RefExpressionSyntax }
            ? expression
            : null;
    }

    private static IReadOnlyList<string> ExtractUsingDirectives(SyntaxNode node)
    {
        if (node.SyntaxTree.GetRoot() is not CompilationUnitSyntax compilationUnit)
        {
            return [];
        }

        var usings = new HashSet<string>();
        foreach (var usingDirective in compilationUnit.Usings)
        {
            AddUsing(usings, usingDirective);
        }

        foreach (var namespaceDeclaration in node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Reverse())
        {
            foreach (var usingDirective in namespaceDeclaration.Usings)
            {
                AddUsing(usings, usingDirective);
            }
        }

        return usings.OrderBy(static value => value).ToList();
    }

    private static void AddUsing(ISet<string> usings, UsingDirectiveSyntax usingDirective)
    {
        // Alias and static references are resolved to their bound symbols by the
        // inliner. Re-emitting either directive in a file shared by partial
        // declarations can change the binding of another mapping.
        if (usingDirective.Alias is null && !usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) &&
            usingDirective.Name is { } name)
        {
            usings.Add(name.ToString());
        }
    }
}
