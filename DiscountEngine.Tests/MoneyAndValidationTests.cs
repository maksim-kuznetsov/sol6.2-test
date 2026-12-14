namespace DiscountEngine.Tests;

public sealed class MoneyAndValidationTests
{
    private static readonly Currency Rubles = new("RUB", 2);

    [Theory]
    [InlineData(0, 1, 50, 0)]
    [InlineData(2, 1, 50, 0)]
    [InlineData(2, 3, 50, 2)]
    [InlineData(3, 5, 50, 2)]
    [InlineData(3, 7, 50, 4)]
    public void RoundsCartPercentageOnceInCurrencyMinorUnits(int scale, int units, int percent, int expected)
    {
        var currency = new Currency("test", scale);
        var money = new MoneyMath(currency);
        var lines = Enumerable.Range(0, units)
            .Select(i => new CartLine(i.ToString(), "p", "c", money.FromMinorUnits(1), 1))
            .Reverse()
            .ToArray();
        var result = new DiscountEngine([new PromoPercentageRule(new("promo", 0), "promo", percent)])
            .Calculate(new Cart(currency, lines, ["promo"]));

        Assert.Equal(money.FromMinorUnits(expected), result.TotalDiscount);
        Assert.Equal(Enumerable.Range(0, expected).Select(i => i.ToString()),
            result.Lines.Where(line => line.FinalAmount == 0m).Select(line => line.LineId)
                .Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(1, 2, 3, 2, 0, 1, 1)]
    [InlineData(0, 3, 3, 1, 0, 1, 0)]
    [InlineData(0, 3, 3, 6, 0, 3, 3)]
    public void AllocatesByLargestRemainderAcrossEligibleLines(
        int first, int second, int third, int discount, int expectedA, int expectedB, int expectedC)
    {
        var money = new MoneyMath(Rubles);
        var lines = new[]
        {
            new CalculationLine("C", "p", "c", 1, third / 100m, third / 100m),
            new CalculationLine("A", "p", "c", 1, first / 100m, first / 100m),
            new CalculationLine("B", "p", "c", 1, second / 100m, second / 100m)
        };
        var allocation = money.AllocateProportionally(discount / 100m, lines);

        Assert.Equal(expectedA / 100m, allocation.GetValueOrDefault("A"));
        Assert.Equal(expectedB / 100m, allocation.GetValueOrDefault("B"));
        Assert.Equal(expectedC / 100m, allocation.GetValueOrDefault("C"));
    }

    [Fact]
    public void AppliesCategoryPercentageOnlyToMatchingLines()
    {
        var result = new DiscountEngine([new CategoryPercentageRule(new("category", 0), "A", 50)])
            .Calculate(new Cart(Rubles, [new("A", "p", "A", 0.03m, 1), new("B", "p", "B", 1m, 1)], []));

        Assert.Equal(0.02m, result.TotalDiscount);
        Assert.Equal(0.01m, result.Lines[0].FinalAmount);
        Assert.Equal(1m, result.Lines[1].FinalAmount);
    }

    [Fact]
    public void PreservesHalfwayRoundingAtDecimalLimits()
    {
        var money = new MoneyMath(new Currency("JPY", 0));
        var almostHalf = 49.999999999999999999999999999m;
        var slightlyAboveHalf = 50.000000000000000000000000001m;

        Assert.Equal(0m, money.Percentage(1m, almostHalf));
        Assert.Equal(1m, money.Percentage(1m, slightlyAboveHalf));
        Assert.Equal(39614081257132168796771975168m, money.Percentage(decimal.MaxValue, 50m));
        Assert.Equal(decimal.MaxValue, money.Percentage(decimal.MaxValue, 100m));

        var large = decimal.MaxValue / 3;
        var lines = new[] { new CalculationLine("A", "p", "c", 1, large, large),
            new CalculationLine("B", "p", "c", 1, large, large) };
        var allocation = money.AllocateProportionally(large, lines);
        Assert.Equal((large - 1) / 2 + 1, allocation["A"]);
        Assert.Equal((large - 1) / 2, allocation["B"]);
    }

    [Theory]
    [InlineData("duplicate")]
    [InlineData("negative")]
    [InlineData("zero quantity")]
    [InlineData("negative quantity")]
    [InlineData("precision")]
    [InlineData("currency")]
    [InlineData("line overflow")]
    [InlineData("total overflow")]
    public void RejectsInvalidCarts(string problem)
    {
        var currency = new Currency("JPY", 0);
        var line = new CartLine("A", "p", "c", 10m, 1);
        CartLine[] lines = problem switch
        {
            "duplicate" => [line, line],
            "negative" => [line with { UnitPrice = -1m }],
            "zero quantity" => [line with { Quantity = 0 }],
            "negative quantity" => [line with { Quantity = -1 }],
            "precision" => [line with { UnitPrice = 0.1m }],
            "currency" => [line with { Currency = Rubles }],
            "line overflow" => [line with { UnitPrice = decimal.MaxValue, Quantity = 2 }],
            "total overflow" => [line with { UnitPrice = decimal.MaxValue }, line with { LineId = "B" }],
            _ => throw new ArgumentOutOfRangeException(nameof(problem))
        };

        var engine = new DiscountEngine([]);
        var exception = Record.Exception(() => engine.Calculate(new Cart(currency, lines, [])));

        var type = problem switch
        {
            "line overflow" or "total overflow" => typeof(OverflowException),
            "negative" or "zero quantity" or "negative quantity" => typeof(ArgumentOutOfRangeException),
            _ => typeof(ArgumentException)
        };
        Assert.IsType(type, exception);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(101)]
    public void RejectsPercentagesOutsideValidRange(int percent)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PromoPercentageRule(new("promo", 0), "promo", percent));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CategoryPercentageRule(new("category", 0), "c", percent));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ValidatesFixedAmountsInCartCurrency(bool invalidThreshold)
    {
        var rule = new PromoFixedAmountRule(new("promo", 0), "promo",
            invalidThreshold ? 1m : 0.001m, invalidThreshold ? 0.001m : 1m);

        Assert.Throws<ArgumentException>(() => new DiscountEngine([rule]).Calculate(new Cart(Rubles, [], [])));
    }

    [Fact]
    public void RejectsDuplicateRuleIds()
    {
        var rule = new CategoryPercentageRule(new("same", 1), "c", 10);
        Assert.Throws<ArgumentException>(() => new DiscountEngine([rule, rule]));
    }

    [Theory]
    [InlineData("A", 101, typeof(InvalidOperationException))]
    [InlineData("B", 1, typeof(InvalidOperationException))]
    [InlineData("A", -1, typeof(ArgumentOutOfRangeException))]
    public void RejectsInvalidProposalsFromCustomRules(string lineId, int cents, Type expected)
    {
        var engine = new DiscountEngine([new CustomRule(lineId, cents / 100m)]);
        var exception = Record.Exception(() =>
            engine.Calculate(new Cart(Rubles, [new("A", "p", "c", 1m, 1)], [])));

        Assert.IsType(expected, exception);
    }

    private sealed class CustomRule(string lineId, decimal discount) : IDiscountRule
    {
        public RuleMetadata Metadata { get; } = new("custom", 0);

        public DiscountProposal Evaluate(CalculationSnapshot snapshot) =>
            DiscountProposal.Apply([new(lineId, discount)]);
    }
}
