using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Contracts;

// ---------------------------------------------------------------- DTOs

public sealed record ContractSummaryDto(
    Guid Id,
    int Number,
    string Title,
    ContractStatus Status,
    Guid CompanyId,
    string CompanyName,
    Guid DealId,
    DateOnly StartDate,
    DateOnly EndDate,
    int DaysUntilEnd,
    DateOnly NoticeDeadline,
    RenewalType RenewalType,
    decimal AnnualRecurringValue,
    string Currency,
    Guid? OwnerId,
    string? OwnerName,
    bool HasSignature);

public sealed record SignatureAuditDto(
    string SignerName,
    string SignerEmail,
    SignatureMethod Method,
    string? TypedName,
    string? DrawnImageDataUrl,
    DateTimeOffset SignedAt,
    string? IpAddress,
    string? UserAgent,
    string ConsentText,
    string AcceptedPdfSha256,
    string SignedPdfSha256);

public sealed record ContractActionsDto(bool CanEdit, bool CanTerminate);

public sealed record ContractDetailDto(
    ContractSummaryDto Summary,
    Guid? QuoteId,
    int? QuoteNumber,
    int? QuoteVersion,
    string? ContactName,
    string? ContactEmail,
    int TermMonths,
    int NoticeDays,
    decimal OneTimeValue,
    decimal TotalValue,
    DateTimeOffset? SignedAt,
    string? Terms,
    string? Notes,
    DateTimeOffset? TerminatedAt,
    string? TerminationReason,
    Guid? PreviousContractId,
    SignatureAuditDto? Signature,
    ContractActionsDto Actions);

public sealed record UpdateContractRequest(RenewalType RenewalType, int NoticeDays, string? Notes);

public sealed record TerminateContractRequest(string Reason);

public sealed record RenewalRunSummary(int ContractsChecked, int AlertsCreated, int AutoRenewed, int Expired);

public sealed record ContractPdfFile(byte[] Content, string FileName);

// ---------------------------------------------------------------- Requests

public sealed record ListContractsQuery(string? Search, ContractStatus? Status, Guid? CompanyId, int? EndingWithinDays, int? Page, int? PageSize)
    : IRequest<PagedResult<ContractSummaryDto>>;
public sealed record ListRenewalsQuery(int Days) : IRequest<IReadOnlyList<ContractSummaryDto>>;
public sealed record GetContractQuery(Guid Id) : IRequest<ContractDetailDto>;
public sealed record UpdateContractCommand(Guid Id, UpdateContractRequest Request) : IRequest<ContractDetailDto>;
public sealed record TerminateContractCommand(Guid Id, TerminateContractRequest Request) : IRequest<ContractDetailDto>;
public sealed record GetContractSignedPdfQuery(Guid Id) : IRequest<ContractPdfFile>;

/// <summary>Daily job (also runnable on demand): 90/60/30-day renewal alerts, auto-renewals and expiries.</summary>
public sealed record ProcessContractRenewalsCommand : IRequest<RenewalRunSummary>;

public sealed class UpdateContractCommandValidator : AbstractValidator<UpdateContractCommand>
{
    public UpdateContractCommandValidator()
    {
        RuleFor(x => x.Request.RenewalType).IsInEnum();
        RuleFor(x => x.Request.NoticeDays).InclusiveBetween(0, 365);
        RuleFor(x => x.Request.Notes).MaximumLength(4000);
    }
}

public sealed class TerminateContractCommandValidator : AbstractValidator<TerminateContractCommand>
{
    public TerminateContractCommandValidator() => RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
}

public sealed class ListRenewalsQueryValidator : AbstractValidator<ListRenewalsQuery>
{
    public ListRenewalsQueryValidator() => RuleFor(x => x.Days).InclusiveBetween(1, 730);
}

// ---------------------------------------------------------------- Handlers

internal sealed class ContractHandlers(IAppDbContext db, IUserDirectory users, ICurrentUser user, TimeProvider clock) :
    IRequestHandler<ListContractsQuery, PagedResult<ContractSummaryDto>>,
    IRequestHandler<ListRenewalsQuery, IReadOnlyList<ContractSummaryDto>>,
    IRequestHandler<GetContractQuery, ContractDetailDto>,
    IRequestHandler<UpdateContractCommand, ContractDetailDto>,
    IRequestHandler<TerminateContractCommand, ContractDetailDto>,
    IRequestHandler<GetContractSignedPdfQuery, ContractPdfFile>
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PagedResult<ContractSummaryDto>> HandleAsync(ListContractsQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Contracts.AsNoTracking();
        if (request.Status is { } status) query = query.Where(c => c.Status == status);
        if (request.CompanyId is { } companyId) query = query.Where(c => c.CompanyId == companyId);
        if (request.EndingWithinDays is { } days)
        {
            var until = Today.AddDays(days);
            query = query.Where(c => c.Status == ContractStatus.Active && c.EndDate <= until);
        }

        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var number = int.TryParse(digits, out var n) ? n : -1;
            query = query.Where(c => c.Number == number || c.Title.ToLower().Contains(term) || c.Company!.Name.ToLower().Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await Project(query.OrderBy(c => c.Status).ThenBy(c => c.EndDate)).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<ContractSummaryDto>(await FinishAsync(rows, cancellationToken), page, pageSize, total);
    }

    public async Task<IReadOnlyList<ContractSummaryDto>> HandleAsync(ListRenewalsQuery request, CancellationToken cancellationToken)
    {
        var today = Today;
        var until = today.AddDays(request.Days);
        var rows = await Project(db.Contracts.AsNoTracking()
                .Where(c => c.Status == ContractStatus.Active && c.EndDate >= today && c.EndDate <= until)
                .OrderBy(c => c.EndDate))
            .ToListAsync(cancellationToken);
        return await FinishAsync(rows, cancellationToken);
    }

    public async Task<ContractDetailDto> HandleAsync(GetContractQuery request, CancellationToken cancellationToken)
    {
        var contract = await db.Contracts.AsNoTracking()
                           .Include(c => c.Company)
                           .Include(c => c.Contact)
                           .Include(c => c.Quote)
                           .SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                       ?? throw new NotFoundException("Contract", request.Id);

        var signature = contract.SignatureId is { } signatureId
            ? await db.Signatures.AsNoTracking()
                .Where(s => s.Id == signatureId)
                .Select(s => new SignatureAuditDto(
                    s.SignerName, s.SignerEmail, s.Method, s.TypedName,
                    s.DrawnImagePng == null ? null : "data:image/png;base64," + Convert.ToBase64String(s.DrawnImagePng),
                    s.SignedAt, s.IpAddress, s.UserAgent, s.ConsentText, s.AcceptedPdfSha256, s.SignedPdfSha256))
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        var summary = (await FinishAsync([ToRow(contract)], cancellationToken))[0];
        var isActive = contract.Status == ContractStatus.Active;
        var isFinance = user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Finance);

        return new ContractDetailDto(
            summary,
            contract.QuoteId,
            contract.Quote?.Number,
            contract.Quote?.Version,
            contract.Contact is null ? null : $"{contract.Contact.FirstName} {contract.Contact.LastName}",
            contract.Contact?.Email,
            contract.TermMonths,
            contract.NoticeDays,
            contract.OneTimeValue,
            contract.TotalValue,
            contract.SignedAt,
            contract.Terms,
            contract.Notes,
            contract.TerminatedAt,
            contract.TerminationReason,
            contract.PreviousContractId,
            signature,
            new ContractActionsDto(CanEdit: isActive, CanTerminate: isActive && isFinance));
    }

    public async Task<ContractDetailDto> HandleAsync(UpdateContractCommand request, CancellationToken cancellationToken)
    {
        var contract = await LoadActiveAsync(request.Id, cancellationToken);
        var changes = new List<string>();
        if (contract.RenewalType != request.Request.RenewalType) changes.Add($"renewal {contract.RenewalType} → {request.Request.RenewalType}");
        if (contract.NoticeDays != request.Request.NoticeDays) changes.Add($"notice {contract.NoticeDays} → {request.Request.NoticeDays} days");

        contract.RenewalType = request.Request.RenewalType;
        contract.NoticeDays = request.Request.NoticeDays;
        contract.Notes = string.IsNullOrWhiteSpace(request.Request.Notes) ? null : request.Request.Notes.Trim();
        if (changes.Count > 0)
        {
            db.Activities.Add(ActivityFactory.System(user, clock.GetUtcNow(), ActivityKind.System,
                $"Contract {contract.DisplayNumber} updated", contract.CompanyId, dealId: contract.DealId, body: string.Join("; ", changes)));
        }

        await db.SaveChangesAsync(cancellationToken);
        return await HandleAsync(new GetContractQuery(contract.Id), cancellationToken);
    }

    public async Task<ContractDetailDto> HandleAsync(TerminateContractCommand request, CancellationToken cancellationToken)
    {
        var contract = await LoadActiveAsync(request.Id, cancellationToken);
        var now = clock.GetUtcNow();
        contract.Status = ContractStatus.Terminated;
        contract.TerminatedAt = now;
        contract.TerminationReason = request.Request.Reason.Trim();
        db.Activities.Add(ActivityFactory.System(user, now, ActivityKind.System,
            $"Contract {contract.DisplayNumber} terminated", contract.CompanyId, dealId: contract.DealId, body: $"Reason: {contract.TerminationReason}"));
        await db.SaveChangesAsync(cancellationToken);
        return await HandleAsync(new GetContractQuery(contract.Id), cancellationToken);
    }

    public async Task<ContractPdfFile> HandleAsync(GetContractSignedPdfQuery request, CancellationToken cancellationToken)
    {
        var row = await db.Contracts.AsNoTracking()
                      .Where(c => c.Id == request.Id)
                      .Select(c => new { c.Number, c.SignatureId })
                      .SingleOrDefaultAsync(cancellationToken)
                  ?? throw new NotFoundException("Contract", request.Id);
        var pdf = row.SignatureId is { } id
            ? await db.Signatures.AsNoTracking().Where(s => s.Id == id).Select(s => s.SignedPdf).SingleOrDefaultAsync(cancellationToken)
            : null;
        return pdf is null
            ? throw new BusinessRuleException("no_signed_document", "This contract was recorded without an OpenRevenue e-signature, so there is no signed PDF.")
            : new ContractPdfFile(pdf, $"C-{row.Number}-signed.pdf");
    }

    private async Task<Contract> LoadActiveAsync(Guid id, CancellationToken ct)
    {
        var contract = await db.Contracts.SingleOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("Contract", id);
        return contract.Status == ContractStatus.Active
            ? contract
            : throw new BusinessRuleException("contract_not_active", $"A contract that is {contract.Status} can't be changed.");
    }

    // EF can't translate DateOnly arithmetic portably, so rows are projected and finished in memory.
    private sealed record Row(Contract Contract, string CompanyName);

    private static IQueryable<Row> Project(IQueryable<Contract> query) => query.Select(c => new Row(c, c.Company!.Name));

    private static Row ToRow(Contract c) => new(c, c.Company!.Name);

    private async Task<List<ContractSummaryDto>> FinishAsync(IReadOnlyList<Row> rows, CancellationToken ct)
    {
        var owners = await users.GetManyAsync(rows.Select(r => r.Contract.OwnerId), ct);
        var today = Today;
        return rows.Select(r =>
        {
            var c = r.Contract;
            return new ContractSummaryDto(
                c.Id, c.Number, c.Title, c.Status, c.CompanyId, r.CompanyName, c.DealId, c.StartDate, c.EndDate,
                c.DaysUntilEnd(today), c.NoticeDeadline, c.RenewalType, c.AnnualRecurringValue, c.Currency,
                c.OwnerId, owners.NameOf(c.OwnerId), c.SignatureId is not null);
        }).ToList();
    }
}

internal sealed class ProcessContractRenewalsHandler(
    IAppDbContext db, IUserDirectory users, IEmailSender email, IAppUrls urls, ICurrentUser user, TimeProvider clock)
    : IRequestHandler<ProcessContractRenewalsCommand, RenewalRunSummary>
{
    public async Task<RenewalRunSummary> HandleAsync(ProcessContractRenewalsCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var contracts = await db.Contracts.Include(c => c.Company).Where(c => c.Status == ContractStatus.Active).ToListAsync(cancellationToken);
        var owners = await users.GetManyAsync(contracts.Select(c => c.OwnerId), cancellationToken);
        var outbox = new List<EmailMessage>();
        int alerts = 0, renewed = 0, expired = 0;

        foreach (var contract in contracts)
        {
            if (contract.EndDate < today)
            {
                if (contract.RenewalType == RenewalType.AutoRenew)
                {
                    while (contract.EndDate < today)
                    {
                        contract.RollToNextTerm();
                    }

                    renewed++;
                    Log(contract, $"Contract {contract.DisplayNumber} auto-renewed", $"New term {contract.StartDate:MMM d, yyyy} – {contract.EndDate:MMM d, yyyy}");
                }
                else
                {
                    contract.Status = ContractStatus.Expired;
                    expired++;
                    Log(contract, $"Contract {contract.DisplayNumber} expired", $"Ended {contract.EndDate:MMM d, yyyy} ({contract.RenewalType} renewal)");
                }

                continue;
            }

            var days = contract.DaysUntilEnd(today);
            int? window = days <= 30 ? 30 : days <= 60 ? 60 : days <= 90 ? 90 : null;
            if (window is null || AlreadyAlerted(contract, window.Value))
            {
                continue;
            }

            // Mark this window and any wider ones, so a late first run doesn't send three alerts at once.
            if (window <= 90) contract.RenewalAlert90At ??= now;
            if (window <= 60) contract.RenewalAlert60At ??= now;
            if (window <= 30) contract.RenewalAlert30At ??= now;
            alerts++;

            var renewalNote = contract.RenewalType switch
            {
                RenewalType.AutoRenew => $"Auto-renews on {contract.EndDate.AddDays(1):MMM d, yyyy} unless the customer gives notice by {contract.NoticeDeadline:MMM d, yyyy}.",
                RenewalType.Manual => "Needs a renewal quote and signature to continue.",
                _ => "Ends without renewal.",
            };
            var subject = $"Renewal in {days} days: {contract.DisplayNumber} {contract.Company!.Name}";
            var due = new DateTimeOffset(Min(today.AddDays(7), contract.NoticeDeadline < today ? today : contract.NoticeDeadline).ToDateTime(new TimeOnly(17, 0)), TimeSpan.Zero);
            db.Activities.Add(new ActivityLog
            {
                Kind = ActivityKind.Task,
                Subject = subject,
                Body = $"{renewalNote} Annual value {contract.AnnualRecurringValue:N0} {contract.Currency}.",
                CompanyId = contract.CompanyId,
                DealId = contract.DealId,
                ActorName = "Renewal assistant",
                OccurredAt = now,
                AssigneeId = contract.OwnerId,
                DueAt = due,
            });

            if (contract.OwnerId is { } ownerId && owners.TryGetValue(ownerId, out var owner))
            {
                var link = urls.App($"/contracts/{contract.Id}");
                outbox.Add(new EmailMessage(owner.Email, owner.DisplayName, subject,
                    $"<p>{System.Net.WebUtility.HtmlEncode(contract.Company.Name)}'s contract {contract.DisplayNumber} ends on <strong>{contract.EndDate:MMMM d, yyyy}</strong> ({days} days).</p><p>{System.Net.WebUtility.HtmlEncode(renewalNote)}</p><p><a href=\"{link}\">Open the contract</a></p>",
                    $"{contract.Company.Name}'s contract {contract.DisplayNumber} ends on {contract.EndDate:yyyy-MM-dd} ({days} days).\n{renewalNote}\n{link}"));
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        foreach (var message in outbox)
        {
            await email.SendAsync(message, cancellationToken);
        }

        return new RenewalRunSummary(contracts.Count, alerts, renewed, expired);

        void Log(Contract contract, string subject, string body) =>
            db.Activities.Add(ActivityFactory.System(user, now, ActivityKind.System, subject, contract.CompanyId, dealId: contract.DealId, body: body));
    }

    private static bool AlreadyAlerted(Contract c, int window) => window switch
    {
        30 => c.RenewalAlert30At is not null,
        60 => c.RenewalAlert60At is not null,
        _ => c.RenewalAlert90At is not null,
    };

    private static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}
