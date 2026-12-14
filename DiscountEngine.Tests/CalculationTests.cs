namespace DiscountEngine.Tests;

public sealed class CalculationTests
{
    private static readonly Currency Rubles = new("RUB", 2);

    [Theory]
    [InlineData(0, 0, 300, 200)]
    [InlineData(20, 0, 228, 152)]
    [InlineData(0, 50, 120, 80)]
    [InlineData(20, 50, 84, 56)]
    [InlineData(100, 50, 0, 0)]
    public void StacksDiscountsOnCurrentAmounts(
        int categoryPercentage, int cartPercentage, int expectedFirst, int expectedSecond)
    {
        var engine = new DiscountEngine([
            new PromoFixedAmountRule(new("fixed", 0), "fixed", 1m, 6m),
            new PromoPercentageRule(new("promo", 1), "promo", cartPercentage),
            new CategoryPercentageRule(new("category", 2), "sale", categoryPercentage)
        ]);
        var result = engine.Calculate(new Cart(Rubles,
            [new("A", "p", "sale", 3.60m, 1), new("B", "q", "sale", 2.40m, 1)], ["promo", "fixed"]));

        Assert.Equal(expectedFirst / 100m, result.Lines[0].FinalAmount);
        Assert.Equal(expectedSecond / 100m, result.Lines[1].FinalAmount);
        if (result.FinalTotal > 0)
        {
            Assert.Equal(1m, result.AppliedRules[^1].TotalDiscount);
        }

        AssertBalanced(result);
    }

    [Theory]
    [InlineData(999, false, 499)]
    [InlineData(1000, true, 300)]
    [InlineData(1001, true, 301)]
    public void ChecksFixedThresholdAgainstOriginalTotal(int cents, bool applies, int expected)
    {
        var engine = new DiscountEngine([
            new PromoFixedAmountRule(new("fixed", 0), "save", 2m, 10m),
            new CategoryPercentageRule(new("first", 1), "category", 50)
        ]);

        var result = engine.Calculate(CartWith([new("A", "p", "category", cents / 100m, 1)], "save"));

        Assert.Equal(expected / 100m, result.FinalTotal);
        Assert.Equal(applies ? PromoCodeStatus.Applied : PromoCodeStatus.NotApplicable,
            Assert.Single(result.PromoCodes).Status);
        AssertBalanced(result);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 9)]
    public void HandlesEmptyZeroAndFullyDiscountedCarts(bool hasLine, int cents)
    {
        var engine = new DiscountEngine([
            new PromoFixedAmountRule(new("fixed", 2), "fixed", 10m, 0m),
            new PromoPercentageRule(new("percent", 1), "extra", 100)
        ]);
        var result = engine.Calculate(CartWith(
            hasLine ? [new("A", "p", "category", cents / 100m, 1)] : [], "fixed", "extra"));

        Assert.Equal(0m, result.FinalTotal);
        Assert.Equal(cents / 100m, result.TotalDiscount);
        Assert.Equal(cents > 0 ? PromoCodeStatus.Applied : PromoCodeStatus.NotApplicable,
            result.PromoCodes[0].Status);
        Assert.Equal(PromoCodeStatus.NotApplicable, result.PromoCodes[1].Status);
        AssertBalanced(result);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(3, 1)]
    [InlineData(5, 1)]
    [InlineData(6, 2)]
    [InlineData(int.MaxValue, int.MaxValue / 3)]
    public void GivesOneFreeUnitPerThree(int quantity, int free)
    {
        var engine = new DiscountEngine([new ThreeForTwoRule(new("three", 0), "p")]);
        var result = engine.Calculate(CartWith([new("A", "p", "category", 2.50m, quantity)]));

        Assert.Equal(2.50m * free, result.TotalDiscount);
        AssertBalanced(result);
    }

    [Theory]
    [InlineData(0, 5, "B")]
    [InlineData(1, 5, "A")]
    [InlineData(0, 9, "A")]
    [InlineData(5, 9, "A")]
    public void SelectsCheapestUnitsAfterSplittingAdjustedLines(
        int priorDiscount, int secondUnitPrice, string freeLine)
    {
        var engine = new DiscountEngine([
            new ThreeForTwoRule(new("three", 0), "p"),
            new LineDiscountRule(new("prior", 1), "A", priorDiscount / 100m)
        ]);
        var result = engine.Calculate(CartWith([
            new("B", "p", "category", secondUnitPrice / 100m, 1),
            new("A", "p", "category", 0.06m, 2),
            new("C", "other-product", "category", 0.01m, 3)
        ]));

        var allocation = Assert.Single(result.AppliedRules[^1].Discounts);
        Assert.Equal(freeLine, allocation.Key);
        Assert.Equal(Math.Min((12 - priorDiscount) / 2, secondUnitPrice) / 100m, allocation.Value);
        AssertBalanced(result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolvesTiesAndOneSidedConflictsAgainstAllAppliedRules(bool reverse)
    {
        var first = new PromoFixedAmountRule(new("A", 2, reverse ? ["C"] : []), "deal", 1m, 0m);
        var second = new PromoFixedAmountRule(new("B", 2), "deal", 1m, 0m);
        var loser = new PromoFixedAmountRule(new("C", 2, reverse ? [] : ["B"]), "deal", 1m, 0m);
        var zero = new PromoPercentageRule(new("zero", 3, ["A", "B"]), "deal", 0);
        var threshold = new PromoFixedAmountRule(new("threshold", 0), "deal", 1m, 11m);
        var result = new DiscountEngine([loser, threshold, second, first, zero]).Calculate(
            CartWith([new("A", "p", "category", 10m, 1)], " ", " DEAL ", "deal", null, "Unknown"));

        Assert.Equal(["A", "B"], result.AppliedRules.Select(rule => rule.RuleId));
        Assert.Collection(result.PromoCodes,
            promo => AssertPromo(promo, "DEAL", "zero", PromoCodeStatus.NotApplicable),
            promo => AssertPromo(promo, "DEAL", "A", PromoCodeStatus.Applied),
            promo => AssertPromo(promo, "DEAL", "B", PromoCodeStatus.Applied),
            promo => AssertPromo(promo, "DEAL", "C", PromoCodeStatus.Conflict),
            promo => AssertPromo(promo, "DEAL", "threshold", PromoCodeStatus.NotApplicable),
            promo => AssertPromo(promo, "Unknown", null, PromoCodeStatus.Unknown));
        AssertBalanced(result);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public void AllowsReplacingConflictResolver(bool useCustomResolver, int expectedApplied)
    {
        var first = new CategoryPercentageRule(new("A", 0, ["B"]), "category", 25);
        var second = new CategoryPercentageRule(new("B", 0), "category", 25);
        var engine = new DiscountEngine([second, first], useCustomResolver ? new AllowAllResolver() : null);

        var result = engine.Calculate(CartWith([new("A", "p", "category", 4m, 1)]));

        Assert.Equal(expectedApplied, result.AppliedRules.Count);
        AssertBalanced(result);
    }

    private static Cart CartWith(IReadOnlyList<CartLine> lines, params string?[] codes) =>
        new(Rubles, lines, codes);

    private static void AssertPromo(PromoCodeResult promo, string code, string? ruleId, PromoCodeStatus status)
    {
        Assert.Equal(code, promo.Code);
        Assert.Equal(ruleId, promo.RuleId);
        Assert.Equal(status, promo.Status);
    }

    private static void AssertBalanced(CalculationResult result)
    {
        Assert.Equal(result.OriginalTotal, result.Lines.Sum(line => line.OriginalAmount));
        Assert.Equal(result.FinalTotal, result.Lines.Sum(line => line.FinalAmount));
        Assert.Equal(result.TotalDiscount, result.OriginalTotal - result.FinalTotal);
        Assert.Equal(result.TotalDiscount, result.AppliedRules.Sum(rule => rule.TotalDiscount));
        Assert.All(result.AppliedRules, rule => Assert.Equal(rule.TotalDiscount, rule.Discounts.Values.Sum()));
        Assert.All(result.Lines, line =>
        {
            Assert.InRange(line.FinalAmount, 0m, line.OriginalAmount);
            Assert.Equal(line.OriginalAmount - line.FinalAmount,
                result.AppliedRules.Sum(rule => rule.Discounts.GetValueOrDefault(line.LineId)));
        });
    }

    private sealed class LineDiscountRule(RuleMetadata metadata, string lineId, decimal discount) : IDiscountRule
    {
        public RuleMetadata Metadata => metadata;

        public DiscountProposal Evaluate(CalculationSnapshot snapshot) =>
            DiscountProposal.Apply([new(lineId, discount)]);
    }

    private sealed class AllowAllResolver : IConflictResolver
    {
        public bool HasConflict(RuleMetadata candidate, IReadOnlyList<RuleMetadata> appliedRules) => false;
    }
}
