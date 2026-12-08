using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace RoslynMcp.Core.Refactoring.Utilities;

/// <summary>
/// Helper methods for generating C# syntax nodes.
/// </summary>
public static class SyntaxGenerationHelper
{
    /// <summary>
    /// Creates a method stub for interface implementation or override.
    /// </summary>
    /// <param name="method">The method to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="callBase">If true, adds base.Method() call for overrides.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException.</param>
    /// <returns>Method declaration syntax.</returns>
    public static MethodDeclarationSyntax CreateMethodStub(
        IMethodSymbol method,
        bool explicitInterface = false,
        bool callBase = false,
        bool throwNotImplemented = true)
        => CreateMethodStub(method, explicitInterface, callBase, throwNotImplemented, emittingType: null);

    /// <summary>
    /// Creates a method stub for interface implementation or override.
    /// </summary>
    /// <param name="method">The method to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="callBase">If true, adds base.Method() call for overrides.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException.</param>
    /// <param name="emittingType">
    /// Type that will declare the stub. When set and the method lives in
    /// another assembly, <c>protected internal</c> is emitted as
    /// <c>protected</c> (CS0507). Omitted / same-assembly is unchanged.
    /// </param>
    /// <returns>Method declaration syntax.</returns>
    public static MethodDeclarationSyntax CreateMethodStub(
        IMethodSymbol method,
        bool explicitInterface,
        bool callBase,
        bool throwNotImplemented,
        INamedTypeSymbol? emittingType)
    {
        // Build parameter list, preserving each parameter's RefKind so a
        // regenerated override of M(ref/out/in/ref readonly T) still overrides.
        var parameters = method.Parameters.Select(CreateParameter);

        var parameterList = SyntaxFactory.ParameterList(
            SyntaxFactory.SeparatedList(parameters));

        // Build return type
        var returnType = SyntaxFactory.ParseTypeName(method.ReturnType.ToDisplayString());

        // Build body
        BlockSyntax body;
        if (callBase && !method.IsAbstract)
        {
            body = CreateBaseCallBody(method);
        }
        else if (throwNotImplemented
            || NullableFlowAttributeHelpers.HasPostconditionAttributes(method, emittingType))
        {
            // A default-valued body cannot honor a copied postcondition
            // ([DoesNotReturn], [return: NotNull], [MemberNotNull], ...).
            body = CreateThrowNotImplementedBody();
        }
        else
        {
            body = CreateDefaultReturnBody(method.ReturnType);
        }

        // Build method declaration
        var methodDecl = SyntaxFactory.MethodDeclaration(returnType, method.Name)
            .WithParameterList(parameterList)
            .WithBody(body);

        if (explicitInterface && method.ContainingType != null)
        {
            // Explicit interface implementation: no modifiers, explicit name
            methodDecl = methodDecl.WithExplicitInterfaceSpecifier(
                SyntaxFactory.ExplicitInterfaceSpecifier(
                    SyntaxFactory.ParseName(method.ContainingType.ToDisplayString())));
        }
        else
        {
            // Implicit implementation or override. Overrides must keep the
            // inherited accessibility (CS0507); interface members are public
            // and must not use override (CS0115). Across assemblies,
            // protected internal must be protected.
            var modifiers = new List<SyntaxToken>();
            modifiers.AddRange(AccessibilityModifierTokens(
                OverrideAccessibility(method, emittingType)));

            if (NeedsOverrideModifier(method))
            {
                modifiers.Add(SyntaxFactory.Token(SyntaxKind.OverrideKeyword));
            }

            methodDecl = methodDecl.WithModifiers(SyntaxFactory.TokenList(modifiers));
        }

        // Add type parameters if generic
        if (method.TypeParameters.Length > 0)
        {
            // EscapedIdentifier so M<@class> is emitted as M<@class>, not M<class>
            // (CS1001). #1307 / #1309
            var typeParams = method.TypeParameters.Select(tp =>
                SyntaxFactory.TypeParameter(EscapedIdentifier(tp.Name)));
            methodDecl = methodDecl.WithTypeParameterList(
                SyntaxFactory.TypeParameterList(SyntaxFactory.SeparatedList(typeParams)));
        }

        methodDecl = NullableFlowAttributeHelpers.WithNullableFlowAttributes(methodDecl, method, emittingType);
        return methodDecl.NormalizeWhitespace();
    }

    /// <summary>
    /// Creates a property stub for interface implementation or override.
    /// </summary>
    /// <param name="property">The property to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException in accessors.</param>
    /// <param name="callBase">If true, non-abstract accessors call <c>base.Prop</c>.</param>
    /// <returns>Property declaration syntax.</returns>
    public static PropertyDeclarationSyntax CreatePropertyStub(
        IPropertySymbol property,
        bool explicitInterface = false,
        bool throwNotImplemented = true,
        bool callBase = false)
        => CreatePropertyStub(property, explicitInterface, throwNotImplemented, callBase, emittingType: null);

    /// <summary>
    /// Creates a property stub for interface implementation or override.
    /// </summary>
    /// <param name="property">The property to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException in accessors.</param>
    /// <param name="callBase">If true, non-abstract accessors call <c>base.Prop</c>.</param>
    /// <param name="emittingType">
    /// Type that will declare the stub. When set and the property lives in
    /// another assembly, <c>protected internal</c> is emitted as
    /// <c>protected</c> (CS0507) on the member and on any restricted
    /// accessor. Omitted / same-assembly is unchanged.
    /// </param>
    /// <returns>Property declaration syntax.</returns>
    public static PropertyDeclarationSyntax CreatePropertyStub(
        IPropertySymbol property,
        bool explicitInterface,
        bool throwNotImplemented,
        bool callBase,
        INamedTypeSymbol? emittingType)
    {
        var propertyType = SyntaxFactory.ParseTypeName(property.Type.ToDisplayString());
        var accessors = CreatePropertyAccessors(property, throwNotImplemented, callBase, emittingType);

        var propDecl = SyntaxFactory.PropertyDeclaration(propertyType, property.Name)
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)));

        if (explicitInterface && property.ContainingType != null)
        {
            propDecl = propDecl.WithExplicitInterfaceSpecifier(
                SyntaxFactory.ExplicitInterfaceSpecifier(
                    SyntaxFactory.ParseName(property.ContainingType.ToDisplayString())));
        }
        else
        {
            // Overrides must keep the inherited accessibility (CS0507).
            // Interface members are public and must not use override (CS0115).
            // Across assemblies, protected internal must be protected.
            var modifiers = new List<SyntaxToken>();
            modifiers.AddRange(AccessibilityModifierTokens(
                OverrideAccessibility(property, emittingType)));

            if (NeedsOverrideModifier(property))
            {
                modifiers.Add(SyntaxFactory.Token(SyntaxKind.OverrideKeyword));
            }

            propDecl = propDecl.WithModifiers(SyntaxFactory.TokenList(modifiers));
        }

        propDecl = NullableFlowAttributeHelpers.WithNullableFlowAttributes(propDecl, property, emittingType);
        return propDecl.NormalizeWhitespace();
    }

    /// <summary>
    /// Creates an indexer stub for interface implementation or override.
    /// </summary>
    /// <param name="indexer">The indexer to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException in accessors.</param>
    /// <param name="callBase">If true, non-abstract accessors call <c>base[i]</c>.</param>
    /// <returns>Indexer declaration syntax.</returns>
    public static IndexerDeclarationSyntax CreateIndexerStub(
        IPropertySymbol indexer,
        bool explicitInterface = false,
        bool throwNotImplemented = true,
        bool callBase = false)
        => CreateIndexerStub(indexer, explicitInterface, throwNotImplemented, callBase, emittingType: null);

    /// <summary>
    /// Creates an indexer stub for interface implementation or override.
    /// </summary>
    /// <param name="indexer">The indexer to implement.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="throwNotImplemented">If true, throws NotImplementedException in accessors.</param>
    /// <param name="callBase">If true, non-abstract accessors call <c>base[i]</c>.</param>
    /// <param name="emittingType">
    /// Type that will declare the stub. When set and the indexer lives in
    /// another assembly, <c>protected internal</c> is emitted as
    /// <c>protected</c> (CS0507) on the member and on any restricted
    /// accessor. Omitted / same-assembly is unchanged.
    /// </param>
    /// <returns>Indexer declaration syntax.</returns>
    public static IndexerDeclarationSyntax CreateIndexerStub(
        IPropertySymbol indexer,
        bool explicitInterface,
        bool throwNotImplemented,
        bool callBase,
        INamedTypeSymbol? emittingType)
    {
        var indexerType = CreateMemberType(indexer.Type, indexer.ReturnsByRef, indexer.ReturnsByRefReadonly);
        var parameters = indexer.Parameters.Select(CreateParameter);
        var accessors = CreatePropertyAccessors(indexer, throwNotImplemented, callBase, emittingType);

        var indexerDecl = SyntaxFactory.IndexerDeclaration(indexerType)
            .WithParameterList(SyntaxFactory.BracketedParameterList(SyntaxFactory.SeparatedList(parameters)))
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)));

        if (explicitInterface && indexer.ContainingType != null)
        {
            indexerDecl = indexerDecl.WithExplicitInterfaceSpecifier(
                SyntaxFactory.ExplicitInterfaceSpecifier(
                    SyntaxFactory.ParseName(indexer.ContainingType.ToDisplayString())));
        }
        else
        {
            var modifiers = new List<SyntaxToken>();
            modifiers.AddRange(AccessibilityModifierTokens(
                OverrideAccessibility(indexer, emittingType)));

            if (NeedsOverrideModifier(indexer))
            {
                modifiers.Add(SyntaxFactory.Token(SyntaxKind.OverrideKeyword));
            }

            indexerDecl = indexerDecl.WithModifiers(SyntaxFactory.TokenList(modifiers));
        }

        indexerDecl = NullableFlowAttributeHelpers.WithNullableFlowAttributes(indexerDecl, indexer, emittingType);
        return indexerDecl.NormalizeWhitespace();
    }

    /// <summary>
    /// Creates an event stub for interface implementation or override
    /// with empty add/remove accessors. Same body shape as
    /// <c>ImplementAbstractOperation.CreateEventStub</c>.
    /// </summary>
    /// <param name="eventSymbol">The event to implement or override.</param>
    /// <param name="explicitInterface">If true, creates explicit interface implementation.</param>
    /// <param name="emittingType">
    /// Type that will declare the stub. When set and the event lives in
    /// another assembly, <c>protected internal</c> is emitted as
    /// <c>protected</c> (CS0507). Omitted / same-assembly is unchanged.
    /// </param>
    /// <returns>Event declaration syntax.</returns>
    public static EventDeclarationSyntax CreateEventStub(
        IEventSymbol eventSymbol,
        bool explicitInterface = false,
        INamedTypeSymbol? emittingType = null)
    {
        var eventType = SyntaxFactory.ParseTypeName(eventSymbol.Type.ToDisplayString());

        var addAccessor = SyntaxFactory.AccessorDeclaration(SyntaxKind.AddAccessorDeclaration)
            .WithBody(SyntaxFactory.Block());
        var removeAccessor = SyntaxFactory.AccessorDeclaration(SyntaxKind.RemoveAccessorDeclaration)
            .WithBody(SyntaxFactory.Block());

        var eventDecl = SyntaxFactory.EventDeclaration(eventType, eventSymbol.Name)
            .WithAccessorList(SyntaxFactory.AccessorList(
                SyntaxFactory.List(new[] { addAccessor, removeAccessor })));

        if (explicitInterface && eventSymbol.ContainingType != null)
        {
            eventDecl = eventDecl.WithExplicitInterfaceSpecifier(
                SyntaxFactory.ExplicitInterfaceSpecifier(
                    SyntaxFactory.ParseName(eventSymbol.ContainingType.ToDisplayString())));
        }
        else
        {
            // Overrides must keep the inherited accessibility (CS0507).
            // Interface members are public and must not use override (CS0115).
            // Across assemblies, protected internal must be protected.
            var modifiers = new List<SyntaxToken>();
            modifiers.AddRange(AccessibilityModifierTokens(
                OverrideAccessibility(eventSymbol, emittingType)));

            if (NeedsOverrideModifier(eventSymbol))
            {
                modifiers.Add(SyntaxFactory.Token(SyntaxKind.OverrideKeyword));
            }

            eventDecl = eventDecl.WithModifiers(SyntaxFactory.TokenList(modifiers));
        }

        return eventDecl.NormalizeWhitespace();
    }

    /// <summary>
    /// Converts a return type to its async equivalent.
    /// </summary>
    /// <param name="returnType">The original return type.</param>
    /// <returns>The async return type (Task or Task&lt;T&gt;).</returns>
    public static TypeSyntax ToAsyncReturnType(ITypeSymbol returnType)
    {
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            return SyntaxFactory.ParseTypeName("Task");
        }

        return SyntaxFactory.GenericName("Task")
            .WithTypeArgumentList(SyntaxFactory.TypeArgumentList(
                SyntaxFactory.SingletonSeparatedList<TypeSyntax>(
                    SyntaxFactory.ParseTypeName(returnType.ToDisplayString()))));
    }

    /// <summary>
    /// Creates a field declaration from a property.
    /// </summary>
    /// <param name="property">The property to back with a field.</param>
    /// <returns>Field declaration syntax.</returns>
    public static FieldDeclarationSyntax CreateBackingField(IPropertySymbol property)
    {
        var fieldName = "_" + char.ToLowerInvariant(property.Name[0]) + property.Name.Substring(1);
        var fieldType = SyntaxFactory.ParseTypeName(property.Type.ToDisplayString());

        return SyntaxFactory.FieldDeclaration(
            SyntaxFactory.VariableDeclaration(fieldType)
                .WithVariables(SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.VariableDeclarator(fieldName))))
            .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PrivateKeyword)))
            .NormalizeWhitespace();
    }

    /// <summary>
    /// Creates a property from a field (encapsulation).
    /// </summary>
    /// <param name="field">The field to encapsulate.</param>
    /// <param name="propertyName">Name for the property.</param>
    /// <param name="readOnly">If true, creates read-only property.</param>
    /// <returns>Property declaration syntax.</returns>
    public static PropertyDeclarationSyntax CreatePropertyFromField(
        IFieldSymbol field,
        string propertyName,
        bool readOnly = false)
    {
        var propertyType = SyntaxFactory.ParseTypeName(field.Type.ToDisplayString());

        var getAccessor = SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
            .WithBody(SyntaxFactory.Block(
                SyntaxFactory.ReturnStatement(CreateEscapedIdentifierName(field.Name))));

        var accessors = new List<AccessorDeclarationSyntax> { getAccessor };

        if (!readOnly && !field.IsReadOnly)
        {
            var setAccessor = SyntaxFactory.AccessorDeclaration(SyntaxKind.SetAccessorDeclaration)
                .WithBody(SyntaxFactory.Block(
                    SyntaxFactory.ExpressionStatement(
                        SyntaxFactory.AssignmentExpression(
                            SyntaxKind.SimpleAssignmentExpression,
                            CreateEscapedIdentifierName(field.Name),
                            SyntaxFactory.IdentifierName("value")))));
            accessors.Add(setAccessor);
        }

        return SyntaxFactory.PropertyDeclaration(propertyType, propertyName)
            .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PublicKeyword)))
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)))
            .NormalizeWhitespace();
    }

    /// <summary>
    /// Creates an <see cref="IdentifierNameSyntax"/> for a symbol name,
    /// emitting a verbatim <c>@</c> prefix when the name is a reserved
    /// keyword (e.g. symbol name <c>class</c> becomes <c>@class</c>).
    /// </summary>
    internal static IdentifierNameSyntax CreateEscapedIdentifierName(string name) =>
        SyntaxFactory.IdentifierName(EscapedIdentifier(name));

    /// <summary>
    /// Source text for <paramref name="name"/> as an identifier: <c>@name</c>
    /// when the name is a reserved keyword, otherwise the name unchanged.
    /// Used where generated code is built as text (e.g. interpolation holes).
    /// </summary>
    internal static string EscapedIdentifierText(string name) =>
        EscapedIdentifier(name).Text;

    /// <summary>
    /// Creates an interface declaration with extracted members.
    /// When <paramref name="sourceType"/> is generic, the interface
    /// receives the same type parameters and constraints so members
    /// that refer to those parameters stay bound (#1395).
    /// </summary>
    /// <param name="interfaceName">Name of the interface.</param>
    /// <param name="members">Members to include in interface.</param>
    /// <param name="sourceType">The selected type declaration, used when
    /// <paramref name="sourceSymbol"/> is omitted.</param>
    /// <param name="sourceSymbol">When provided, type parameters and
    /// constraints are taken from any partial part of this symbol (#3648).</param>
    /// <returns>Interface declaration syntax.</returns>
    public static InterfaceDeclarationSyntax CreateInterfaceDeclaration(
        string interfaceName,
        IEnumerable<ISymbol> members,
        TypeDeclarationSyntax? sourceType = null,
        INamedTypeSymbol? sourceSymbol = null)
    {
        var memberSyntax = new List<MemberDeclarationSyntax>();

        foreach (var member in members)
        {
            MemberDeclarationSyntax? syntax = member switch
            {
                IMethodSymbol method => CreateInterfaceMethod(method),
                IPropertySymbol { IsIndexer: true } indexer => CreateInterfaceIndexer(indexer),
                IPropertySymbol prop => CreateInterfaceProperty(prop),
                IEventSymbol evt => CreateInterfaceEvent(evt),
                _ => null
            };

            if (syntax != null)
            {
                memberSyntax.Add(syntax);
            }
        }

        var declaration = SyntaxFactory.InterfaceDeclaration(
                EscapedIdentifier(SyntaxIdentifierValidation.NormalizeIdentifier(interfaceName)))
            .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PublicKeyword)))
            .WithMembers(SyntaxFactory.List(memberSyntax));

        TypeParameterListSyntax? typeParameterList = null;
        SyntaxList<TypeParameterConstraintClauseSyntax> constraintClauses = default;

        if (sourceSymbol is { TypeParameters.Length: > 0 })
        {
            TypeDeclarationSyntax? syntaxWithParameters = null;
            TypeDeclarationSyntax? syntaxWithConstraints = null;
            foreach (var syntaxRef in sourceSymbol.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is not TypeDeclarationSyntax typeSyntax
                    || typeSyntax.TypeParameterList is not { Parameters.Count: > 0 })
                {
                    continue;
                }

                syntaxWithParameters ??= typeSyntax;
                if (typeSyntax.ConstraintClauses.Count > 0)
                {
                    syntaxWithConstraints = typeSyntax;
                    break;
                }
            }

            typeParameterList = syntaxWithParameters?.TypeParameterList
                ?? SyntaxFactory.TypeParameterList(
                    SyntaxFactory.SeparatedList(
                        sourceSymbol.TypeParameters.Select(tp =>
                            SyntaxFactory.TypeParameter(EscapedIdentifier(tp.Name)))));
            constraintClauses = syntaxWithConstraints?.ConstraintClauses
                ?? syntaxWithParameters?.ConstraintClauses
                ?? default;
        }
        else if (sourceType?.TypeParameterList is { Parameters.Count: > 0 })
        {
            typeParameterList = sourceType.TypeParameterList;
            constraintClauses = sourceType.ConstraintClauses;
        }

        if (typeParameterList is { Parameters.Count: > 0 })
        {
            // Parse a dummy interface so the type-parameter list and
            // constraint clauses are new nodes, not aliases of the
            // source type's (a node cannot appear twice in one tree).
            var constraints = constraintClauses.Count == 0
                ? string.Empty
                : " " + string.Join(" ", constraintClauses.Select(clause => clause.ToString()));
            var parsed = SyntaxFactory.ParseMemberDeclaration(
                $"interface Dummy{typeParameterList}{constraints} {{ }}") as InterfaceDeclarationSyntax;
            if (parsed?.TypeParameterList != null)
            {
                declaration = declaration
                    .WithTypeParameterList(parsed.TypeParameterList)
                    .WithConstraintClauses(parsed.ConstraintClauses);
            }
        }

        return declaration.NormalizeWhitespace();
    }

    /// <summary>
    /// Base-list name for an extracted interface, including type
    /// arguments when <paramref name="sourceType"/> is generic
    /// (<c>IBox&lt;T&gt;</c>, #1395).
    /// </summary>
    public static string CreateInterfaceImplementationName(
        string interfaceName,
        INamedTypeSymbol sourceType)
    {
        var name = EscapedIdentifierText(SyntaxIdentifierValidation.NormalizeIdentifier(interfaceName));
        if (sourceType.TypeParameters.Length == 0)
            return name;

        var arguments = string.Join(
            ", ",
            sourceType.TypeParameters.Select(typeParameter => EscapedIdentifierText(typeParameter.Name)));
        return $"{name}<{arguments}>";
    }

    private static MethodDeclarationSyntax CreateInterfaceMethod(IMethodSymbol method)
    {
        // Preserve out / ref / in / ref readonly on interface parameters
        // so the existing implementation still matches (CS0535). #1178
        var parameters = method.Parameters.Select(CreateParameter);

        // Preserve ref / ref readonly returns so the implementation still
        // matches the interface (CS8152). #1187
        var returnType = CreateMemberType(method.ReturnType, method.ReturnsByRef, method.ReturnsByRefReadonly);

        // EscapedIdentifier so a member named `class` is emitted as `@class`
        // (bare `int class();` is CS1519 / CS1001). #1297
        var methodDecl = SyntaxFactory.MethodDeclaration(returnType, EscapedIdentifier(method.Name))
            .WithAttributeLists(UnscopedRefAttributeLists(method))
            .WithParameterList(SyntaxFactory.ParameterList(SyntaxFactory.SeparatedList(parameters)))
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));

        // Copy nullable flow attributes (member-level and [return: ...]) so
        // the class still matches its new interface (CS8767) (#3399).
        methodDecl = NullableFlowAttributeHelpers.WithNullableFlowAttributes(methodDecl, method);

        if (method.TypeParameters.Length > 0)
        {
            // EscapedIdentifier so M<@class> is emitted as M<@class>, not M<class> (#1310).
            var typeParams = method.TypeParameters.Select(tp =>
                SyntaxFactory.TypeParameter(EscapedIdentifier(tp.Name)));
            methodDecl = methodDecl.WithTypeParameterList(
                SyntaxFactory.TypeParameterList(SyntaxFactory.SeparatedList(typeParams)));

            // Copy method-level where clauses so the implementing method
            // still matches the interface (CS0425). #1200
            var constraintClauses = GetMethodConstraintClauses(method);
            if (constraintClauses.Count > 0)
                methodDecl = methodDecl.WithConstraintClauses(constraintClauses);
        }

        return methodDecl;
    }

    private static SyntaxList<TypeParameterConstraintClauseSyntax> GetMethodConstraintClauses(IMethodSymbol method)
    {
        foreach (var syntaxRef in method.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not MethodDeclarationSyntax { ConstraintClauses.Count: > 0 } syntax)
                continue;

            var clauses = syntax.ConstraintClauses
                .Select(clause => clause.WithoutTrivia().WithLeadingTrivia(SyntaxFactory.Space));
            return SyntaxFactory.List(clauses);
        }

        return default;
    }

    private static PropertyDeclarationSyntax CreateInterfaceProperty(IPropertySymbol property)
    {
        var accessors = new List<AccessorDeclarationSyntax>();

        if (property.GetMethod != null)
        {
            accessors.Add(WithOptionalUnscopedRef(
                SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
                property,
                property.GetMethod));
        }

        if (property.SetMethod != null)
        {
            accessors.Add(WithOptionalUnscopedRef(
                SyntaxFactory.AccessorDeclaration(SyntaxKind.SetAccessorDeclaration)
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
                property.SetMethod));
        }

        var propertyDecl = SyntaxFactory.PropertyDeclaration(
                CreateMemberType(property.Type, property.ReturnsByRef, property.ReturnsByRefReadonly),
                EscapedIdentifier(property.Name))
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors)));
        if (HasUnscopedRef(property))
            propertyDecl = propertyDecl.WithAttributeLists(UnscopedRefAttributeLists(property));

        // Copy nullable flow attributes ([AllowNull], [MaybeNull], ...) (#3399).
        propertyDecl = NullableFlowAttributeHelpers.WithNullableFlowAttributes(propertyDecl, property);
        return propertyDecl;
    }

    /// <summary>
    /// Interface indexer: <c>this[params] { get; set; }</c> with the real
    /// parameter list / <c>RefKind</c> and <c>ref</c> / <c>ref readonly</c>
    /// return kind. Only publicly accessible accessors are emitted so a
    /// private setter cannot become a public interface <c>set;</c>. An
    /// init-only setter is emitted as <c>init;</c>. Ordinary properties
    /// stay on <see cref="CreateInterfaceProperty"/>.
    /// </summary>
    private static IndexerDeclarationSyntax? CreateInterfaceIndexer(IPropertySymbol indexer)
    {
        var accessors = new List<AccessorDeclarationSyntax>();

        if (IsPublicInterfaceAccessor(indexer.GetMethod))
        {
            accessors.Add(WithOptionalUnscopedRef(
                SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
                indexer,
                indexer.GetMethod));
        }

        if (IsPublicInterfaceAccessor(indexer.SetMethod))
        {
            var kind = indexer.SetMethod!.IsInitOnly
                ? SyntaxKind.InitAccessorDeclaration
                : SyntaxKind.SetAccessorDeclaration;
            accessors.Add(WithOptionalUnscopedRef(
                SyntaxFactory.AccessorDeclaration(kind)
                    .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
                indexer.SetMethod));
        }

        if (accessors.Count == 0)
            return null;

        var parameters = indexer.Parameters.Select(CreateParameter);
        // Copy nullable flow attributes onto the interface indexer (#3399).
        return NullableFlowAttributeHelpers.WithNullableFlowAttributes(
            SyntaxFactory.IndexerDeclaration(
                CreateMemberType(indexer.Type, indexer.ReturnsByRef, indexer.ReturnsByRefReadonly))
            .WithParameterList(SyntaxFactory.BracketedParameterList(SyntaxFactory.SeparatedList(parameters)))
            .WithAccessorList(SyntaxFactory.AccessorList(SyntaxFactory.List(accessors))),
            indexer);
    }

    private static bool IsPublicInterfaceAccessor(IMethodSymbol? accessor) =>
        accessor is { DeclaredAccessibility: Accessibility.Public };

    /// <summary>
    /// Copies <c>[UnscopedRef]</c> onto a generated interface member or accessor
    /// so a struct implementation that already has the attribute does not fail
    /// CS9102 (#3192).
    /// </summary>
    private static AccessorDeclarationSyntax WithOptionalUnscopedRef(
        AccessorDeclarationSyntax accessor,
        params ISymbol?[] sources)
    {
        var source = sources.FirstOrDefault(HasUnscopedRef);
        return source == null ? accessor : accessor.WithAttributeLists(UnscopedRefAttributeLists(source));
    }

    private static SyntaxList<AttributeListSyntax> UnscopedRefAttributeLists(ISymbol symbol)
    {
        if (!HasUnscopedRef(symbol))
            return default;

        return SyntaxFactory.SingletonList(
            SyntaxFactory.AttributeList(
                SyntaxFactory.SingletonSeparatedList(
                    SyntaxFactory.Attribute(
                        SyntaxFactory.ParseName("System.Diagnostics.CodeAnalysis.UnscopedRef")))));
    }

    internal static bool HasUnscopedRef(ISymbol? symbol)
    {
        if (symbol == null)
            return false;

        return symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass is
            {
                Name: "UnscopedRefAttribute",
                ContainingNamespace.Name: "CodeAnalysis",
                ContainingNamespace.ContainingNamespace.Name: "Diagnostics",
                ContainingNamespace.ContainingNamespace.ContainingNamespace.Name: "System"
            });
    }

    private static EventDeclarationSyntax CreateInterfaceEvent(IEventSymbol eventSymbol)
    {
        // Interface events use field syntax
        return SyntaxFactory.EventDeclaration(
                SyntaxFactory.ParseTypeName(eventSymbol.Type.ToDisplayString()),
                EscapedIdentifier(eventSymbol.Name))
            .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken));
    }

    /// <summary>
    /// Interface members are abstract but must be implemented without
    /// <c>override</c> (CS0115). Abstract-class / virtual / override
    /// members still need <c>override</c>.
    /// </summary>
    private static bool NeedsOverrideModifier(ISymbol member) =>
        member.ContainingType?.TypeKind != TypeKind.Interface
        && (member.IsAbstract || member.IsVirtual || member.IsOverride);

    /// <summary>
    /// Builds <c>this.<paramref name="memberName"/></c> as a simple member
    /// access with a <c>this</c> receiver. Used by generate_tostring,
    /// generate_equals_hashcode, and generate_constructor so a member reference
    /// is not shadowed by a parameter or local of the same name. Reserved
    /// keyword names (e.g. a field declared as <c>@event</c>, whose symbol
    /// name is <c>event</c>) keep the verbatim <c>@</c> prefix so the output
    /// parses (#3475); contextual keywords stay bare.
    /// </summary>
    internal static MemberAccessExpressionSyntax ThisMemberAccess(string memberName) =>
        SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.ThisExpression(),
            CreateEscapedIdentifierName(memberName));

    /// <summary>
    /// Identifier token for <paramref name="name"/>, emitted as a verbatim
    /// <c>@name</c> token when the bare name is a reserved C# keyword
    /// (contextual keywords stay bare). The single escaping point for symbol
    /// names turned into generated identifiers: member accesses, parameter
    /// names, <c>other.Member</c> and bare member references (#3475).
    /// </summary>
    internal static SyntaxToken EscapedIdentifier(string name)
    {
        var bare = name.StartsWith('@') && name.Length > 1 ? name[1..] : name;
        return SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(bare))
            ? SyntaxFactory.VerbatimIdentifier(
                SyntaxFactory.TriviaList(), bare, bare, SyntaxFactory.TriviaList())
            : SyntaxFactory.Identifier(name);
    }

    /// <summary>
    /// Same-assembly: keep <see cref="ISymbol.DeclaredAccessibility"/>.
    /// Cross-assembly <c>protected internal</c> becomes <c>protected</c>
    /// (CS0507). Other accessibilities are unchanged.
    /// </summary>
    internal static Accessibility OverrideAccessibility(ISymbol member, INamedTypeSymbol? emittingType)
    {
        var accessibility = member.DeclaredAccessibility;
        if (emittingType == null)
            return accessibility;
        if (accessibility != Accessibility.ProtectedOrInternal)
            return accessibility;
        if (SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, emittingType.ContainingAssembly))
            return accessibility;
        return Accessibility.Protected;
    }

    private static TypeSyntax CreateMemberType(ITypeSymbol type, bool returnsByRef, bool returnsByRefReadonly)
    {
        var inner = SyntaxFactory.ParseTypeName(type.ToDisplayString());
        if (returnsByRefReadonly)
        {
            return SyntaxFactory.RefType(
                SyntaxFactory.Token(SyntaxKind.RefKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                SyntaxFactory.Token(SyntaxKind.ReadOnlyKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                inner);
        }

        if (returnsByRef)
        {
            return SyntaxFactory.RefType(
                SyntaxFactory.Token(SyntaxKind.RefKeyword).WithTrailingTrivia(SyntaxFactory.Space),
                inner);
        }

        return inner;
    }

    private static List<AccessorDeclarationSyntax> CreatePropertyAccessors(
        IPropertySymbol property,
        bool throwNotImplemented,
        bool callBase,
        INamedTypeSymbol? emittingType = null)
    {
        var accessors = new List<AccessorDeclarationSyntax>();
        var useBase = callBase && !property.IsAbstract;
        var propertyAccessibility = OverrideAccessibility(property, emittingType);

        if (property.GetMethod != null)
        {
            var getBody = useBase
                ? CreateBasePropertyGetBody(property)
                : ThrowNotImplementedBodyHelpers.RequiresThrowBody(property, throwNotImplemented)
                    || NullableFlowAttributeHelpers.HasGetterPostconditionAttributes(property, emittingType)
                    ? CreateThrowNotImplementedBody()
                    : CreateDefaultReturnBody(property.Type);
            accessors.Add(WithOverrideAccessorModifiers(
                SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                    .WithBody(getBody),
                property.GetMethod,
                propertyAccessibility,
                emittingType));
        }

        if (property.SetMethod != null)
        {
            var setBody = useBase
                ? CreateBasePropertySetBody(property)
                : throwNotImplemented
                    ? CreateThrowNotImplementedBody()
                    : SyntaxFactory.Block();
            accessors.Add(WithOverrideAccessorModifiers(
                SyntaxFactory.AccessorDeclaration(SyntaxKind.SetAccessorDeclaration)
                    .WithBody(setBody),
                property.SetMethod,
                propertyAccessibility,
                emittingType));
        }

        return accessors;
    }

    /// <summary>
    /// Emits an accessor modifier only when it is more restricted than the
    /// (possibly CS0507-reduced) property. Cross-assembly
    /// <c>protected internal</c> becomes <c>protected</c>.
    /// </summary>
    private static AccessorDeclarationSyntax WithOverrideAccessorModifiers(
        AccessorDeclarationSyntax declaration,
        IMethodSymbol accessor,
        Accessibility propertyAccessibility,
        INamedTypeSymbol? emittingType)
    {
        var accessorAccessibility = OverrideAccessibility(accessor, emittingType);
        if (accessorAccessibility == Accessibility.NotApplicable
            || accessorAccessibility == propertyAccessibility)
        {
            return declaration;
        }

        return declaration.WithModifiers(
            SyntaxFactory.TokenList(AccessibilityModifierTokens(accessorAccessibility)));
    }

    private static ExpressionSyntax CreateBasePropertyAccess(IPropertySymbol property)
    {
        if (property.IsIndexer)
        {
            var arguments = property.Parameters.Select(CreateBaseCallArgument);
            return SyntaxFactory.ElementAccessExpression(
                SyntaxFactory.BaseExpression(),
                SyntaxFactory.BracketedArgumentList(SyntaxFactory.SeparatedList(arguments)));
        }

        return SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.BaseExpression(),
            SyntaxFactory.IdentifierName(property.Name));
    }

    private static BlockSyntax CreateBasePropertyGetBody(IPropertySymbol property) =>
        SyntaxFactory.Block(SyntaxFactory.ReturnStatement(CreateBasePropertyAccess(property)));

    private static BlockSyntax CreateBasePropertySetBody(IPropertySymbol property) =>
        SyntaxFactory.Block(
            SyntaxFactory.ExpressionStatement(
                SyntaxFactory.AssignmentExpression(
                    SyntaxKind.SimpleAssignmentExpression,
                    CreateBasePropertyAccess(property),
                    SyntaxFactory.IdentifierName("value"))));

    private static BlockSyntax CreateThrowNotImplementedBody()
    {
        return SyntaxFactory.Block(
            SyntaxFactory.ThrowStatement(
                SyntaxFactory.ObjectCreationExpression(
                    SyntaxFactory.IdentifierName("NotImplementedException"))
                .WithArgumentList(SyntaxFactory.ArgumentList())));
    }

    private static ParameterSyntax CreateParameter(IParameterSymbol parameter)
    {
        // EscapedIdentifier so a keyword param such as @string is emitted as @string, not string (#1177).
        var syntax = SyntaxFactory.Parameter(EscapedIdentifier(parameter.Name))
            .WithType(SyntaxFactory.ParseTypeName(parameter.Type.ToDisplayString())
                .WithTrailingTrivia(SyntaxFactory.Space));

        var modifiers = RefKindParameterModifiers(parameter.RefKind);
        // params spans are implicitly scoped. Emitting both, in this order,
        // is `scoped params` (CS1001). `params` alone is enough. #1194
        if (EmitsScopedModifier(parameter) && !parameter.IsParams)
            modifiers = modifiers.Insert(0, SyntaxFactory.Token(SyntaxKind.ScopedKeyword));
        // Preserve params so the implementing method still matches (CS1501). #1194
        if (parameter.IsParams)
            modifiers = modifiers.Add(SyntaxFactory.Token(SyntaxKind.ParamsKeyword));
        if (modifiers.Count > 0)
            syntax = syntax.WithModifiers(modifiers);

        // Copy parameter-level [UnscopedRef] onto regenerated parameters
        // (methods and indexers). Member-level copy is #3192. #3576
        if (HasUnscopedRef(parameter))
            syntax = syntax.WithAttributeLists(UnscopedRefAttributeLists(parameter));

        syntax = NullableFlowAttributeHelpers.WithNullableFlowAttributes(syntax, parameter);

        // Copy explicit defaults so interface-typed callers can still omit
        // the argument (CS7036). #1195
        if (TryGetParameterDefault(parameter, out var defaultClause))
            syntax = syntax.WithDefault(defaultClause);

        return syntax;
    }

    /// <summary>
    /// The <c>= ...</c> clause for a parameter with an explicit default.
    /// A plain literal, <c>default</c>, numeric suffix, unary sign, or
    /// cast of those is copied from the declaring syntax. Any other
    /// expression (an unqualified const such as <c>int n = K</c>) is
    /// rebuilt from <see cref="IParameterSymbol.ExplicitDefaultValue"/>
    /// so the generated signature does not depend on identifiers that
    /// are out of scope (CS0103) or inaccessible (CS0122). #1195
    /// </summary>
    internal static bool TryGetParameterDefault(
        IParameterSymbol parameter,
        out EqualsValueClauseSyntax defaultClause)
    {
        defaultClause = null!;
        if (!parameter.HasExplicitDefaultValue)
            return false;

        foreach (var syntaxRef in parameter.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not ParameterSyntax { Default: { } clause })
                continue;

            if (IsCopyableDefaultExpression(clause.Value))
            {
                defaultClause = clause.WithoutTrivia();
                return true;
            }

            return TryCreateDefaultFromExplicitValue(parameter, out defaultClause);
        }

        return TryCreateDefaultFromExplicitValue(parameter, out defaultClause);
    }

    /// <summary>
    /// Defaults that stay in scope on a generated interface: literals
    /// (including <c>null</c>, <c>default</c>, and suffixed numbers),
    /// unary <c>+</c>/<c>-</c>, parentheses, and casts of those.
    /// Identifier references such as a class const are not copyable.
    /// </summary>
    private static bool IsCopyableDefaultExpression(ExpressionSyntax expression) =>
        expression switch
        {
            LiteralExpressionSyntax => true,
            DefaultExpressionSyntax => true,
            PrefixUnaryExpressionSyntax
            {
                RawKind: (int)SyntaxKind.UnaryMinusExpression or (int)SyntaxKind.UnaryPlusExpression
            } unary => IsCopyableDefaultExpression(unary.Operand),
            ParenthesizedExpressionSyntax parenthesized =>
                IsCopyableDefaultExpression(parenthesized.Expression),
            CastExpressionSyntax cast => IsCopyableDefaultExpression(cast.Expression),
            CheckedExpressionSyntax checkedExpression =>
                IsCopyableDefaultExpression(checkedExpression.Expression),
            _ => false
        };

    private static bool TryCreateDefaultFromExplicitValue(
        IParameterSymbol parameter,
        out EqualsValueClauseSyntax defaultClause)
    {
        defaultClause = null!;
        object? value;
        try
        {
            value = parameter.ExplicitDefaultValue;
        }
        catch (InvalidOperationException)
        {
            return false;
        }

        var type = parameter.Type;
        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && type is INamedTypeSymbol { TypeArguments.Length: 1 } nullable)
        {
            type = nullable.TypeArguments[0];
        }

        var expression = CreateConstantExpression(value, type);
        if (expression is null)
            return false;

        defaultClause = SyntaxFactory.EqualsValueClause(expression);
        return true;
    }

    private static ExpressionSyntax? CreateConstantExpression(object? value, ITypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Enum && type is INamedTypeSymbol enumType)
            return CreateEnumConstantExpression(value, enumType);

        if (value is null)
            return SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression);

        return value switch
        {
            string s => SyntaxFactory.LiteralExpression(
                SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(s)),
            char c => SyntaxFactory.LiteralExpression(
                SyntaxKind.CharacterLiteralExpression, SyntaxFactory.Literal(c)),
            bool b => SyntaxFactory.LiteralExpression(
                b ? SyntaxKind.TrueLiteralExpression : SyntaxKind.FalseLiteralExpression),
            int i => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(i)),
            uint u => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(u)),
            long l => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(l)),
            ulong ul => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(ul)),
            byte by => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(by)),
            sbyte sb => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(sb)),
            short sh => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(sh)),
            ushort us => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(us)),
            float f => CreateFloatingConstant(f),
            double d => CreateFloatingConstant(d),
            decimal m => SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(m)),
            _ => null
        };
    }

    private static ExpressionSyntax CreateFloatingConstant(double value)
    {
        if (double.IsNaN(value))
            return SpecialFloatingConstant("double", "NaN");
        if (double.IsPositiveInfinity(value))
            return SpecialFloatingConstant("double", "PositiveInfinity");
        if (double.IsNegativeInfinity(value))
            return SpecialFloatingConstant("double", "NegativeInfinity");
        return SyntaxFactory.LiteralExpression(
            SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(value));
    }

    private static ExpressionSyntax CreateFloatingConstant(float value)
    {
        if (float.IsNaN(value))
            return SpecialFloatingConstant("float", "NaN");
        if (float.IsPositiveInfinity(value))
            return SpecialFloatingConstant("float", "PositiveInfinity");
        if (float.IsNegativeInfinity(value))
            return SpecialFloatingConstant("float", "NegativeInfinity");
        return SyntaxFactory.LiteralExpression(
            SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(value));
    }

    private static MemberAccessExpressionSyntax SpecialFloatingConstant(string typeName, string memberName) =>
        SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.IdentifierName(typeName),
            SyntaxFactory.IdentifierName(memberName));

    private static ExpressionSyntax CreateEnumConstantExpression(object? value, INamedTypeSymbol enumType)
    {
        var typeSyntax = SyntaxFactory.ParseTypeName(
            enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

        if (value is null)
            return SyntaxFactory.DefaultExpression(typeSyntax);

        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (field is { HasConstantValue: true, IsImplicitlyDeclared: false }
                && Equals(field.ConstantValue, value))
            {
                // EscapedIdentifier so Kind.@class is not emitted as Kind.class (CS1001).
                // typeSyntax comes from FullyQualifiedFormat, which already
                // EscapeKeywordIdentifiers, so enum @class is global::@class.
                return SyntaxFactory.MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    typeSyntax,
                    CreateEscapedIdentifierName(field.Name));
            }
        }

        var underlying = enumType.EnumUnderlyingType is { } underlyingType
            ? CreateConstantExpression(value, underlyingType)
            : null;
        return SyntaxFactory.CastExpression(
            typeSyntax,
            underlying ?? SyntaxFactory.LiteralExpression(
                SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(0)));
    }

    /// <summary>
    /// Whether a regenerated <paramref name="parameter"/> needs an explicit
    /// <c>scoped</c> keyword to keep the declared escape scope; dropping it
    /// on an override or implementation is CS8987 (#2404).
    /// <c>ScopedValue</c> covers <c>scoped</c> ref-struct values and the
    /// implicit scope of <c>params</c> spans. Callers that also emit
    /// <c>params</c> (the shared <see cref="CreateParameter"/> and
    /// <c>implement_abstract</c>) must not also emit <c>scoped</c>:
    /// <c>scoped params</c> is CS1001, and <c>params</c> alone is
    /// implicitly scoped. <c>ScopedRef</c> covers
    /// <c>scoped ref</c> / <c>scoped in</c> / <c>scoped ref readonly</c>;
    /// <c>out</c> is always implicitly scoped, so no keyword is emitted.
    /// </summary>
    internal static bool EmitsScopedModifier(IParameterSymbol parameter) =>
        parameter.ScopedKind switch
        {
            ScopedKind.ScopedValue => parameter.RefKind == RefKind.None,
            ScopedKind.ScopedRef => parameter.RefKind is RefKind.Ref or RefKind.In or RefKind.RefReadOnlyParameter,
            _ => false
        };

    internal static SyntaxTokenList RefKindParameterModifiers(RefKind refKind) =>
        refKind switch
        {
            RefKind.Ref => SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.RefKeyword)),
            RefKind.Out => SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.OutKeyword)),
            RefKind.In => SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.InKeyword)),
            RefKind.RefReadOnlyParameter => SyntaxFactory.TokenList(
                SyntaxFactory.Token(SyntaxKind.RefKeyword),
                SyntaxFactory.Token(SyntaxKind.ReadOnlyKeyword)),
            _ => default
        };

    private static IEnumerable<SyntaxToken> AccessibilityModifierTokens(Accessibility accessibility) =>
        accessibility switch
        {
            Accessibility.Private => new[] { SyntaxFactory.Token(SyntaxKind.PrivateKeyword) },
            Accessibility.Protected => new[] { SyntaxFactory.Token(SyntaxKind.ProtectedKeyword) },
            Accessibility.Internal => new[] { SyntaxFactory.Token(SyntaxKind.InternalKeyword) },
            Accessibility.ProtectedOrInternal => new[]
            {
                SyntaxFactory.Token(SyntaxKind.ProtectedKeyword),
                SyntaxFactory.Token(SyntaxKind.InternalKeyword)
            },
            Accessibility.ProtectedAndInternal => new[]
            {
                SyntaxFactory.Token(SyntaxKind.PrivateKeyword),
                SyntaxFactory.Token(SyntaxKind.ProtectedKeyword)
            },
            _ => new[] { SyntaxFactory.Token(SyntaxKind.PublicKeyword) }
        };

    private static BlockSyntax CreateBaseCallBody(IMethodSymbol method)
    {
        var arguments = method.Parameters.Select(CreateBaseCallArgument);

        var baseCall = SyntaxFactory.InvocationExpression(
            SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                SyntaxFactory.BaseExpression(),
                SyntaxFactory.IdentifierName(method.Name)))
            .WithArgumentList(SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(arguments)));

        if (method.ReturnsVoid)
        {
            return SyntaxFactory.Block(SyntaxFactory.ExpressionStatement(baseCall));
        }

        return SyntaxFactory.Block(SyntaxFactory.ReturnStatement(baseCall));
    }

    private static ArgumentSyntax CreateBaseCallArgument(IParameterSymbol parameter)
    {
        var argument = SyntaxFactory.Argument(SyntaxFactory.IdentifierName(parameter.Name));
        var keyword = RefKindArgumentKeyword(parameter.RefKind);
        return keyword.HasValue
            ? argument.WithRefKindKeyword(keyword.Value)
            : argument;
    }

    /// <summary>
    /// Call-site ref-kind keyword. <c>ref readonly</c> parameters are passed
    /// with <c>in</c> (the valid argument modifier).
    /// </summary>
    private static SyntaxToken? RefKindArgumentKeyword(RefKind refKind) =>
        refKind switch
        {
            RefKind.Ref => SyntaxFactory.Token(SyntaxKind.RefKeyword),
            RefKind.Out => SyntaxFactory.Token(SyntaxKind.OutKeyword),
            RefKind.In => SyntaxFactory.Token(SyntaxKind.InKeyword),
            RefKind.RefReadOnlyParameter => SyntaxFactory.Token(SyntaxKind.InKeyword),
            _ => null
        };

    /// <summary>
    /// Creates a default-return method / getter body: an empty block for
    /// <c>void</c>, <c>return null;</c> for reference types, and
    /// <c>return default(T);</c> for value types and type parameters.
    /// </summary>
    /// <param name="returnType">The method or accessor return type.</param>
    /// <returns>A block containing the default-return (or empty for void).</returns>
    public static BlockSyntax CreateDefaultReturnBody(ITypeSymbol returnType)
    {
        if (returnType.SpecialType == SpecialType.System_Void)
        {
            return SyntaxFactory.Block();
        }

        ExpressionSyntax defaultExpr;
        if (returnType.IsReferenceType)
        {
            defaultExpr = SyntaxFactory.LiteralExpression(SyntaxKind.NullLiteralExpression);
        }
        else
        {
            defaultExpr = SyntaxFactory.DefaultExpression(
                SyntaxFactory.ParseTypeName(returnType.ToDisplayString()));
        }

        return SyntaxFactory.Block(SyntaxFactory.ReturnStatement(defaultExpr));
    }
}
