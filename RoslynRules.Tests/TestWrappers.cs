namespace RoslynRules.Tests
{
    /// <summary>
    /// Wrapper model that bundles two integer values into a single rule parameter.
    /// Replaces former multi-parameter rule usages now that a rule takes exactly one parameter.
    /// </summary>
    public class IntPair
    {
        public int A { get; set; }
        public int B { get; set; }
    }

    /// <summary>
    /// Wrapper model that bundles a name and an age into a single rule parameter.
    /// Replaces former multi-parameter rule usages now that a rule takes exactly one parameter.
    /// </summary>
    public class NameAge
    {
        public string Name { get; set; } = "";
        public int Age { get; set; }
    }
}
