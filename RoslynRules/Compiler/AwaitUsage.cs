using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Linq;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Whether code uses await. Looks at the syntax, so names like "awaiting" and text in quotes do not count.
    /// </summary>
    internal readonly record struct AwaitUsage(bool IsAsync, bool HasOwnAwait)
    {
        /// <param name="code">An expression, or the statements of an action.</param>
        public static AwaitUsage Of(string? code)
        {
            if (string.IsNullOrWhiteSpace(code) || !code.Contains("await"))
                return default;

            // Read as an expression first: as a statement, "a < await b" looks like the start of a generic type.
            var tree = CSharpSyntaxTree.ParseText("class C { async object M() => " + code + "\n; }");
            if (tree.GetDiagnostics().Any())
                tree = CSharpSyntaxTree.ParseText("class C { async void M() {" + code + "\n;} }");

            // The keyword also covers await foreach and await using.
            var awaits = tree.GetRoot().DescendantTokens().Where(t => t.IsKind(SyntaxKind.AwaitKeyword)).ToList();

            // An await inside a lambda belongs to that lambda. The code around it returns a task then, as in
            // Task.Run(async () => await ...).
            return new AwaitUsage(awaits.Count > 0,
                awaits.Exists(a => !a.Parent!.AncestorsAndSelf().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)));
        }
    }
}
