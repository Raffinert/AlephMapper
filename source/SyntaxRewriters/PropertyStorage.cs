#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using AlephMapper.Generation;
using AlephMapper.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace AlephMapper.SyntaxRewriters;

/// <summary>
/// Relates getters to the storage that they read: a field of the object, or a parameter of a primary constructor, which
/// the compiler keeps in a hidden field. EF Core knows a property with storage, but not the storage itself.
/// </summary>
internal static class PropertyStorage
{
    /// <summary>
    /// Whether EF Core can map the property, because the getter returns a field, or reads the field that belongs to the
    /// property.
    /// </summary>
    public static bool IsStored(IPropertySymbol property, PropertyDeclarationSyntax syntax, Compilation compilation)
    {
        if (!MentionsStorage(syntax, property.ContainingType)) return false;
        var model = GenerationScope.GetModel(compilation, syntax.SyntaxTree);
        if (GetReturnedStorage(syntax, property.ContainingType, model) is not null) return true;

        var own = FindReads(syntax, property.ContainingType, model).Where(read => IsBackingField(read.Storage, property, compilation)).ToArray();
        // A getter such as '_tags ??= []' creates a missing value, but '_total ??= Lines.Sum()' caches a calculated one.
        return own.Length > 0 && !(own.Any(static read => IsAssigned(read.Node)) && ReadsOtherMembers(syntax, property, model, own));
    }

    /// <summary>
    /// Finds the properties that the generated code must read instead of the fields in the body of a calculated property.
    /// Returns null when a field has no such property, or the body does not work with it.
    /// </summary>
    public static IReadOnlyDictionary<ISymbol, IPropertySymbol>? FindReplacements(
        INamedTypeSymbol type, SyntaxNode body, SemanticModel model, INamedTypeSymbol? outputType)
    {
        var replacements = new Dictionary<ISymbol, IPropertySymbol>(SymbolEqualityComparer.Default);
        var reads = FindReads(body, type, model).ToArray();
        foreach (var (node, storage) in reads)
        {
            if (node is not IdentifierNameSyntax || node.Parent is MemberBindingExpressionSyntax or NameColonSyntax or NameEqualsSyntax ||
                SimpleBlock.IsWritten(GetAccess(node))) return null;
            if (!replacements.TryGetValue(storage, out var property))
            {
                if (FindProperty(storage, type, model.Compilation, outputType) is not { } found) return null;
                replacements.Add(storage, property = found);
            }

            // The name of the property must not mean another member of the object whose field is read.
            var receiver = GetAccess(node) is MemberAccessExpressionSyntax access ? model.GetTypeInfo(access.Expression).Type as INamedTypeSymbol : type;
            if (receiver is null || ComputedProperty.IsHidden(property.Name, receiver, property.ContainingType)) return null;
            if (ReturnsView(property, model.Compilation) && !ReadsContent(node, model)) return null;
        }

        return replacements.All(static pair => SymbolEqualityComparer.Default.Equals(GetType(pair.Key), pair.Value.Type)) ||
               KeepsMeaning(body, reads, replacements, model)
            ? replacements
            : null;
    }

    /// <summary>Whether the symbol is a parameter of a primary constructor. The body of a member can only read its hidden field.</summary>
    public static bool IsCapturedParameter(ISymbol? symbol) =>
        symbol is IParameterSymbol { ContainingSymbol: IMethodSymbol { MethodKind: MethodKind.Constructor } };

    /// <summary>Returns the only property that the generated code can use and that just returns the storage.</summary>
    private static IPropertySymbol? FindProperty(ISymbol storage, INamedTypeSymbol type, Compilation compilation, INamedTypeSymbol? outputType)
    {
        IPropertySymbol? found = null;
        for (var current = type; current is not null; current = current.BaseType)
        {
            // Any part of the type can contain another property that returns the field.
            if (SymbolEqualityComparer.Default.Equals(current.ContainingAssembly, compilation.Assembly))
                foreach (var reference in current.DeclaringSyntaxReferences) reference.ReadSyntax();
            foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (property is not { IsStatic: false, IsIndexer: false, ExplicitInterfaceImplementations.IsEmpty: true, GetMethod: { } getter } ||
                    // A derived type can return another value.
                    ComputedProperty.CanBeOverridden(property) ||
                    outputType is not null && !(compilation.IsSymbolAccessibleWithin(property, outputType) && compilation.IsSymbolAccessibleWithin(getter, outputType)) ||
                    GetDeclaration(property, compilation) is not { } syntax || !MentionsStorage(syntax, current) ||
                    !SymbolEqualityComparer.Default.Equals(GetReturnedStorage(syntax, current, GenerationScope.GetModel(compilation, syntax.SyntaxTree)), storage)) continue;
                if (found is not null) return null;
                found = property;
            }
            if (SymbolEqualityComparer.Default.Equals(current, storage.ContainingType)) break;
        }

        return found;
    }

    public static PropertyDeclarationSyntax? GetDeclaration(IPropertySymbol property, Compilation compilation) =>
        // An IDE can show the source code of a referenced project, but the build cannot.
        SymbolEqualityComparer.Default.Equals(property.ContainingAssembly, compilation.Assembly)
            ? property.DeclaringSyntaxReferences.FirstOrDefault()?.ReadSyntax() as PropertyDeclarationSyntax
            : null;

    /// <summary>Returns the field if the whole body of the getter is <c>_field</c> or its read-only view, <c>_field.AsReadOnly()</c>.</summary>
    private static ISymbol? GetReturnedStorage(PropertyDeclarationSyntax syntax, INamedTypeSymbol type, SemanticModel model)
    {
        var body = Unwrap(MappingAnalysisFactory.ExtractBody(syntax));
        if (body is InvocationExpressionSyntax { ArgumentList.Arguments.Count: 0, Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AsReadOnly" } view } &&
            // 'List.AsReadOnly' or an extension method in 'CollectionExtensions'.
            model.GetSymbolInfo(view).Symbol?.ContainingNamespace.ToDisplayString() == "System.Collections.Generic")
            body = Unwrap(view.Expression);
        if (body is MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access) body = access.Name;
        return body is SimpleNameSyntax || IsFieldKeyword(body) ? GetStorage(body!, type, model) : null;
    }

    private static SyntaxNode? Unwrap(SyntaxNode? node)
    {
        while (true)
        {
            if (node is ParenthesizedExpressionSyntax parenthesized) node = parenthesized.Expression;
            else if (node is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression)) node = postfix.Operand;
            else return node;
        }
    }

    /// <summary>Whether a property that returns a field creates a new object for it. This fails when the field is null.</summary>
    private static bool ReturnsView(IPropertySymbol property, Compilation compilation) =>
        GetDeclaration(property, compilation) is { } syntax && Unwrap(MappingAnalysisFactory.ExtractBody(syntax)) is InvocationExpressionSyntax;

    /// <summary>Whether the code only reads the items of a collection, as <c>_items.Count</c> does, but does not compare or pass the collection.</summary>
    private static bool ReadsContent(ExpressionSyntax node, SemanticModel model)
    {
        var collection = GetAccess(node);
        if (collection.Parent is ElementAccessExpressionSyntax element) return element.Expression == collection;
        return collection.Parent is MemberAccessExpressionSyntax access && access.Expression == collection &&
               model.GetSymbolInfo(access).Symbol is { ContainingType: { SpecialType: not SpecialType.System_Object } type } member &&
               (member is not IMethodSymbol { ReducedFrom: not null } || type.ToDisplayString() == "System.Linq.Enumerable");
    }

    private static IEnumerable<(ExpressionSyntax Node, ISymbol Storage)> FindReads(SyntaxNode body, INamedTypeSymbol type, SemanticModel model)
    {
        foreach (var node in body.DescendantNodesAndSelf(node => !IsNameOf(node, model)))
            if ((node is SimpleNameSyntax || IsFieldKeyword(node)) && GetStorage(node, type, model) is { } storage)
                yield return ((ExpressionSyntax)node, storage);
    }

    private static bool IsNameOf(SyntaxNode node, SemanticModel model) =>
        node is InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } call && model.GetConstantValue(call).HasValue;

    private static ISymbol? GetStorage(SyntaxNode node, INamedTypeSymbol type, SemanticModel model)
    {
        var symbol = model.GetSymbolInfo(node).Symbol;
        if (IsCapturedParameter(symbol)) return symbol;
        if (symbol is not IFieldSymbol { IsStatic: false }) return null;
        for (var current = type; current is not null; current = current.BaseType)
            if (SymbolEqualityComparer.Default.Equals(current, symbol.ContainingType)) return symbol;
        return null;
    }

    // The 'field' keyword is a token of this kind only in C# 14, and an ordinary name before.
    private static bool IsFieldKeyword(SyntaxNode? node) =>
        node is ExpressionSyntax && node.GetFirstToken() is var token && token.IsKind(SyntaxKind.FieldKeyword) && token.Parent == node;

    /// <summary>A quick check without a semantic model.</summary>
    private static bool MentionsStorage(PropertyDeclarationSyntax syntax, INamedTypeSymbol type)
    {
        var names = syntax.DescendantTokens().Where(static token => token.IsKind(SyntaxKind.IdentifierToken) || token.IsKind(SyntaxKind.FieldKeyword))
            .Select(static token => token.ValueText).Distinct();
        return names.Any(name =>
        {
            if (name == "field" || type.InstanceConstructors.Any(constructor => constructor.Parameters.Any(parameter => parameter.Name == name))) return true;
            for (var current = type; current is not null; current = current.BaseType)
                if (current.GetMembers(name).Any(static member => member is IFieldSymbol { IsStatic: false })) return true;
            return false;
        });
    }

    /// <summary>
    /// Whether EF Core finds the field by the name of the property. As in EF Core, the types must also be compatible, so
    /// <c>Total => _total.Value</c> with a <c>Lazy&lt;decimal&gt;</c> does not have a backing field.
    /// </summary>
    private static bool IsBackingField(ISymbol storage, IPropertySymbol property, Compilation compilation)
    {
        if (storage is IFieldSymbol { AssociatedSymbol: { } associated }) return SymbolEqualityComparer.Default.Equals(associated, property);
        var name = storage.Name.StartsWith("m_", StringComparison.Ordinal) ? storage.Name.Substring(2) : storage.Name.TrimStart('_');
        return string.Equals(name, property.Name, StringComparison.OrdinalIgnoreCase) && AreCompatible(GetType(storage), property.Type, compilation);
    }

    private static bool AreCompatible(ITypeSymbol field, ITypeSymbol property, Compilation compilation)
    {
        (field, property) = (WithoutNullable(field), WithoutNullable(property));
        if (Converts(field, property) || Converts(property, field)) return true;
        return GetElementType(field) is { } fieldElement && GetElementType(property) is { } propertyElement && AreCompatible(fieldElement, propertyElement, compilation);

        bool Converts(ITypeSymbol from, ITypeSymbol to) =>
            compilation.ClassifyConversion(from, to) is { IsIdentity: true } or { IsImplicit: true, IsReference: true } or { IsImplicit: true, IsBoxing: true };

        static ITypeSymbol WithoutNullable(ITypeSymbol type) =>
            type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;

        static ITypeSymbol? GetElementType(ITypeSymbol type) => type.AllInterfaces.Concat([type]).OfType<INamedTypeSymbol>()
            .FirstOrDefault(static @interface => @interface.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];
    }

    private static ITypeSymbol GetType(ISymbol storage) => storage is IFieldSymbol field ? field.Type : ((IParameterSymbol)storage).Type;

    private static ExpressionSyntax GetAccess(ExpressionSyntax node) =>
        node.Parent is MemberAccessExpressionSyntax access && access.Name == node ? access : node;

    // An argument such as 'ref _posts' is not a cached calculation: a lazy loader of EF Core receives the field like this.
    private static bool IsAssigned(ExpressionSyntax node) => GetAccess(node) is var target && target.Parent is not ArgumentSyntax && SimpleBlock.IsWritten(target);

    private static bool ReadsOtherMembers(PropertyDeclarationSyntax syntax, IPropertySymbol property, SemanticModel model,
        IReadOnlyCollection<(ExpressionSyntax Node, ISymbol Storage)> own) => syntax.DescendantNodes(node => !IsNameOf(node, model)).Any(node => node switch
        {
            SimpleNameSyntax name => ComputedProperty.IsMemberOfInstance(name, model) && own.All(read => read.Node != name) &&
                                     !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(name).Symbol, property),
            // The object can also be passed to the code that calculates the value.
            ThisExpressionSyntax => node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax },
            _ => false
        });

    /// <summary>
    /// Whether the body does the same with properties of other types. For example, <c>IReadOnlyList</c> has no method
    /// <c>Find</c>, and an overload for <c>List</c> does not accept it.
    /// </summary>
    private static bool KeepsMeaning(SyntaxNode body, IReadOnlyCollection<(ExpressionSyntax Node, ISymbol Storage)> reads,
        IReadOnlyDictionary<ISymbol, IPropertySymbol> replacements, SemanticModel model)
    {
        // The model does not tell which members a list pattern uses.
        if (body.DescendantNodes().OfType<ListPatternSyntax>().Any()) return false;

        var storages = reads.ToDictionary(static read => (SyntaxNode)read.Node, static read => read.Storage);
        var replaced = new SyntaxAnnotation();
        ExpressionSyntax Replace(SyntaxNode node)
        {
            var name = SyntaxFactory.IdentifierName(IdentifierNames.Token(replacements[storages[node]].Name));
            return (node.Parent is MemberAccessExpressionSyntax access && access.Name == node
                ? (ExpressionSyntax)name
                : SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, SyntaxFactory.ThisExpression(), name))
                .WithTriviaFrom(node).WithAdditionalAnnotations(replaced);
        }

        var owner = body.Ancestors().First(static node => node is ArrowExpressionClauseSyntax or AccessorDeclarationSyntax);
        var changedOwner = owner.ReplaceNodes(storages.Keys, (node, _) => Replace(node));
        SemanticModel? changedModel;
        if (!(owner is ArrowExpressionClauseSyntax arrow
                ? model.TryGetSpeculativeSemanticModel(arrow.Expression.SpanStart, (ArrowExpressionClauseSyntax)changedOwner, out changedModel)
                : model.TryGetSpeculativeSemanticModelForMethodBody(((AccessorDeclarationSyntax)owner).Body!.OpenBraceToken.Span.End, (AccessorDeclarationSyntax)changedOwner, out changedModel)))
            return false;

        return owner.DescendantNodes(node => !storages.ContainsKey(node))
            .Zip(changedOwner.DescendantNodes(node => !node.HasAnnotation(replaced)), (before, after) => (Before: before, After: after))
            .Where(static pair => pair.Before is ExpressionSyntax)
            .All(pair => HasSameMeaning((ExpressionSyntax)pair.Before, (ExpressionSyntax)pair.After));

        bool HasSameMeaning(ExpressionSyntax before, ExpressionSyntax after)
        {
            var (type, changedType) = (model.GetTypeInfo(before), changedModel.GetTypeInfo(after));
            // The value of the field itself has another type, but it must fit in the same place.
            if (!SymbolEqualityComparer.Default.Equals(type.ConvertedType, changedType.ConvertedType) &&
                !SymbolEqualityComparer.Default.Equals(type.Type, type.ConvertedType) || !changedModel.GetConversion(after).Exists) return false;

            var symbol = model.GetSymbolInfo(before).Symbol;
            if (symbol is null || replacements.ContainsKey(symbol)) return true;
            if (!SymbolEqualityComparer.Default.Equals(type.Type, changedType.Type)) return false;
            return symbol is not (IMethodSymbol { MethodKind: not MethodKind.AnonymousFunction } or IPropertySymbol or IFieldSymbol) ||
                   IsSameMember(symbol, changedModel.GetSymbolInfo(after).Symbol);
        }

        static bool IsSameMember(ISymbol before, ISymbol? after) =>
            SymbolEqualityComparer.Default.Equals(before, after) ||
            // For example, 'List.Count' and 'IReadOnlyCollection.Count', or 'List.Contains' and 'Enumerable.Contains'.
            after is not null && before.ContainingType.AllInterfaces.Contains(after.ContainingType, SymbolEqualityComparer.Default) &&
            SymbolEqualityComparer.Default.Equals(before.ContainingType.FindImplementationForInterfaceMember(after), before) ||
            after is IMethodSymbol { ReducedFrom: not null, ContainingType: { Name: "Enumerable", ContainingNamespace.Name: "Linq" } } &&
            before.ContainingType is { ContainingNamespace: { Name: "Generic", ContainingNamespace.Name: "Collections" } };
    }
}
