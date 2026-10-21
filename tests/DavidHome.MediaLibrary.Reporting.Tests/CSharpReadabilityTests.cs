using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DavidHome.MediaLibrary.Reporting.Tests;

[TestClass]
public sealed class CSharpReadabilityTests
{
    [TestMethod]
    public void RepositoryKeepsBodiesExpandedExceptAutomaticProperties()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "DavidHome.MediaLibrary.Reporting.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("Repository root not found.");
        }
        var directories = new Stack<string>([Path.Combine(root.FullName, "src"), Path.Combine(root.FullName, "tests")]);
        var failures = new List<string>();
        while (directories.TryPop(out var directory))
        {
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (Path.GetFileName(child) is not ("bin" or "obj" or "node_modules"))
                {
                    directories.Push(child);
                }
            }
            foreach (var file in Directory.EnumerateFiles(directory, "*.cs"))
            {
                failures.AddRange(Check(File.ReadAllText(file)).Select(error => $"{Path.GetRelativePath(root.FullName, file)}:{error}"));
            }
        }
        Assert.AreEqual(0, failures.Count, string.Join(Environment.NewLine, failures));
    }

    [DataTestMethod]
    [DataRow("int Value { get; set; }", true)]
    [DataRow("int Value { get; }", true)]
    [DataRow("int Value { set; }", true)]
    [DataRow("int Value { get; private set; }", true)]
    [DataRow("int Value { get; init; }", true)]
    [DataRow("public required CachedImage Image { get; init; }", true)]
    [DataRow("int Value { get; private init; }", true)]
    [DataRow("int Value { get; init { Store(value); } }", false)]
    [DataRow("int Value { get { return 1; } }", false)]
    [DataRow("int Value { get => 1; }", false)]
    [DataRow("void Run() { if (true) { return; } }", false)]
    [DataRow("void Run()\n{\n    if (true)\n    { return; }\n}", false)]
    [DataRow("void Run() { foreach (var item in items) Handle(item); }", false)]
    public void InlineExceptionAllowsOnlyAutomaticAccessors(string member, bool allowed)
    {
        var source = "class Example\n{\n    " + member + "\n}";
        Assert.AreEqual(allowed, Check(source).Count == 0);
    }

    private static List<string> Check(string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();
        var errors = new List<string>();
        foreach (var node in root.DescendantNodes())
        {
            if (node is BaseTypeDeclarationSyntax type && type.OpenBraceToken.IsKind(SyntaxKind.OpenBraceToken))
            {
                OwnLine(type.OpenBraceToken, true);
                OwnLine(type.CloseBraceToken, false);
            }
            if (node is SwitchStatementSyntax selection)
            {
                OwnLine(selection.OpenBraceToken, true);
                OwnLine(selection.CloseBraceToken, false);
            }
            if (node is BlockSyntax block)
            {
                OwnLine(block.OpenBraceToken, true);
                OwnLine(block.CloseBraceToken, false);
                for (var index = 1; index < block.Statements.Count; index++)
                {
                    if (Line(block.Statements[index - 1].GetLastToken()) == Line(block.Statements[index].GetFirstToken()))
                    {
                        errors.Add($"{Line(block.Statements[index].GetFirstToken()) + 1}: put each statement on its own line.");
                    }
                }
            }
            if (node is AccessorListSyntax accessors && !AutomaticProperty(accessors))
            {
                OwnLine(accessors.OpenBraceToken, true);
                OwnLine(accessors.CloseBraceToken, false);
            }
            var body = node switch
            {
                IfStatementSyntax value => value.Statement,
                ElseClauseSyntax { Statement: not IfStatementSyntax } value => value.Statement,
                ForStatementSyntax value => value.Statement,
                CommonForEachStatementSyntax value => value.Statement,
                WhileStatementSyntax value => value.Statement,
                DoStatementSyntax value => value.Statement,
                UsingStatementSyntax value => value.Statement,
                LockStatementSyntax value => value.Statement,
                FixedStatementSyntax value => value.Statement,
                _ => null
            };
            if (body is not null && body is not BlockSyntax)
            {
                errors.Add($"{Line(body.GetFirstToken()) + 1}: control-flow bodies require braces.");
            }
        }
        return errors;

        void OwnLine(SyntaxToken token, bool opening)
        {
            var line = token.SyntaxTree!.GetText().Lines[Line(token)];
            var before = source[line.Start..token.SpanStart];
            var after = source[token.Span.End..line.End].Trim();
            // Closing lambda blocks may be followed by call punctuation or a fluent continuation.
            var next = token.GetNextToken();
            if (!string.IsNullOrWhiteSpace(before) || opening && after.Length > 0 ||
                !opening && next.IsKind(SyntaxKind.WhileKeyword) && Line(next) == Line(token))
            {
                errors.Add($"{Line(token) + 1}: put the brace on its own line.");
            }
        }
    }

    private static bool AutomaticProperty(AccessorListSyntax accessors) => accessors.Parent is PropertyDeclarationSyntax &&
        accessors.Accessors.Count > 0 && accessors.Accessors.All(accessor =>
            (accessor.IsKind(SyntaxKind.GetAccessorDeclaration) || accessor.IsKind(SyntaxKind.SetAccessorDeclaration) ||
                accessor.IsKind(SyntaxKind.InitAccessorDeclaration)) &&
            accessor.Body is null && accessor.ExpressionBody is null && !accessor.SemicolonToken.IsMissing && accessor.AttributeLists.Count == 0);

    private static int Line(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line;
}
