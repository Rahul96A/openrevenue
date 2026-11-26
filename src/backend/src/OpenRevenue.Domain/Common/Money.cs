namespace OpenRevenue.Domain.Common;

/// <summary>
/// Monetary amount stored as decimal(18,2) with an ISO-4217 currency code.
/// Arithmetic is only allowed between amounts of the same currency.
/// </summary>
public readonly record struct Money(decimal Amount, string Currency)
{
    public static Money Zero(string currency) => new(0m, currency);

    public Money Round() => this with { Amount = decimal.Round(Amount, 2, MidpointRounding.AwayFromZero) };

    public static Money operator +(Money a, Money b) => new(a.Amount + b.Amount, SameCurrency(a, b));
    public static Money operator -(Money a, Money b) => new(a.Amount - b.Amount, SameCurrency(a, b));
    public static Money operator *(Money a, decimal factor) => new(a.Amount * factor, a.Currency);

    private static string SameCurrency(Money a, Money b) =>
        string.Equals(a.Currency, b.Currency, StringComparison.OrdinalIgnoreCase)
            ? a.Currency
            : throw new InvalidOperationException($"Currency mismatch: {a.Currency} vs {b.Currency}.");

    public override string ToString() => $"{Amount:0.00} {Currency}";
}

public static class Currencies
{
    public const string Usd = "USD";
    public const string Eur = "EUR";
    public const string Gbp = "GBP";
    public const int CodeLength = 3;
}
