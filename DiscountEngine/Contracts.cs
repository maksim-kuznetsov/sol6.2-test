namespace DiscountEngine;

public sealed record Currency
{
    public Currency(string code, int decimalPlaces)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentOutOfRangeException.ThrowIfNegative(decimalPlaces);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimalPlaces, 28);
        Code = code.Trim().ToUpperInvariant();
        DecimalPlaces = decimalPlaces;
    }

    public string Code { get; }
    public int DecimalPlaces { get; }
}

public sealed record Cart(
    Currency Currency,
    IReadOnlyList<CartLine> Lines,
    IReadOnlyList<string?> PromoCodes);

/// <summary>A line without its own currency uses the cart currency.</summary>
public sealed record CartLine(
    string LineId, string ProductId, string CategoryId, decimal UnitPrice, int Quantity,
    Currency? Currency = null);

public sealed record CalculationLine(
    string LineId, string ProductId, string CategoryId, int Quantity,
    decimal OriginalAmount, decimal CurrentAmount);

public sealed class RuleMetadata
{
    public RuleMetadata(string ruleId, int priority, IEnumerable<string>? incompatibleRuleIds = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ruleId);
        RuleId = ruleId;
        Priority = priority;

        var conflicts = (incompatibleRuleIds ?? []).ToArray();
        foreach (var id in conflicts)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(id);
        }

        IncompatibleRuleIds = Array.AsReadOnly(conflicts);
    }

    public string RuleId { get; }
    public int Priority { get; }
    public IReadOnlyList<string> IncompatibleRuleIds { get; }
}

public sealed class CalculationSnapshot
{
    internal CalculationSnapshot(
        MoneyMath money, IEnumerable<CalculationLine> lines, IReadOnlySet<string> promoCodes,
        decimal originalTotal, decimal currentTotal)
    {
        Money = money;
        Lines = Array.AsReadOnly(lines.ToArray());
        PromoCodes = promoCodes;
        OriginalTotal = originalTotal;
        CurrentTotal = currentTotal;
    }

    public MoneyMath Money { get; }
    public Currency Currency => Money.Currency;
    public IReadOnlyList<CalculationLine> Lines { get; }
    public IReadOnlySet<string> PromoCodes { get; }
    public decimal OriginalTotal { get; }
    public decimal CurrentTotal { get; }
}

public interface IDiscountRule
{
    RuleMetadata Metadata { get; }
    string? PromoCode => null;
    DiscountProposal Evaluate(CalculationSnapshot snapshot);
}

public sealed class DiscountProposal
{
    private DiscountProposal(IReadOnlyDictionary<string, decimal> discounts, string? reason)
    {
        Discounts = discounts;
        Reason = reason;
    }

    public IReadOnlyDictionary<string, decimal> Discounts { get; }
    public string? Reason { get; }

    public static DiscountProposal Apply(IEnumerable<KeyValuePair<string, decimal>> discounts) =>
        new(new Dictionary<string, decimal>(discounts, StringComparer.Ordinal).AsReadOnly(), null);

    public static DiscountProposal NotApplicable(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(new Dictionary<string, decimal>(StringComparer.Ordinal).AsReadOnly(), reason);
    }
}

public interface IConflictResolver
{
    bool HasConflict(RuleMetadata candidate, IReadOnlyList<RuleMetadata> appliedRules);
}

public sealed class DefaultConflictResolver : IConflictResolver
{
    public bool HasConflict(RuleMetadata candidate, IReadOnlyList<RuleMetadata> appliedRules) =>
        appliedRules.Any(applied =>
            candidate.IncompatibleRuleIds.Contains(applied.RuleId, StringComparer.Ordinal) ||
            applied.IncompatibleRuleIds.Contains(candidate.RuleId, StringComparer.Ordinal));
}

public enum PromoCodeStatus
{
    Unknown,
    NotApplicable,
    Conflict,
    Applied
}

public sealed record PromoCodeResult(string Code, string? RuleId, PromoCodeStatus Status, string? Reason);

public sealed record AppliedRule(string RuleId, decimal TotalDiscount, IReadOnlyDictionary<string, decimal> Discounts);

public sealed record LineResult(string LineId, decimal OriginalAmount, decimal FinalAmount);

public sealed record CalculationResult(
    Currency Currency,
    decimal OriginalTotal,
    decimal TotalDiscount,
    decimal FinalTotal,
    IReadOnlyList<LineResult> Lines,
    IReadOnlyList<AppliedRule> AppliedRules,
    IReadOnlyList<PromoCodeResult> PromoCodes);
