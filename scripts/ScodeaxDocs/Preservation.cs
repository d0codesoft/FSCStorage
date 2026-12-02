// ============================================================================
// SCODEAX | Software Engineering & Systems
// Copyright (c) 2026 Alexandr Maievsky. All rights reserved.
// ============================================================================

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace ScodeaxDocs;

/// <summary>
/// Compares current source to a byte snapshot of the pre-documentation working tree.
/// </summary>
internal static class Preservation
{
    /// <summary>
    /// Copies repository source bytes into a new snapshot directory.
    /// </summary>
    /// <param name="directory">New directory used for baseline files.</param>
    /// <param name="sources">Git inventory including excluded C# source.</param>
    internal static void Snapshot(string directory, IEnumerable<SourceFile> sources)
    {
        if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
            throw new InvalidOperationException("The snapshot destination must be empty.");
        foreach (var source in sources)
        {
            var path = Path.Combine(directory, source.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, source.Bytes);
        }
    }

    /// <summary>
    /// Checks that source outside documentation retains its bytes where applicable.
    /// </summary>
    /// <param name="directory">Directory containing the original relative C# paths.</param>
    /// <param name="sources">Current Git inventory including excluded C# source.</param>
    /// <returns>Zero when every original file passes, or one for a preservation violation.</returns>
    internal static int Check(string directory, SourceFile[] sources)
    {
        var current = sources.ToDictionary(source => source.Path, StringComparer.Ordinal);
        var paths = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetRelativePath(directory, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
        if (paths.Length == 0)
            throw new InvalidOperationException("The source baseline contains no C# files.");

        var compared = 0;
        var unchangedExcluded = 0;
        var addedImplementationComments = 0;
        var issues = 0;
        foreach (var path in paths)
        {
            if (!current.Remove(path, out var source))
            {
                Console.WriteLine($"{path}: source missing from current Git inventory");
                issues++;
                continue;
            }

            var original = SourceFile.Read(directory, path);
            var excluded = Repository.Exclusion(original) is not null;
            compared++;
            var issue = Difference(original, source, excluded);
            if (issue is not null)
            {
                Console.WriteLine($"{path}: {issue}");
                issues++;
            }
            else if (excluded)
            {
                unchangedExcluded++;
            }
            else if (!original.Bytes.AsSpan().SequenceEqual(source.Bytes))
            {
                addedImplementationComments += CountAddedComments(original, source);
            }
        }

        foreach (var path in current.Keys.Order(StringComparer.Ordinal))
            Console.WriteLine($"{path}: new source outside the baseline");
        Console.WriteLine($"Baseline source files compared: {compared}/{paths.Length}");
        Console.WriteLine($"Excluded files unchanged: {unchangedExcluded}");
        Console.WriteLine($"New source files: {current.Count}");
        Console.WriteLine($"Implementation comments added: {addedImplementationComments}");
        Console.WriteLine($"Source preservation violations: {issues}");
        return issues == 0 ? 0 : 1;
    }

    /// <summary>
    /// Counts new ordinary comments, excluding the SCODEAX copyright lines.
    /// </summary>
    /// <param name="original">Source from the untouched baseline.</param>
    /// <param name="current">Source in the working tree.</param>
    /// <returns>The number of new ordinary comments.</returns>
    private static int CountAddedComments(SourceFile original, SourceFile current)
    {
        var previous = ImplementationComments(original).GroupBy(text => text, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return ImplementationComments(current).GroupBy(text => text, StringComparer.Ordinal)
            .Sum(group => Math.Max(0, group.Count() - previous.GetValueOrDefault(group.Key)));
    }

    /// <summary>
    /// Extracts ordinary comments outside the exact copyright header.
    /// </summary>
    /// <param name="source">Source to inspect.</param>
    /// <returns>Ordinary comment text in source order.</returns>
    private static IEnumerable<string> ImplementationComments(SourceFile source)
    {
        var headerLines = Repository.Lines(Repository.Header);
        return source.Parse().GetRoot().DescendantTrivia().Where(trivia =>
                trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia)
            .Select(trivia => (Text: trivia.ToFullString(), Line: trivia.GetLocation().GetLineSpan().StartLinePosition.Line))
            .Where(comment => comment.Line >= headerLines.Length || comment.Text != headerLines[comment.Line])
            .Select(comment => comment.Text);
    }

    /// <summary>
    /// Identifies the first change that falls outside permitted documentation edits.
    /// </summary>
    /// <param name="original">Source from the untouched baseline.</param>
    /// <param name="current">Source in the working tree.</param>
    /// <param name="excluded">Whether the original source was outside the documentation scope.</param>
    /// <returns>The first mismatch, or null for documentation-only changes.</returns>
    private static string? Difference(SourceFile original, SourceFile current, bool excluded)
    {
        if (original.Bytes.AsSpan().SequenceEqual(current.Bytes))
            return null;
        if (excluded)
            return "Excluded source was modified";
        if (original.Encoding.CodePage != current.Encoding.CodePage ||
            !original.Bytes.AsSpan(0, original.PrefixLength).SequenceEqual(current.Bytes.AsSpan(0, current.PrefixLength)))
            return "Encoding or byte-order mark changed";
        if (TrailingNewlines(original.Text) != TrailingNewlines(current.Text))
            return "Trailing newline convention changed";

        var originalRoot = original.Parse().GetRoot();
        var currentRoot = current.Parse().GetRoot();
        if (!Tokens(originalRoot).SequenceEqual(Tokens(currentRoot)))
            return "C# source token stream changed";
        if (!Directives(originalRoot).SequenceEqual(Directives(currentRoot)))
            return "Preprocessor directives or disabled source changed";
        var reuseSeparator = ReusesHeaderSeparator(original, current);
        if (!CodeLines(originalRoot, original.Text, reuseSeparator).SequenceEqual(CodeLines(currentRoot, current.Text)))
            return "Non-comment source formatting or line endings changed";
        return null;
    }

    /// <summary>
    /// Confirms that a leading empty line moved into the header without changing its newline bytes.
    /// </summary>
    /// <param name="original">Original source with a possible leading empty line.</param>
    /// <param name="current">Current source with the new copyright header.</param>
    /// <returns>Whether the original empty line serves as the new header separator.</returns>
    private static bool ReusesHeaderSeparator(SourceFile original, SourceFile current)
    {
        if (original.Text.Length == 0 || original.Text[0] is not ('\r' or '\n') ||
            !Repository.HasReusableHeaderSeparator(original.Text) || Repository.HeaderIssue(current) is not null)
            return false;
        var originalLine = SourceText.From(original.Text).Lines[0];
        var currentLine = SourceText.From(current.Text).Lines[4];
        return original.Text.AsSpan(originalLine.Start, originalLine.SpanIncludingLineBreak.Length)
            .SequenceEqual(current.Text.AsSpan(currentLine.Start, currentLine.SpanIncludingLineBreak.Length));
    }

    /// <summary>
    /// Gets the exact trailing CR and LF sequence.
    /// </summary>
    /// <param name="text">Decoded source.</param>
    /// <returns>Trailing line breaks with their original kinds and count.</returns>
    private static string TrailingNewlines(string text) => text[text.TrimEnd('\r', '\n').Length..];

    /// <summary>
    /// Enumerates significant tokens without syntax trivia.
    /// </summary>
    /// <param name="root">Parsed source root.</param>
    /// <returns>Token kinds and original spelling in source order.</returns>
    private static IEnumerable<(int Kind, string Text)> Tokens(SyntaxNode root) =>
        root.DescendantTokens().Select(token => (token.RawKind, token.Text));

    /// <summary>
    /// Enumerates directive and disabled source trivia exactly as written.
    /// </summary>
    /// <param name="root">Parsed source root.</param>
    /// <returns>Directive and disabled-text kinds and text in source order.</returns>
    private static IEnumerable<(int Kind, string Text)> Directives(SyntaxNode root) =>
        root.DescendantTrivia().Where(trivia => trivia.IsDirective || trivia.IsKind(SyntaxKind.DisabledTextTrivia))
            .Select(trivia => (trivia.RawKind, trivia.ToFullString()));

    /// <summary>
    /// Enumerates physical lines outside standalone comments, inline documentation, and the header separator.
    /// </summary>
    /// <param name="root">Parsed source root.</param>
    /// <param name="text">Decoded source text.</param>
    /// <param name="reuseInitialBlank">Whether the original first line now separates the copyright header.</param>
    /// <returns>Original non-comment lines including their line breaks.</returns>
    private static IEnumerable<string> CodeLines(SyntaxNode root, string text, bool reuseInitialBlank = false)
    {
        var lines = SourceText.From(text).Lines;
        var ignored = new HashSet<int>();
        if (reuseInitialBlank)
            ignored.Add(0);
        var inlineDocumentation = new Dictionary<int, List<TextSpan>>();
        foreach (var trivia in root.DescendantTrivia().Where(trivia =>
            trivia.Kind() is SyntaxKind.SingleLineCommentTrivia or SyntaxKind.MultiLineCommentTrivia or
                SyntaxKind.SingleLineDocumentationCommentTrivia or SyntaxKind.MultiLineDocumentationCommentTrivia))
        {
            var first = lines.GetLineFromPosition(trivia.FullSpan.Start);
            var last = lines.GetLineFromPosition(trivia.FullSpan.End - 1);
            var preceding = text.AsSpan(first.Start, trivia.FullSpan.Start - first.Start);
            var remaining = text.AsSpan(Math.Min(trivia.FullSpan.End, last.End), Math.Max(0, last.End - trivia.FullSpan.End));
            if (preceding.Trim().IsEmpty && remaining.Trim().IsEmpty)
            {
                for (var index = first.LineNumber; index <= last.LineNumber; index++)
                    ignored.Add(index);
            }
            else if (first.LineNumber == last.LineNumber && trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                // Inline documentation can include a single separating space before the declaration.
                var end = trivia.FullSpan.End;
                if (end < first.End && text[end] == ' ')
                    end++;
                if (!inlineDocumentation.TryGetValue(first.LineNumber, out var comments))
                    inlineDocumentation.Add(first.LineNumber, comments = []);
                comments.Add(TextSpan.FromBounds(trivia.FullSpan.Start - first.Start, end - first.Start));
            }
        }

        if (lines.Count > 5 &&
            Enumerable.Range(0, 4).Select(index => lines[index].ToString()).SequenceEqual(Repository.Lines(Repository.Header)) &&
            lines[4].Span.IsEmpty)
            ignored.Add(4);

        foreach (var line in lines)
        {
            if (ignored.Contains(line.LineNumber))
                continue;
            var content = text[line.Start..line.EndIncludingLineBreak];
            if (inlineDocumentation.TryGetValue(line.LineNumber, out var comments))
                foreach (var comment in comments.OrderByDescending(comment => comment.Start))
                    content = content.Remove(comment.Start, comment.Length);
            yield return content;
        }
    }
}
