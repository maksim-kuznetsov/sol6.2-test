namespace DiscountEngine;

public sealed class MoneyMath
{
    private readonly decimal _unitsPerMajor;

    public MoneyMath(Currency currency)
    {
        ArgumentNullException.ThrowIfNull(currency);
        Currency = currency;
        _unitsPerMajor = PowerOfTen(currency.DecimalPlaces);
    }

    public Currency Currency { get; }

    public decimal ToMinorUnits(decimal amount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(amount);
        if (amount != decimal.Round(amount, Currency.DecimalPlaces, MidpointRounding.ToEven))
        {
            throw new ArgumentException("Amount has more decimal places than the currency permits.", nameof(amount));
        }

        return amount * _unitsPerMajor;
    }

    public decimal FromMinorUnits(decimal units)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(units);
        if (units != decimal.Truncate(units))
        {
            throw new ArgumentException("Minor units must be a whole number.", nameof(units));
        }

        return units / _unitsPerMajor;
    }

    public decimal Percentage(decimal amount, decimal percentage)
    {
        ValidatePercentage(percentage);
        var units = ToMinorUnits(amount);
        var scale = (decimal.GetBits(percentage)[3] >> 16) & 0xFF;
        var power = PowerOfTen(scale);
        var numerator = percentage * power;
        decimal whole;
        decimal remainder;
        decimal denominator;
        var hasFractionalRemainder = false;

        if (scale <= 26)
        {
            denominator = power * 100;
            (whole, remainder) = MultiplyAndDivide(units, numerator, denominator);
        }
        else
        {
            // Split the numerator when scaling the denominator by 100 would overflow decimal.
            denominator = power;
            var (high, low) = Divide(numerator, 100);
            (whole, remainder) = MultiplyAndDivide(units, high, denominator);
            var (extra, extraRemainder) = MultiplyAndDivide(units, low, denominator);
            var (extraWhole, extraHundredths) = Divide(extra, 100);
            var (carry, fraction) = Divide(extraRemainder, 100);
            whole += extraWhole;
            remainder += extraHundredths * (denominator / 100) + carry;
            if (remainder >= denominator)
            {
                whole++;
                remainder -= denominator;
            }

            hasFractionalRemainder = fraction != 0;
        }

        var half = denominator / 2;
        if (remainder > half || (remainder == half && hasFractionalRemainder))
        {
            whole++;
        }
        else if (remainder == half)
        {
            // Round just the parity and the tie, even when whole + 0.5 cannot fit in decimal.
            var parity = whole % 2;
            whole += decimal.Round(parity + 0.5m, 0, MidpointRounding.ToEven) - parity;
        }

        return FromMinorUnits(whole);
    }

    public IReadOnlyDictionary<string, decimal> AllocateProportionally(
        decimal discount, IEnumerable<CalculationLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var discountUnits = ToMinorUnits(discount);
        var weights = lines.ToDictionary(line => line.LineId, line => ToMinorUnits(line.CurrentAmount),
            StringComparer.Ordinal);
        var total = weights.Values.Sum();
        ArgumentOutOfRangeException.ThrowIfGreaterThan(discountUnits, total, nameof(discount));

        var allocations = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (discountUnits == 0)
        {
            return allocations.AsReadOnly();
        }

        var ranked = weights.Select(weight =>
        {
            var (whole, remainder) = MultiplyAndDivide(discountUnits, weight.Value, total);
            allocations.Add(weight.Key, whole);
            return (LineId: weight.Key, Remainder: remainder);
        }).OrderByDescending(entry => entry.Remainder)
            .ThenBy(entry => entry.LineId, StringComparer.Ordinal)
            .ToArray();

        var remaining = (int)(discountUnits - allocations.Values.Sum());
        foreach (var entry in ranked.Take(remaining))
        {
            allocations[entry.LineId]++;
        }

        return allocations.Where(entry => entry.Value > 0)
            .ToDictionary(entry => entry.Key, entry => FromMinorUnits(entry.Value), StringComparer.Ordinal)
            .AsReadOnly();
    }

    internal static void ValidatePercentage(decimal percentage)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percentage);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percentage, 100);
    }

    internal static (decimal Quotient, decimal Remainder) Divide(decimal dividend, decimal divisor)
    {
        var remainder = dividend % divisor;
        return ((dividend - remainder) / divisor, remainder);
    }

    private static decimal PowerOfTen(int exponent)
    {
        var result = 1m;
        for (var index = 0; index < exponent; index++)
        {
            result *= 10;
        }

        return result;
    }

    private static (decimal Quotient, decimal Remainder) MultiplyAndDivide(
        decimal left, decimal right, decimal divisor)
    {
        if (right == 0 || left == 0)
        {
            return (0, 0);
        }

        if (left <= Divide(decimal.MaxValue, right).Quotient)
        {
            return Divide(left * right, divisor);
        }

        // Accumulate the product in quotient/remainder form so that only the result must fit.
        var (factorQuotient, factorRemainder) = Divide(right, divisor);
        var quotient = 0m;
        var remainder = 0m;
        while (left > 0)
        {
            var (next, bit) = Divide(left, 2);
            if (bit != 0)
            {
                quotient += factorQuotient + AddRemainder(ref remainder, factorRemainder, divisor);
            }

            left = next;
            if (left > 0)
            {
                var previousRemainder = factorRemainder;
                factorQuotient = factorQuotient * 2 + AddRemainder(ref factorRemainder, previousRemainder, divisor);
            }
        }

        return (quotient, remainder);
    }

    private static int AddRemainder(ref decimal sum, decimal addend, decimal divisor)
    {
        var gap = divisor - addend;
        if (sum >= gap)
        {
            sum -= gap;
            return 1;
        }

        sum += addend;
        return 0;
    }
}
