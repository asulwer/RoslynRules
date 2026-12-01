namespace System.Runtime.CompilerServices
{
    // Polyfill so `init` accessors and records compile on netstandard2.0 (the required TFM for
    // Roslyn source generators). Internal; never shipped to consumers.
    internal static class IsExternalInit
    {
    }
}
