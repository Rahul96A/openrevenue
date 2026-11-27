namespace OpenRevenue.Domain.Catalog;

/// <param name="UnitPrice">Effective list price per unit (graduated pricing can produce a blended price).</param>
/// <param name="Amount">Extended list amount for the quantity, per billing period.</param>
public readonly record struct PriceResult(decimal UnitPrice, decimal Amount);

/// <summary>Pure pricing rules shared by quotes, previews, seeding and tests.</summary>
public static class PricingEngine
{
    public static PriceResult Calculate(PricingModel model, decimal unitPrice, IReadOnlyList<PriceTier> tiers, int quantity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        var ordered = tiers.OrderBy(t => t.FromQuantity).ToList();

        switch (model)
        {
            case PricingModel.Volume when ordered.Count > 0:
            {
                // Tiers are contiguous, so the last tier starting at or below the quantity contains it
                // (or is the top tier when the quantity exceeds every band).
                var tier = ordered.LastOrDefault(t => t.FromQuantity <= quantity) ?? ordered[0];
                return new PriceResult(tier.UnitPrice, Round(tier.UnitPrice * quantity));
            }

            case PricingModel.Graduated when ordered.Count > 0:
            {
                var total = 0m;
                foreach (var tier in ordered)
                {
                    if (quantity < tier.FromQuantity)
                    {
                        break;
                    }

                    var upper = Math.Min(quantity, tier.UpTo ?? int.MaxValue);
                    var units = upper - tier.FromQuantity + 1;
                    if (units > 0)
                    {
                        total += units * tier.UnitPrice;
                    }
                }

                total = Round(total);
                return new PriceResult(decimal.Round(total / quantity, 4, MidpointRounding.AwayFromZero), total);
            }

            default:
                return new PriceResult(unitPrice, Round(unitPrice * quantity));
        }
    }

    /// <summary>Validates tier bands: start at 1, contiguous, ascending, only the last may be open-ended.</summary>
    public static string? ValidateTiers(IReadOnlyList<PriceTier> tiers)
    {
        if (tiers.Count == 0)
        {
            return "Tiered pricing needs at least one tier.";
        }

        var ordered = tiers.OrderBy(t => t.FromQuantity).ToList();
        if (ordered[0].FromQuantity != 1)
        {
            return "The first tier must start at quantity 1.";
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var tier = ordered[i];
            if (tier.UnitPrice < 0)
            {
                return "Tier prices can't be negative.";
            }

            var isLast = i == ordered.Count - 1;
            if (!isLast && tier.UpTo is null)
            {
                return "Only the last tier can be open-ended.";
            }

            if (tier.UpTo is { } upTo && upTo < tier.FromQuantity)
            {
                return $"Tier starting at {tier.FromQuantity} ends before it starts.";
            }

            if (!isLast && ordered[i + 1].FromQuantity != tier.UpTo + 1)
            {
                return "Tiers must be contiguous (each tier starts right after the previous one ends).";
            }
        }

        return null;
    }

    public static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
}
