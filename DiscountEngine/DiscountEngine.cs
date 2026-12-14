using System.Collections.Frozen;

namespace DiscountEngine;

public sealed class DiscountEngine
{
    private readonly RegisteredRule[] _rules;
    private readonly IConflictResolver _conflictResolver;

    public DiscountEngine(IEnumerable<IDiscountRule> rules, IConflictResolver? conflictResolver = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _conflictResolver = conflictResolver ?? new DefaultConflictResolver();
        _rules = rules.Select(rule =>
        {
            ArgumentNullException.ThrowIfNull(rule);
            ArgumentNullException.ThrowIfNull(rule.Metadata);
            var promoCode = rule.PromoCode?.Trim();
            if (promoCode is "")
            {
                throw new ArgumentException("A configured promo code cannot be blank.", nameof(rules));
            }

            return new RegisteredRule(rule, rule.Metadata, promoCode);
        }).OrderByDescending(rule => rule.Metadata.Priority)
            .ThenBy(rule => rule.Metadata.RuleId, StringComparer.Ordinal)
            .ToArray();

        if (_rules.Select(rule => rule.Metadata.RuleId).Distinct(StringComparer.Ordinal).Count() != _rules.Length)
        {
            throw new ArgumentException("Rule IDs must be unique.", nameof(rules));
        }
    }

    public CalculationResult Calculate(Cart cart)
    {
        ArgumentNullException.ThrowIfNull(cart);
        ArgumentNullException.ThrowIfNull(cart.Lines);
        ArgumentNullException.ThrowIfNull(cart.PromoCodes);
        var money = new MoneyMath(cart.Currency);
        var codes = cart.PromoCodes.Select(code => code?.Trim())
            .OfType<string>()
            .Where(code => code.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var promoCodes = codes.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var promoResults = codes.ToDictionary(code => code, _ => new List<PromoCodeResult>(),
            StringComparer.OrdinalIgnoreCase);
        var lines = ReadLines(cart, money);
        var originalUnits = lines.Values.Sum(line => money.ToMinorUnits(line.OriginalAmount));
        var originalTotal = money.FromMinorUnits(originalUnits);
        var currentUnits = originalUnits;
        var appliedRules = new List<AppliedRule>();
        var appliedMetadata = new List<RuleMetadata>();

        foreach (var rule in _rules)
        {
            var snapshot = new CalculationSnapshot(money, lines.Values, promoCodes,
                originalTotal, money.FromMinorUnits(currentUnits));
            var proposal = rule.Strategy.Evaluate(snapshot);
            ArgumentNullException.ThrowIfNull(proposal);
            var discounts = ValidateDiscounts(proposal, lines, money);
            var discountUnits = discounts.Values.Sum();
            var reason = proposal.Reason;
            PromoCodeStatus status;

            if (discountUnits == 0)
            {
                status = PromoCodeStatus.NotApplicable;
                reason ??= "The rule calculated a zero discount.";
            }
            else if (_conflictResolver.HasConflict(rule.Metadata, Array.AsReadOnly(appliedMetadata.ToArray())))
            {
                status = PromoCodeStatus.Conflict;
                reason = "The rule conflicts with an applied rule.";
            }
            else
            {
                foreach (var (lineId, units) in discounts)
                {
                    var line = lines[lineId];
                    lines[lineId] = line with
                    {
                        CurrentAmount = money.FromMinorUnits(money.ToMinorUnits(line.CurrentAmount) - units)
                    };
                }

                currentUnits -= discountUnits;
                appliedMetadata.Add(rule.Metadata);
                appliedRules.Add(new AppliedRule(rule.Metadata.RuleId, money.FromMinorUnits(discountUnits),
                    discounts.ToDictionary(entry => entry.Key, entry => money.FromMinorUnits(entry.Value),
                        StringComparer.Ordinal).AsReadOnly()));
                status = PromoCodeStatus.Applied;
            }

            if (rule.PromoCode is { } code && promoResults.TryGetValue(code, out var results))
            {
                results.Add(new PromoCodeResult(code, rule.Metadata.RuleId, status, reason));
            }
        }

        var lineResults = lines.Values.Select(line =>
            new LineResult(line.LineId, line.OriginalAmount, line.CurrentAmount)).ToArray();
        var codeResults = new List<PromoCodeResult>();
        foreach (var code in codes)
        {
            var results = promoResults[code];
            if (results.Count == 0)
            {
                codeResults.Add(new PromoCodeResult(code, null, PromoCodeStatus.Unknown, null));
                continue;
            }

            codeResults.AddRange(results.Select(result => result with { Code = code }));
        }

        return new CalculationResult(cart.Currency, originalTotal, money.FromMinorUnits(originalUnits - currentUnits),
            money.FromMinorUnits(currentUnits), Array.AsReadOnly(lineResults), appliedRules.AsReadOnly(),
            codeResults.AsReadOnly());
    }

    private static Dictionary<string, CalculationLine> ReadLines(Cart cart, MoneyMath money)
    {
        var lines = new Dictionary<string, CalculationLine>(StringComparer.Ordinal);
        foreach (var line in cart.Lines)
        {
            ArgumentNullException.ThrowIfNull(line);
            ArgumentException.ThrowIfNullOrWhiteSpace(line.LineId);
            ArgumentException.ThrowIfNullOrWhiteSpace(line.ProductId);
            ArgumentException.ThrowIfNullOrWhiteSpace(line.CategoryId);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(line.Quantity);
            if (line.Currency is { } currency && currency != cart.Currency)
            {
                throw new ArgumentException("All cart lines must use the cart currency.", nameof(cart));
            }

            var originalAmount = money.FromMinorUnits(money.ToMinorUnits(line.UnitPrice) * line.Quantity);
            if (!lines.TryAdd(line.LineId, new CalculationLine(
                line.LineId, line.ProductId, line.CategoryId, line.Quantity, originalAmount, originalAmount)))
            {
                throw new ArgumentException("Cart line IDs must be unique.", nameof(cart));
            }
        }

        return lines;
    }

    private static Dictionary<string, decimal> ValidateDiscounts(
        DiscountProposal proposal, Dictionary<string, CalculationLine> lines, MoneyMath money)
    {
        var discounts = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (lineId, discount) in proposal.Discounts)
        {
            if (!lines.TryGetValue(lineId, out var line))
            {
                throw new InvalidOperationException($"A rule proposed a discount for unknown line '{lineId}'.");
            }

            var units = money.ToMinorUnits(discount);
            if (discount > line.CurrentAmount)
            {
                throw new InvalidOperationException($"The discount exceeds the current amount of line '{lineId}'.");
            }

            if (units > 0)
            {
                discounts.Add(lineId, units);
            }
        }

        return discounts;
    }

    private sealed record RegisteredRule(IDiscountRule Strategy, RuleMetadata Metadata, string? PromoCode);
}
