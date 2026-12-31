namespace RoslynRules.Tests
{
    /// <summary>
    /// Wrapper model that bundles two integer values into a single rule parameter.
    /// </summary>
    public class IntPair
    {
        public int A { get; set; }
        public int B { get; set; }
    }

    /// <summary>
    /// Wrapper model that bundles a name and an age into a single rule parameter.
    /// </summary>
    public class NameAge
    {
        public string Name { get; set; } = "";
        public int Age { get; set; }
    }
}
