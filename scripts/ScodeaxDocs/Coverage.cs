// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace ScodeaxDocs;

/// <summary>
/// Counts structural documentation coverage and reports missing or invalid contracts.
/// </summary>
internal sealed class Coverage
{
    /// <summary>
    /// Maps each documentation category to its satisfied and total requirements.
    /// </summary>
    private readonly SortedDictionary<string, (int Covered, int Total)> counts = new(StringComparer.Ordinal);

    /// <summary>
    /// Stores one message for each unmet documentation requirement.
    /// </summary>
    private readonly List<string> violations = [];

    /// <summary>
    /// Gets the number of declarations using resolved inherited documentation.
    /// </summary>
    private int inherited;

    /// <summary>
    /// Gets the number of documentation blocks that cannot be parsed as XML.
    /// </summary>
    private int invalidXml;

    /// <summary>
    /// Reports all documentation requirements for an eligible source file.
    /// </summary>
    /// <param name="source">Source to check.</param>
    /// <param name="model">Semantic model containing the source.</param>
    internal void Check(SourceFile source, SemanticModel model)
    {
        if (Repository.HeaderIssue(source) is { } headerIssue)
            violations.Add($"{source.Path}:1: {headerIssue}");

        var root = model.SyntaxTree.GetRoot();
        foreach (var node in root.DescendantNodes().OfType<MemberDeclarationSyntax>())
        {
            if (Describe(node) is not { } shape)
                continue;

            var symbol = model.GetDeclaredSymbol(node);
            var comments = Comments(node);
            if (node is TypeDeclarationSyntax type && type.Modifiers.Any(SyntaxKind.PartialKeyword) &&
                symbol is INamedTypeSymbol named)
            {
                var documentedParts = named.DeclaringSyntaxReferences.Select(reference => reference.GetSyntax())
                    .Where(part => Comments(part).Length > 0).ToArray();
                if (comments.Length == 0 && type.ParameterList is null && documentedParts.Length > 0)
                    continue;
                if (comments.Length > 0 && documentedParts.Length > 1)
                    Issue(node, "Duplicate XML documentation across partial type declarations");
            }

            var content = comments.Select(comment => ReadXml(comment, source.Path)).Where(xml => xml is not null)
                .Cast<XElement>().ToArray();
            if (comments.Length > 1)
                Issue(node, "Multiple XML documentation blocks");
            var documentation = content.SelectMany(xml => xml.Elements()).ToArray();
            var inheritance = documentation.Where(element => element.Name == "inheritdoc").ToArray();
            var inheritedContract = inheritance.Length == 1
                ? InheritedContract(model, symbol, comments, inheritance[0])
                : [];
            var inherits = inheritedContract.Length > 0;
            if (inheritance.Length > 0 && !inherits)
                Issue(node, "Invalid, ambiguous or unresolved <inheritdoc> contract");
            if (inherits)
                inherited++;

            foreach (var cref in comments.SelectMany(comment => comment.DescendantNodes()).OfType<XmlCrefAttributeSyntax>())
            {
                var info = model.GetSymbolInfo(cref.Cref);
                if (info.Symbol is null)
                    Issue(cref, $"Unresolved documentation reference '{cref.Cref}'");
            }

            foreach (var element in documentation.SelectMany(element => element.DescendantsAndSelf()))
            {
                if (element.Name.LocalName is "inheritdoc" or "include" or "list" or "listheader" or "item")
                    continue;
                if (!Meaningful(element))
                    Issue(node, $"Empty or placeholder <{element.Name}> documentation");
            }

            var summaries = documentation.Where(element => element.Name == "summary").ToArray();
            var summary = summaries.Length == 1 && Meaningful(summaries[0]) ||
                summaries.Length == 0 && inheritedContract.Any(element => element.Name == "summary" && Meaningful(element));
            Record(shape.Category, summary, shape.Count);
            if (!summary)
                Issue(node, summaries.Length > 1 ? "Duplicate <summary> documentation" : $"Missing meaningful {shape.Category} <summary>");
            if (node is TypeDeclarationSyntax { ParameterList: not null })
                Record("Constructors", summary);

            CheckNames("param", "Parameters", shape.Parameters, documentation, inheritedContract, node);
            CheckNames("typeparam", "Generic parameters", shape.TypeParameters, documentation, inheritedContract, node);

            var returns = documentation.Where(element => element.Name == "returns").ToArray();
            if (ReturnsValue(shape, symbol))
            {
                var hasReturns = returns.Length == 1 && Meaningful(returns[0]) ||
                    returns.Length == 0 && inheritedContract.Any(element => element.Name == "returns" && Meaningful(element));
                Record("Return values", hasReturns);
                if (!hasReturns)
                    Issue(node, returns.Length > 1 ? "Duplicate <returns> documentation" : "Missing meaningful <returns> documentation");
            }
            else if (returns.Length > 0)
            {
                Issue(node, "<returns> is inapplicable to this declaration");
            }
        }
    }

    /// <summary>
    /// Writes categorized coverage counts and location-ordered violations.
    /// </summary>
    /// <returns>Zero when verification passes, or one when violations remain.</returns>
    internal int Report()
    {
        foreach (var issue in violations)
            Console.WriteLine(issue);
        foreach (var name in new[] { "Classes", "Constants", "Constructors", "Delegates", "Enum members",
            "Enumerations", "Events", "Fields", "Generic parameters", "Interfaces", "Methods", "Parameters",
            "Properties", "Records", "Return values", "Structs" })
        {
            var (covered, total) = counts.GetValueOrDefault(name);
            Console.WriteLine($"{name}: {covered}/{total}");
        }
        var count = counts.Values.Sum(value => value.Total);
        var passed = counts.Values.Sum(value => value.Covered);
        var percentage = (count == 0 ? 100 : 100.0 * passed / count).ToString("0.00", CultureInfo.InvariantCulture);
        Console.WriteLine($"Structural coverage: {passed}/{count} ({percentage}%)");
        Console.WriteLine($"Inherited documentation: {inherited}");
        Console.WriteLine($"Invalid XML documentation: {invalidXml}");
        Console.WriteLine($"Documentation violations: {violations.Count}");
        return violations.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// Checks names and descriptions against declared value or type parameters.
    /// </summary>
    /// <param name="tag">XML element to inspect.</param>
    /// <param name="category">Name of the coverage counter.</param>
    /// <param name="expected">Parameter names from the declaration.</param>
    /// <param name="documentation">Elements written at the declaration.</param>
    /// <param name="inheritedContract">Elements supplied by a resolved inheritance target.</param>
    /// <param name="node">Declaration to report in findings.</param>
    private void CheckNames(string tag, string category, string[] expected, XElement[] documentation,
        XElement[] inheritedContract, SyntaxNode node)
    {
        var tags = documentation.Where(element => element.Name == tag).ToLookup(element => (string?)element.Attribute("name"));
        foreach (var name in expected)
        {
            var matching = tags[name].ToArray();
            var covered = matching.Length == 1 && Meaningful(matching[0]) || matching.Length == 0 &&
                inheritedContract.Any(element => element.Name == tag && (string?)element.Attribute("name") == name && Meaningful(element));
            Record(category, covered);
            if (!covered)
                Issue(node, matching.Length > 1 ? $"Duplicate <{tag}> for '{name}'" : $"Missing meaningful <{tag}> for '{name}'");
        }
        foreach (var group in tags.Where(group => !expected.Contains(group.Key, StringComparer.Ordinal)))
            Issue(node, $"Unknown <{tag}> name '{group.Key}'");
    }

    /// <summary>
    /// Records satisfied and total requirements in the selected category.
    /// </summary>
    /// <param name="category">Name of the requirement category.</param>
    /// <param name="covered">Whether the requirement was satisfied.</param>
    /// <param name="amount">Number of symbols described by the declaration.</param>
    private void Record(string category, bool covered, int amount = 1)
    {
        var previous = counts.GetValueOrDefault(category);
        counts[category] = (previous.Covered + (covered ? amount : 0), previous.Total + amount);
    }

    /// <summary>
    /// Records a source location and its documentation finding.
    /// </summary>
    /// <param name="node">Syntax at the reported location.</param>
    /// <param name="message">Description of the unmet requirement.</param>
    private void Issue(SyntaxNode node, string message)
    {
        var location = node.GetLocation().GetLineSpan();
        violations.Add($"{location.Path}:{location.StartLinePosition.Line + 1}: {message}");
    }

    /// <summary>
    /// Gets the XML comment blocks attached to a declaration.
    /// </summary>
    /// <param name="node">Declaration with leading trivia.</param>
    /// <returns>Structured documentation comments in lexical order.</returns>
    private static DocumentationCommentTriviaSyntax[] Comments(SyntaxNode node) =>
        node.GetLeadingTrivia().Select(trivia => trivia.GetStructure()).OfType<DocumentationCommentTriviaSyntax>().ToArray();

    /// <summary>
    /// Parses the XML content after removing the C# comment exterior tokens.
    /// </summary>
    /// <param name="comment">Roslyn documentation comment.</param>
    /// <param name="path">Repository-relative source path.</param>
    /// <returns>The wrapper holding XML elements, or null for malformed input.</returns>
    private XElement? ReadXml(DocumentationCommentTriviaSyntax comment, string path)
    {
        var content = string.Concat(comment.Content.Select(part => part.ReplaceTrivia(
            part.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.DocumentationCommentExteriorTrivia)),
            (_, _) => default).ToFullString()));
        try
        {
            if (comment.ContainsDiagnostics)
                throw new XmlException("The compiler flagged malformed XML.");
            return XElement.Parse($"<documentation>{content}</documentation>");
        }
        catch (XmlException exception)
        {
            invalidXml++;
            var line = comment.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            violations.Add($"{path}:{line}: Invalid XML documentation ({exception.Message})");
            return null;
        }
    }

    /// <summary>
    /// Identifies substantive text and meaningful references in an XML element.
    /// </summary>
    /// <param name="element">Documentation element to inspect.</param>
    /// <returns>Whether the element contains more than a known placeholder.</returns>
    private static bool Meaningful(XElement element)
    {
        var text = element.Value.Trim().TrimEnd('.', ':', ';', '!', '?').ToUpperInvariant();
        if (text is "TODO" or "TBD" or "FIXME" or "SUMMARY" or "DESCRIPTION" or "N/A" or "NOT DOCUMENTED" or "PLACEHOLDER" ||
            text.StartsWith("TODO ", StringComparison.Ordinal) || text.StartsWith("TODO:", StringComparison.Ordinal) ||
            text.StartsWith("FIXME:", StringComparison.Ordinal) || text.StartsWith("TBD:", StringComparison.Ordinal))
            return false;

        return text.Length > 0 || element.DescendantsAndSelf().Any(child =>
            child.Name.LocalName is "see" or "seealso" or "paramref" or "typeparamref" or "inheritdoc" &&
            child.Attributes().Any(attribute => !string.IsNullOrWhiteSpace(attribute.Value)));
    }

    /// <summary>
    /// Locates the documented contract named or implied by an inheritance directive.
    /// </summary>
    /// <param name="model">Semantic model at the documenting declaration.</param>
    /// <param name="symbol">Symbol being documented.</param>
    /// <param name="comments">Structured comments containing any explicit reference.</param>
    /// <param name="directive">The parsed inheritance directive.</param>
    /// <returns>Documentation elements from an unambiguous target.</returns>
    private static XElement[] InheritedContract(SemanticModel model, ISymbol? symbol,
        DocumentationCommentTriviaSyntax[] comments, XElement directive)
    {
        var cref = comments.SelectMany(comment => comment.DescendantNodes())
            .OfType<XmlCrefAttributeSyntax>().FirstOrDefault(attribute =>
                attribute.Parent is XmlEmptyElementSyntax element && element.Name.LocalName.ValueText == "inheritdoc" ||
                attribute.Parent is XmlElementStartTagSyntax start && start.Name.LocalName.ValueText == "inheritdoc");
        var target = cref is not null
            ? model.GetSymbolInfo(cref.Cref).Symbol
            : ResolveImplicitTarget(symbol);
        var visited = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        if (symbol is not null)
            visited.Add(symbol);
        while (target is not null && visited.Add(target))
        {
            try
            {
                var xml = target.GetDocumentationCommentXml();
                if (string.IsNullOrWhiteSpace(xml))
                    return [];
                var member = XElement.Parse(xml);
                var selected = directive.Attribute("path")?.Value;
                if (!string.IsNullOrEmpty(selected))
                    return System.Xml.XPath.Extensions.XPathSelectElements(member, selected).ToArray();
                if (member.Element("summary") is not null || member.Element("inheritdoc") is null)
                    return member.Elements().ToArray();
                target = ResolveImplicitTarget(target);
            }
            catch (Exception exception) when (exception is XmlException or System.Xml.XPath.XPathException or IOException)
            {
                return [];
            }
        }
        return [];
    }

    /// <summary>
    /// Selects an overridden member or a unique implemented contract.
    /// </summary>
    /// <param name="symbol">Declaration requesting implicit inheritance.</param>
    /// <returns>The inherited symbol, or null when the target is ambiguous or absent.</returns>
    private static ISymbol? ResolveImplicitTarget(ISymbol? symbol)
    {
        ISymbol? overridden = symbol switch
        {
            IMethodSymbol method => method.OverriddenMethod,
            IPropertySymbol property => property.OverriddenProperty,
            IEventSymbol @event => @event.OverriddenEvent,
            INamedTypeSymbol { BaseType.SpecialType: not SpecialType.System_Object } type => type.BaseType,
            _ => null
        };
        if (overridden is not null)
            return overridden;
        var direct = symbol switch
        {
            IMethodSymbol method => method.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            IPropertySymbol property => property.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            IEventSymbol @event => @event.ExplicitInterfaceImplementations.Cast<ISymbol>(),
            INamedTypeSymbol type => type.Interfaces.Cast<ISymbol>(),
            _ => []
        };
        var interfaces = direct.ToArray();
        if (interfaces.Length == 0 && symbol?.ContainingType is { } owner)
            interfaces = owner.AllInterfaces.SelectMany(type => type.GetMembers()).Where(member =>
                SymbolEqualityComparer.Default.Equals(owner.FindImplementationForInterfaceMember(member), symbol)).ToArray();
        return interfaces.Length == 1 ? interfaces[0] : null;
    }

    /// <summary>
    /// Determines whether a declaration returns a value that needs documentation.
    /// </summary>
    /// <param name="shape">Syntax-derived declaration shape.</param>
    /// <param name="symbol">Bound declaration, if available.</param>
    /// <returns>Whether a return description is required.</returns>
    private static bool ReturnsValue(Declaration shape, ISymbol? symbol)
    {
        if (shape.ReturnType is null)
            return false;
        var method = symbol as IMethodSymbol ?? (symbol as INamedTypeSymbol)?.DelegateInvokeMethod;
        if (method is not null && method.ReturnType.TypeKind != TypeKind.Error)
            return !method.ReturnsVoid && !(method.ReturnType is INamedTypeSymbol { Arity: 0 } named &&
                named.Name is "Task" or "ValueTask" && named.ContainingNamespace.ToDisplayString() == "System.Threading.Tasks");
        return shape.ReturnType.ToString() is not ("void" or "Task" or "ValueTask" or
            "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask" or
            "global::System.Threading.Tasks.Task" or "global::System.Threading.Tasks.ValueTask");
    }

    /// <summary>
    /// Selects declarations whose XML contract can be verified independently of accessibility.
    /// </summary>
    /// <param name="node">Candidate C# declaration.</param>
    /// <returns>The documentation shape, or null for nonmember syntax.</returns>
    private static Declaration? Describe(MemberDeclarationSyntax node) => node switch
    {
        TypeDeclarationSyntax type => new(type.Kind() switch
        {
            SyntaxKind.InterfaceDeclaration => "Interfaces",
            SyntaxKind.RecordDeclaration or SyntaxKind.RecordStructDeclaration => "Records",
            SyntaxKind.StructDeclaration => "Structs",
            _ => "Classes"
        }, Names(type.ParameterList), Names(type.TypeParameterList)),
        EnumDeclarationSyntax => new("Enumerations", [], []),
        EnumMemberDeclarationSyntax => new("Enum members", [], []),
        ConstructorDeclarationSyntax constructor => new("Constructors", Names(constructor.ParameterList), []),
        DestructorDeclarationSyntax => new("Methods", [], []),
        MethodDeclarationSyntax method => new("Methods", Names(method.ParameterList), Names(method.TypeParameterList), method.ReturnType),
        OperatorDeclarationSyntax operation => new("Methods", Names(operation.ParameterList), [], operation.ReturnType),
        ConversionOperatorDeclarationSyntax conversion => new("Methods", Names(conversion.ParameterList), [], conversion.Type),
        DelegateDeclarationSyntax @delegate => new("Delegates", Names(@delegate.ParameterList), Names(@delegate.TypeParameterList), @delegate.ReturnType),
        PropertyDeclarationSyntax => new("Properties", [], []),
        IndexerDeclarationSyntax indexer => new("Properties", Names(indexer.ParameterList), []),
        EventDeclarationSyntax => new("Events", [], []),
        EventFieldDeclarationSyntax field => new("Events", [], [], Count: field.Declaration.Variables.Count),
        FieldDeclarationSyntax field => new(field.Modifiers.Any(SyntaxKind.ConstKeyword) ? "Constants" : "Fields",
            [], [], Count: field.Declaration.Variables.Count),
        _ => null
    };

    /// <summary>
    /// Reads parameter identifiers as XML names, without C# escape prefixes.
    /// </summary>
    /// <param name="list">Value parameter list, if present.</param>
    /// <returns>Declared parameter names in source order.</returns>
    private static string[] Names(BaseParameterListSyntax? list) =>
        list?.Parameters.Select(parameter => parameter.Identifier.ValueText).ToArray() ?? [];

    /// <summary>
    /// Reads generic parameter identifiers as XML names.
    /// </summary>
    /// <param name="list">Generic parameter list, if present.</param>
    /// <returns>Declared generic parameter names in source order.</returns>
    private static string[] Names(TypeParameterListSyntax? list) =>
        list?.Parameters.Select(parameter => parameter.Identifier.ValueText).ToArray() ?? [];

    /// <summary>
    /// Describes the XML requirements inferred from a declaration's syntax.
    /// </summary>
    /// <param name="Category">Coverage category for the member.</param>
    /// <param name="Parameters">Declared value parameter names.</param>
    /// <param name="TypeParameters">Declared generic parameter names.</param>
    /// <param name="ReturnType">Declared return type syntax when applicable.</param>
    /// <param name="Count">Number of symbols sharing the leading comment.</param>
    private sealed record Declaration(string Category, string[] Parameters, string[] TypeParameters,
        TypeSyntax? ReturnType = null, int Count = 1);
}
