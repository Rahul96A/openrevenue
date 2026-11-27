using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Infrastructure.Persistence.Seed;

/// <summary>
/// Deterministic contracts: one per won deal (14), signed e-signatures for deals won through an accepted quote,
/// plus 4 prior-year terms marked Renewed — 18 contracts in total. End dates fall across the next year,
/// so the renewal calendar and 90/60/30-day alerts have realistic data.
/// </summary>
public sealed class DemoContractSeeder(
    AppDbContext db, ISequenceGenerator sequences, IQuotePdfRenderer renderer, IUserDirectory users, TimeProvider clock)
{
    private const string DemoUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0 Safari/537.36 (demo seed)";

    public async Task<int> SeedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var wonDeals = await db.Deals.Where(d => d.Stage == DealStage.ClosedWon).OrderBy(d => d.ClosedAt).ToListAsync(ct);
        var acceptedQuotes = await db.Quotes
            .Include(q => q.Lines.OrderBy(l => l.SortOrder))
            .Include(q => q.Company)
            .Include(q => q.Contact)
            .Include(q => q.Template)
            .Where(q => q.Status == QuoteStatus.Accepted)
            .ToListAsync(ct);
        var quoteByDeal = acceptedQuotes.GroupBy(q => q.DealId).ToDictionary(g => g.Key, g => g.OrderByDescending(q => q.Version).First());

        var plans = new List<(Contract Contract, Quote? Quote, Contract? Previous)>();
        var index = 0;
        foreach (var deal in wonDeals)
        {
            var quote = quoteByDeal.GetValueOrDefault(deal.Id);
            var signedAt = quote?.AcceptedAt ?? deal.ClosedAt ?? now.AddDays(-30);
            var start = DateOnly.FromDateTime(signedAt.UtcDateTime);
            var contract = new Contract
            {
                Title = deal.Name,
                DealId = deal.Id,
                CompanyId = deal.CompanyId,
                ContactId = quote?.ContactId ?? deal.PrimaryContactId,
                OwnerId = deal.OwnerId,
                QuoteId = quote?.Id,
                StartDate = start,
                EndDate = Contract.EndFor(start, 12),
                RenewalType = index % 4 == 3 ? RenewalType.Manual : RenewalType.AutoRenew,
                NoticeDays = 30,
                Currency = deal.Currency,
                AnnualRecurringValue = quote?.RecurringAnnualTotal ?? deal.Amount,
                OneTimeValue = quote?.OneTimeTotal ?? 0,
                TotalValue = quote?.Total ?? deal.Amount,
                SignedAt = signedAt,
                Terms = quote?.Terms,
                CreatedAt = signedAt,
            };

            // Four long-standing customers renewed from a previous term.
            Contract? previous = null;
            if (index < 4)
            {
                var prevStart = start.AddMonths(-12);
                previous = new Contract
                {
                    Title = $"{deal.Name} (previous term)",
                    DealId = deal.Id,
                    CompanyId = deal.CompanyId,
                    ContactId = contract.ContactId,
                    OwnerId = deal.OwnerId,
                    Status = ContractStatus.Renewed,
                    StartDate = prevStart,
                    EndDate = Contract.EndFor(prevStart, 12),
                    RenewalType = RenewalType.AutoRenew,
                    Currency = deal.Currency,
                    AnnualRecurringValue = decimal.Round(contract.AnnualRecurringValue * 0.85m, 2),
                    TotalValue = decimal.Round(contract.AnnualRecurringValue * 0.85m, 2),
                    SignedAt = signedAt.AddMonths(-12),
                    CreatedAt = signedAt.AddMonths(-12),
                };
                contract.PreviousContractId = previous.Id;
            }

            plans.Add((contract, quote, previous));
            index++;
        }

        // Numbers in chronological order of signing.
        var all = plans.SelectMany(p => p.Previous is null ? [p.Contract] : new[] { p.Previous, p.Contract }).OrderBy(c => c.StartDate).ToList();
        foreach (var contract in all)
        {
            contract.Number = (int)await sequences.NextAsync(Sequences.Contract, Sequences.ContractStart, ct);
            db.Contracts.Add(contract);
        }

        var ip = 10;
        foreach (var (contract, quote, _) in plans)
        {
            if (quote is null)
            {
                continue;
            }

            var signer = quote.Contact is null ? quote.Company!.Name : $"{quote.Contact.FirstName} {quote.Contact.LastName}";
            var signerEmail = quote.Contact?.Email ?? "signer@example.com";
            var signedAt = quote.AcceptedAt ?? now;
            var model = await QuotePdfModelFactory.BuildAsync(db, users, quote, ct);
            var acceptedPdf = renderer.Render(model with { Status = QuoteStatus.Sent.ToString() });
            var consent = PublicQuoteRules.ConsentText(quote.Company!.Name);
            var hash = PublicQuoteRules.Sha256Hex(acceptedPdf);
            var ipAddress = $"203.0.113.{ip++}"; // TEST-NET-3 documentation range
            var signedPdf = renderer.Render(model, new SignatureCertificate(
                quote.DisplayNumber, quote.Version, contract.DisplayNumber, hash, signer, signerEmail, "Typed", signer, null,
                signedAt, ipAddress, DemoUserAgent, consent));

            var signature = new Signature
            {
                QuoteId = quote.Id,
                SignerName = signer,
                SignerEmail = signerEmail,
                Method = SignatureMethod.Typed,
                TypedName = signer,
                SignedAt = signedAt,
                IpAddress = ipAddress,
                UserAgent = DemoUserAgent,
                ConsentText = consent,
                AcceptedPdf = acceptedPdf,
                AcceptedPdfSha256 = hash,
                SignedPdf = signedPdf,
                SignedPdfSha256 = PublicQuoteRules.Sha256Hex(signedPdf),
                CreatedAt = signedAt,
            };
            db.Signatures.Add(signature);
            contract.SignatureId = signature.Id;

            // Signed copies stay downloadable from the customer link.
            quote.PublicToken ??= System.Buffers.Text.Base64Url.EncodeToString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
            quote.PublicTokenExpiresAt = signedAt.AddDays(180) > now ? signedAt.AddDays(180) : now.AddDays(30);
        }

        await db.SaveChangesAsync(ct);
        return all.Count;
    }
}
