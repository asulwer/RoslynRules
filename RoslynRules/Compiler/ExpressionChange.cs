using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System;
using System.Collections.Generic;
using System.Linq;

namespace RoslynRules.Compiler
{
    /// <summary>
    /// Finds code in an expression that changes a value. An expression only decides whether a rule succeeds;
    /// changing something is what the action is for. The source generator compiles this file too, so that both
    /// refuse the same rules.
    /// It cannot tell whether a method that is called changes something.
    /// </summary>
    internal static class ExpressionChange
    {
        public const string Advice = "An expression only decides whether the rule succeeds. Use == to compare, or move the change to the action.";

        /// <summary>
        /// Returns the first part that changes a value, such as "customer.IsVip = true", or null when there is none
        /// or the code has syntax errors. Variables that the expression declares itself can be changed.
        /// </summary>
        public static string? Find(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return null;

            // Read as an expression first, like everywhere else. Several statements are only valid the second way.
            var root = Parse("class C { async object M() => " + code + "\n; }") ?? Parse("class C { async void M() {" + code + "\n;} }");
            if (root is null)
                return null;

            HashSet<string>? own = null;
            foreach (var node in root.DescendantNodes())
            {
                var target = GetTarget(node);
                if (target is not null && !IsOwn(target, own ??= FindDeclaredNames(root)))
                    return node.ToString();
            }
            return null;
        }

        private static SyntaxNode? Parse(string code)
        {
            var tree = CSharpSyntaxTree.ParseText(code);
            return tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error) ? null : tree.GetRoot();
        }

        /// <summary>What a piece of code changes, or null when it changes nothing.</summary>
        private static ExpressionSyntax? GetTarget(SyntaxNode node) => node switch
        {
            // new Point { X = 1 } and point with { X = 1 } fill a new object. new[] { point.X = 1 } does not.
            AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax parent, Left: IdentifierNameSyntax or ImplicitElementAccessSyntax }
                when parent.IsKind(SyntaxKind.ObjectInitializerExpression) || parent.IsKind(SyntaxKind.WithInitializerExpression) => null,
            AssignmentExpressionSyntax assignment => assignment.Left,
            PrefixUnaryExpressionSyntax prefix when prefix.IsKind(SyntaxKind.PreIncrementExpression) || prefix.IsKind(SyntaxKind.PreDecrementExpression) => prefix.Operand,
            PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.PostIncrementExpression) || postfix.IsKind(SyntaxKind.PostDecrementExpression) => postfix.Operand,
            ArgumentSyntax argument when argument.RefKindKeyword.IsKind(SyntaxKind.OutKeyword) || argument.RefKindKeyword.IsKind(SyntaxKind.RefKeyword) => argument.Expression,
            _ => null
        };

        /// <summary>Whether only something that the expression declares itself changes, or nothing at all.</summary>
        private static bool IsOwn(ExpressionSyntax target, HashSet<string> declared) => target switch
        {
            DeclarationExpressionSyntax => true, // out var x
            IdentifierNameSyntax name => name.Identifier.ValueText == "_" || declared.Contains(name.Identifier.ValueText),
            ParenthesizedExpressionSyntax inner => IsOwn(inner.Expression, declared),
            TupleExpressionSyntax tuple => tuple.Arguments.All(a => IsOwn(a.Expression, declared)),
            _ => false
        };

        private static HashSet<string> FindDeclaredNames(SyntaxNode root) => new(root.DescendantNodes().Select(node => node switch
        {
            SingleVariableDesignationSyntax variable => variable.Identifier.ValueText,
            VariableDeclaratorSyntax variable => variable.Identifier.ValueText,
            ParameterSyntax parameter => parameter.Identifier.ValueText,
            ForEachStatementSyntax loop => loop.Identifier.ValueText,
            _ => ""
        }), StringComparer.Ordinal);
    }
}
