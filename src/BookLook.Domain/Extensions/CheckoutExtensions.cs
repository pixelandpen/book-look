using BookLook.Domain.Entities;

namespace BookLook.Domain.Extensions;

/// <summary>
/// C# 15 extension blocks (including extension indexers) and collection expression arguments.
/// </summary>
public static class CheckoutExtensions
{
    extension(IReadOnlyList<CheckoutRecord> checkouts)
    {
        /// <summary>
        /// C# 15 extension indexer to look up a checkout by its external library checkout ID.
        /// </summary>
        public CheckoutRecord? this[string externalCheckoutId] =>
            checkouts.FirstOrDefault(c =>
                string.Equals(c.ExternalCheckoutId, externalCheckoutId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Collects unique external checkout IDs using a C# 15 collection expression with comparer argument.
        /// </summary>
        public HashSet<string> ExternalCheckoutIds =>
            [with(StringComparer.OrdinalIgnoreCase), .. checkouts.Select(c => c.ExternalCheckoutId)];
    }
}
