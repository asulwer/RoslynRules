using System;

namespace RoslynRules.Compiler
{
    /// <summary>Tells the assemblies of .NET and Microsoft's libraries from those of the app.</summary>
    internal static class FrameworkAssembly
    {
        public static bool Matches(string? name) =>
            name is "System" or "mscorlib" or "netstandard" ||
            name is not null && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal));
    }
}
