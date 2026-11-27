using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Domain.Contracts;

public enum SignatureMethod
{
    Typed = 0,
    Drawn = 1,
}

/// <summary>
/// Demo e-signature evidence for an accepted quote. Not a certified e-signature service: it records who signed,
/// how, from where and exactly which document (SHA-256 of the PDF they accepted).
/// </summary>
public sealed class Signature : TenantEntity
{
    public Guid QuoteId { get; set; }
    public Quote? Quote { get; set; }

    public required string SignerName { get; set; }
    public required string SignerEmail { get; set; }
    public SignatureMethod Method { get; set; }
    public string? TypedName { get; set; }

    /// <summary>PNG of the drawn signature (Drawn only).</summary>
    public byte[]? DrawnImagePng { get; set; }

    public DateTimeOffset SignedAt { get; set; }
    public string? IpAddress { get; set; }
    public string? UserAgent { get; set; }

    /// <summary>Exact consent statement the signer agreed to.</summary>
    public required string ConsentText { get; set; }

    /// <summary>The quote PDF as accepted, and its SHA-256 (hex).</summary>
    public required byte[] AcceptedPdf { get; set; }
    public required string AcceptedPdfSha256 { get; set; }

    /// <summary>Accepted PDF plus the signature certificate page, and its SHA-256 (hex).</summary>
    public required byte[] SignedPdf { get; set; }
    public required string SignedPdfSha256 { get; set; }
}

public enum ContractStatus
{
    Active = 0,
    Expired = 1,
    Terminated = 2,

    /// <summary>A past term that was replaced by a renewal contract.</summary>
    Renewed = 3,
}

public enum RenewalType
{
    /// <summary>Renews for another term unless cancelled within the notice period.</summary>
    AutoRenew = 0,

    /// <summary>Requires a new quote/signature to continue.</summary>
    Manual = 1,

    /// <summary>Ends at the end date.</summary>
    None = 2,
}

public sealed class Contract : TenantEntity
{
    public int Number { get; set; }
    public required string Title { get; set; }

    public Guid DealId { get; set; }
    public Deal? Deal { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public Guid? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid? OwnerId { get; set; }

    /// <summary>The accepted quote (null for contracts imported/signed outside OpenRevenue).</summary>
    public Guid? QuoteId { get; set; }
    public Quote? Quote { get; set; }
    public Guid? SignatureId { get; set; }
    public Signature? Signature { get; set; }
    public Guid? PreviousContractId { get; set; }

    public ContractStatus Status { get; set; } = ContractStatus.Active;
    public DateOnly StartDate { get; set; }
    public DateOnly EndDate { get; set; }
    public int TermMonths { get; set; } = 12;
    public RenewalType RenewalType { get; set; } = RenewalType.AutoRenew;
    public int NoticeDays { get; set; } = 30;

    public string Currency { get; set; } = Currencies.Usd;
    public decimal AnnualRecurringValue { get; set; }
    public decimal OneTimeValue { get; set; }
    public decimal TotalValue { get; set; }

    public DateTimeOffset? SignedAt { get; set; }
    public string? Terms { get; set; }
    public string? Notes { get; set; }
    public DateTimeOffset? TerminatedAt { get; set; }
    public string? TerminationReason { get; set; }

    // Renewal alert bookkeeping (90/60/30 days before the end date), so each alert fires once per term.
    public DateTimeOffset? RenewalAlert90At { get; set; }
    public DateTimeOffset? RenewalAlert60At { get; set; }
    public DateTimeOffset? RenewalAlert30At { get; set; }

    public string DisplayNumber => $"C-{Number}";

    public DateOnly NoticeDeadline => EndDate.AddDays(-NoticeDays);

    public int DaysUntilEnd(DateOnly today) => EndDate.DayNumber - today.DayNumber;

    public static DateOnly EndFor(DateOnly start, int termMonths) => start.AddMonths(termMonths).AddDays(-1);

    /// <summary>Rolls an auto-renewing contract into its next term and resets the alerts.</summary>
    public void RollToNextTerm()
    {
        StartDate = EndDate.AddDays(1);
        EndDate = EndFor(StartDate, TermMonths);
        RenewalAlert90At = RenewalAlert60At = RenewalAlert30At = null;
    }
}
