using System;

namespace RoslynRules.Compiler
{
    /// <summary>Tells the assemblies of .NET and Microsoft's libraries from those of the app.</summary>
    internal static class FrameworkAssembly
    {
        public static bool Matches(string? name) =>
            name is "System" or "mscorlib" or "netstandard" ||
            name is not null && (name.StartsWith("System.", StringComparison.Ordinal) || name.StartsWith("Microsoft.", StringComparison.Ordinal));

        /// <summary>Only .NET itself, without libraries such as ASP.NET Core.</summary>
        public static bool IsCore(string? name) =>
            Matches(name) && (!name!.StartsWith("Microsoft.", StringComparison.Ordinal) ||
                name.StartsWith("Microsoft.CSharp", StringComparison.Ordinal) || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal));
    }
}
