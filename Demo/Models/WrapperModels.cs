namespace Demo.Models
{
    /// <summary>
    /// Bundles several values into a single object so they can be passed as one rule parameter.
    /// Demonstrates the wrapper pattern that replaces former multi-parameter rules.
    /// </summary>
    public class PurchaseRequest
    {
        public decimal Price { get; set; }
        public int Quantity { get; set; }
    }

    /// <summary>
    /// Bundles a name and an age into a single object for use as one rule parameter.
    /// </summary>
    public class PersonInfo
    {
        public string Name { get; set; } = "";
        public int Age { get; set; }
    }
}
