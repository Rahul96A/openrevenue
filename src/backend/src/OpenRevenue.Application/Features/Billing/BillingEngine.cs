using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Application.Features.Billing;

/// <summary>
/// Turns due subscription periods into invoices (billing in advance). Used by the daily billing run and by the
/// demo seed (with a simulated "as of" date). Adds entities to the context; the caller saves.
/// </summary>
public sealed class BillingEngine(IAppDbContext db, ISequenceGenerator sequences)
{
    /// <param name="subscription">Must have Items and Company loaded.</param>
    /// <param name="openCredits">Open credit notes for the subscription's company; consumed in order.</param>
    public async Task<BillingResult> BillAsync(
        Subscription subscription,
        DateOnly asOf,
        IReadOnlyList<TaxRule> taxRules,
        IList<CreditNote> openCredits,
        DateTimeOffset now,
        CancellationToken ct)
    {
        var invoices = new List<Invoice>();
        var canceled = false;

        while (subscription.Status != SubscriptionStatus.Canceled && subscription.NextBillingDate <= asOf)
        {
            // Cancel-at-period-end: the paid period is over, so stop instead of billing the next one.
            if (subscription.CancelAtPeriodEnd && subscription.CurrentPeriodEnd is { } paidThrough)
            {
                Cancel(subscription, paidThrough.AddDays(1));
                canceled = true;
                break;
            }

            var start = subscription.NextBillingDate;
            var end = BillingMath.PeriodEnd(start, subscription.BillingCycle);
            // Issued on the period start (in the past only when catching up, e.g. the demo seed).
            var issuedAt = new DateTimeOffset(start.ToDateTime(new TimeOnly(6, 0)), TimeSpan.Zero);
            var invoice = new Invoice
            {
                Number = (int)await sequences.NextAsync(Sequences.Invoice, Sequences.DefaultStart, ct),
                CompanyId = subscription.CompanyId,
                ContactId = subscription.ContactId,
                SubscriptionId = subscription.Id,
                ContractId = subscription.ContractId,
                IssueDate = start,
                DueDate = start.AddDays(subscription.PaymentTermsDays),
                PeriodStart = start,
                PeriodEnd = end,
                Currency = subscription.Currency,
                CreatedAt = issuedAt < now ? issuedAt : now,
            };

            foreach (var item in subscription.Items.Where(i => i.IsRecurring).OrderBy(i => i.Name))
            {
                invoice.AddLine(InvoiceLineKind.Recurring, $"{item.Name} · {start:MMM d} – {end:MMM d, yyyy}", item.Quantity, item.UnitPrice, start, end, item.ProductId);
            }

            foreach (var item in subscription.Items.Where(i => !i.IsRecurring && i.BilledAt is null))
            {
                invoice.AddLine(InvoiceLineKind.OneTime, item.Name, item.Quantity, item.UnitPrice, productId: item.ProductId);
                item.BilledAt = invoice.CreatedAt;
            }

            var company = subscription.Company ?? throw new InvalidOperationException("Subscription company must be loaded.");
            invoice.Finalize(TaxCalculator.Resolve(taxRules, company.Country, company.Region), asOf);

            foreach (var credit in openCredits.Where(c => c.Status == CreditNoteStatus.Open && c.CompanyId == subscription.CompanyId && c.Currency == invoice.Currency))
            {
                if (invoice.AmountDue <= 0)
                {
                    break;
                }

                credit.Use(invoice.ApplyCredit(credit.RemainingAmount, asOf, now));
            }

            db.Invoices.Add(invoice);
            invoices.Add(invoice);
            subscription.CurrentPeriodStart = start;
            subscription.CurrentPeriodEnd = end;
            subscription.NextBillingDate = end.AddDays(1);
        }

        return new BillingResult(invoices, canceled);
    }

    private void Cancel(Subscription subscription, DateOnly effective)
    {
        subscription.Status = SubscriptionStatus.Canceled;
        subscription.CanceledAt = new DateTimeOffset(effective.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        db.SubscriptionChanges.Add(new SubscriptionChange
        {
            SubscriptionId = subscription.Id,
            Kind = SubscriptionChangeKind.Canceled,
            Description = $"Canceled at the end of the paid period ({effective.AddDays(-1):MMM d, yyyy})",
            EffectiveDate = effective,
            ActorName = "Billing run",
            CreatedAt = subscription.CanceledAt.Value,
        });
    }
}

public sealed record BillingResult(IReadOnlyList<Invoice> Invoices, bool Canceled);

/// <summary>Builds a subscription from an accepted quote: recurring lines become items priced per billing cycle.</summary>
public static class SubscriptionFactory
{
    public static Subscription FromQuote(Quote quote, Contract contract, int number)
    {
        var recurring = quote.Lines.Where(l => l.ProductType == ProductType.Recurring).ToList();
        // The cycle follows the biggest recurring line (e.g. annual seats + a monthly add-on → annual billing).
        var cycle = recurring.Count == 0
            ? BillingCycle.Annual
            : (recurring.MaxBy(l => l.AnnualizedNetAmount)!.BillingPeriod ?? BillingPeriod.Annual) switch
            {
                BillingPeriod.Monthly => BillingCycle.Monthly,
                BillingPeriod.Quarterly => BillingCycle.Quarterly,
                _ => BillingCycle.Annual,
            };

        var subscription = new Subscription
        {
            Number = number,
            CompanyId = quote.CompanyId,
            ContactId = quote.ContactId,
            DealId = quote.DealId,
            QuoteId = quote.Id,
            ContractId = contract.Id,
            OwnerId = quote.OwnerId,
            BillingCycle = cycle,
            Currency = quote.Currency,
            StartDate = contract.StartDate,
            NextBillingDate = contract.StartDate,
        };

        foreach (var line in quote.Lines.OrderBy(l => l.SortOrder))
        {
            var unitNet = line.Quantity == 0 ? 0 : line.NetAmount / line.Quantity;
            subscription.Items.Add(new SubscriptionItem
            {
                ProductId = line.ProductId,
                Sku = line.Sku,
                Name = line.Name,
                Unit = line.Unit,
                Quantity = line.Quantity,
                IsRecurring = line.ProductType == ProductType.Recurring,
                UnitPrice = decimal.Round(line.ProductType == ProductType.Recurring
                    ? BillingMath.ToCycle(unitNet, line.BillingPeriod ?? BillingPeriod.Annual, cycle)
                    : unitNet, 4),
            });
        }

        return subscription;
    }
}
