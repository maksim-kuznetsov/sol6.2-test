namespace DiscountEngine;

public sealed class PromoPercentageRule : IDiscountRule
{
    private readonly decimal _percentage;

    public PromoPercentageRule(RuleMetadata metadata, string promoCode, decimal percentage)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(promoCode);
        MoneyMath.ValidatePercentage(percentage);
        Metadata = metadata;
        PromoCode = promoCode.Trim();
        _percentage = percentage;
    }

    public RuleMetadata Metadata { get; }
    public string PromoCode { get; }

    public DiscountProposal Evaluate(CalculationSnapshot snapshot)
    {
        if (!snapshot.PromoCodes.Contains(PromoCode))
        {
            return DiscountProposal.NotApplicable("Promo code was not entered.");
        }

        var discount = snapshot.Money.Percentage(snapshot.CurrentTotal, _percentage);
        return DiscountProposal.Apply(snapshot.Money.AllocateProportionally(discount, snapshot.Lines));
    }
}

public sealed class PromoFixedAmountRule : IDiscountRule
{
    private readonly decimal _amount;
    private readonly decimal _minimumOriginalTotal;

    public PromoFixedAmountRule(RuleMetadata metadata, string promoCode, decimal amount, decimal minimumOriginalTotal)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(promoCode);
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        ArgumentOutOfRangeException.ThrowIfNegative(minimumOriginalTotal);
        Metadata = metadata;
        PromoCode = promoCode.Trim();
        _amount = amount;
        _minimumOriginalTotal = minimumOriginalTotal;
    }

    public RuleMetadata Metadata { get; }
    public string PromoCode { get; }

    public DiscountProposal Evaluate(CalculationSnapshot snapshot)
    {
        snapshot.Money.ToMinorUnits(_amount);
        snapshot.Money.ToMinorUnits(_minimumOriginalTotal);
        if (!snapshot.PromoCodes.Contains(PromoCode))
        {
            return DiscountProposal.NotApplicable("Promo code was not entered.");
        }

        if (snapshot.OriginalTotal < _minimumOriginalTotal)
        {
            return DiscountProposal.NotApplicable("The original cart total is below the minimum.");
        }

        var discount = Math.Min(_amount, snapshot.CurrentTotal);
        return DiscountProposal.Apply(snapshot.Money.AllocateProportionally(discount, snapshot.Lines));
    }
}

public sealed class CategoryPercentageRule : IDiscountRule
{
    private readonly string _categoryId;
    private readonly decimal _percentage;

    public CategoryPercentageRule(RuleMetadata metadata, string categoryId, decimal percentage)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(categoryId);
        MoneyMath.ValidatePercentage(percentage);
        Metadata = metadata;
        _categoryId = categoryId;
        _percentage = percentage;
    }

    public RuleMetadata Metadata { get; }

    public DiscountProposal Evaluate(CalculationSnapshot snapshot)
    {
        var lines = snapshot.Lines.Where(line => line.CategoryId == _categoryId).ToArray();
        var subtotal = lines.Sum(line => snapshot.Money.ToMinorUnits(line.CurrentAmount));
        var discount = snapshot.Money.Percentage(snapshot.Money.FromMinorUnits(subtotal), _percentage);
        return DiscountProposal.Apply(snapshot.Money.AllocateProportionally(discount, lines));
    }
}

public sealed class ThreeForTwoRule : IDiscountRule
{
    private readonly string _productId;

    public ThreeForTwoRule(RuleMetadata metadata, string productId)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentException.ThrowIfNullOrWhiteSpace(productId);
        Metadata = metadata;
        _productId = productId;
    }

    public RuleMetadata Metadata { get; }

    public DiscountProposal Evaluate(CalculationSnapshot snapshot)
    {
        var lines = snapshot.Lines.Where(line => line.ProductId == _productId).ToArray();
        var freeUnits = lines.Sum(line => (long)line.Quantity) / 3;
        if (freeUnits == 0)
        {
            return DiscountProposal.NotApplicable("The cart contains fewer than three units of the product.");
        }

        // A line has at most two unit prices after distributing its remainder.
        var groups = lines.SelectMany(line => GroupUnits(line, snapshot.Money))
            .OrderBy(group => group.UnitPrice)
            .ThenBy(group => group.LineId, StringComparer.Ordinal)
            .ThenBy(group => group.FirstUnit);
        var discounts = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            if (freeUnits == 0)
            {
                break;
            }

            var count = Math.Min(freeUnits, group.Count);
            freeUnits -= count;
            if (group.UnitPrice > 0)
            {
                discounts[group.LineId] = discounts.GetValueOrDefault(group.LineId) + group.UnitPrice * count;
            }
        }

        return DiscountProposal.Apply(discounts.ToDictionary(
            entry => entry.Key, entry => snapshot.Money.FromMinorUnits(entry.Value), StringComparer.Ordinal));
    }

    private static IEnumerable<UnitGroup> GroupUnits(CalculationLine line, MoneyMath money)
    {
        var (unitPrice, remainder) = MoneyMath.Divide(money.ToMinorUnits(line.CurrentAmount), line.Quantity);
        var extraUnits = (int)remainder;
        if (extraUnits > 0)
        {
            yield return new UnitGroup(line.LineId, 0, extraUnits, unitPrice + 1);
        }

        yield return new UnitGroup(line.LineId, extraUnits, line.Quantity - extraUnits, unitPrice);
    }

    private sealed record UnitGroup(string LineId, int FirstUnit, int Count, decimal UnitPrice);
}
