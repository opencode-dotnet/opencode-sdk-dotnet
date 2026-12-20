using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using OpenCode.Sdk.Tools.Generator.Binding.Models;

namespace OpenCode.Sdk.Tools.Generator.Emission;

/// <summary>
/// Emits one public request record per query-carrying operation: derived records inherit the
/// <c>ListRequest</c> trio verbatim, flat records declare every bound query property.
/// </summary>
internal static class QueryRequestEmitter
{
    public static IReadOnlyList<GeneratedSource> Emit(IReadOnlyList<ClientPlan> clients, GeneratedNamespacePlan namespaces)
    {
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(namespaces);

        return Array.AsReadOnly(
        [
            .. clients
                .SelectMany(static client => client.Operations)
                .Where(static operation => operation.QueryRequest is { RidesRequestBody: false })
                .OrderBy(static operation => operation.QueryRequest!.TypeName, StringComparer.Ordinal)
                .Select(operation => EmitQueryRequest(operation, namespaces)),
        ]);
    }

    private static GeneratedSource EmitQueryRequest(OperationPlan operation, GeneratedNamespacePlan namespaces)
    {
        var queryRequest = operation.QueryRequest!;
        var declared = queryRequest.Properties.Where(static property => !property.IsInherited).ToArray();

        // A declared property named like the runtime printer wins the override's simple-name lookup,
        // so such a record names the printer in full.
        var printer = declared.Any(static property =>
                string.Equals(property.PropertyName, RecordPrinterSyntax.PrinterTypeName, StringComparison.Ordinal))
            ? SyntaxFactory.ParseName($"global::{namespaces.Internal}.{RecordPrinterSyntax.PrinterTypeName}")
            : null;
        var declaration = SyntaxFactory.RecordDeclaration(SyntaxFactory.Token(SyntaxKind.RecordKeyword), queryRequest.TypeName)
            .AddAttributeLists(ExperimentalAttributeSyntax.Emit(operation.ExperimentalDiagnostic))
            .WithModifiers(SyntaxFactory.TokenList(
                SyntaxFactory.Token(SyntaxKind.PublicKeyword),
                SyntaxFactory.Token(SyntaxKind.SealedKeyword)))
            .WithOpenBraceToken(SyntaxFactory.Token(SyntaxKind.OpenBraceToken))
            .WithCloseBraceToken(SyntaxFactory.Token(SyntaxKind.CloseBraceToken))
            .WithMembers(SyntaxFactory.List(
            [
                .. declared.Select(static property => EmitProperty(property)),
                .. EmitRedactingToString(queryRequest.TypeName, declared, printer),
            ]))
            .WithLeadingTrivia(DocumentationSyntax.Documentation(RequestDocumentation(operation)));
        if (queryRequest.DerivesFromListRequest)
        {
            declaration = declaration.WithBaseList(SyntaxFactory.BaseList(SyntaxFactory.SingletonSeparatedList<BaseTypeSyntax>(
                SyntaxFactory.SimpleBaseType(TypeSyntaxEmitter.EmitNamed("ListRequest")))));
        }

        // Every other query kind is a spine type in the client namespace; only a generated
        // enum lives with the models. A masked member prints through the runtime's record printer,
        // which needs the internal namespace's using unless the record names the printer in full.
        string[] usings =
        [
            .. queryRequest.Properties.Any(static property => property.Kind is QueryValueKind.Enum or QueryValueKind.EnumList)
                ? [namespaces.Models]
                : Array.Empty<string>(),
            .. printer is null && declared.Any(static property => property.IsRedacted) ? [namespaces.Internal] : Array.Empty<string>(),
        ];
        declaration = DocumentationSyntax.DocumentedType(declaration, queryRequest.Documentation);
        var unit = EmissionSyntax.CompilationUnit(namespaces.Public, usings, [declaration]);
        return EmissionSyntax.CreateSource(
            GeneratedPlacement.PathOf(GeneratedKind.OperationRecord, TypeHome.Family(operation.RouteContainerName), queryRequest.TypeName),
            unit);
    }

    internal static PropertyDeclarationSyntax EmitProperty(QueryPropertyPlan property)
    {
        var accessors = SyntaxFactory.AccessorList(SyntaxFactory.List(
        [
            SyntaxFactory.AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
            SyntaxFactory.AccessorDeclaration(SyntaxKind.InitAccessorDeclaration)
                .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)),
        ]));
        var modifiers = new List<SyntaxToken> { SyntaxFactory.Token(SyntaxKind.PublicKeyword), };
        if (property.IsRequired)
        {
            modifiers.Add(SyntaxFactory.Token(SyntaxKind.RequiredKeyword));
        }

        return SyntaxFactory.PropertyDeclaration(EmitPropertyType(property), property.PropertyName)
            .WithModifiers(SyntaxFactory.TokenList(modifiers))
            .WithAccessorList(accessors)
            .WithLeadingTrivia(DocumentationSyntax.Documentation(property.Description ?? (property.IsRequired
                ? $"Gets the required '{property.WireName}' query value."
                : $"Gets the '{property.WireName}' query value; the server default applies when unset.")));
    }

    /// <summary>A required parameter is carried non-nullable; an optional one stays nullable so an unset member is omitted.</summary>
    private static TypeSyntax EmitPropertyType(QueryPropertyPlan property)
    {
        var type = property.Kind switch
        {
            QueryValueKind.Text or QueryValueKind.RouteTail => SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.StringKeyword)),
            QueryValueKind.ListOrder => TypeSyntaxEmitter.EmitNamed("ListOrder"),
            QueryValueKind.BooleanText => SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.BoolKeyword)),
            QueryValueKind.SessionParentFilter => TypeSyntaxEmitter.EmitNamed("SessionParentFilter"),
            QueryValueKind.Location => TypeSyntaxEmitter.EmitNamed("LocationSelector"),
            QueryValueKind.Int32 => SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.IntKeyword)),
            QueryValueKind.Int64 => SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.LongKeyword)),
            QueryValueKind.Enum => EnumType(property),
            QueryValueKind.EnumList => TypeSyntaxEmitter.Generic("IReadOnlyList", EnumType(property)),
            _ => throw new InvalidOperationException($"Query value kind '{property.Kind}' has no property type."),
        };
        return property.IsRequired ? type : SyntaxFactory.NullableType(type);
    }

    private static TypeSyntax EnumType(QueryPropertyPlan property) => TypeSyntaxEmitter.EmitNamed(property.EnumTypeName
        ?? throw new InvalidOperationException($"Query property '{property.PropertyName}' has no enum type name."));

    /// <summary>
    /// A record with a masked query property prints itself (ADR-0028): its declared members in
    /// order, the masked ones through <c>RecordPrinter.Redact</c>, whatever their value kind. It
    /// overrides ToString rather than declaring PrintMembers, which a sealed record with no record
    /// base may only declare private (CS8879).
    /// </summary>
    private static IEnumerable<MemberDeclarationSyntax> EmitRedactingToString(string typeName, IReadOnlyList<QueryPropertyPlan> declared,
        NameSyntax? printer)
    {
        if (!declared.Any(static property => property.IsRedacted))
        {
            yield break;
        }

        yield return RecordPrinterSyntax.ToStringOverride(
            RecordPrinterSyntax.Format(typeName, declared.Select(property => RecordPrinterSyntax.Member(
                property.PropertyName,
                property.IsRedacted ? RecordPrinterSyntax.Redact(SyntaxFactory.IdentifierName(property.PropertyName), printer) : null)), printer),
            "Prints the record's members with its secret members masked.");
    }

    private static string RequestDocumentation(OperationPlan operation)
    {
        var summary = $"Shapes the '{operation.HttpMethod.ToUpperInvariant()} {operation.RouteTemplate}' query.";
        var inherited = operation.QueryRequest!.Properties
            .Where(static property => property.IsInherited && !string.IsNullOrWhiteSpace(property.Description))
            .Select(static property => $"'{property.WireName}': {property.Description}")
            .ToArray();
        return inherited.Length is 0 ? summary : $"{summary} {string.Join(' ', inherited)}";
    }
}
