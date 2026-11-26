using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

/// <param name="ClosedWithinDays">Closed deals older than this are hidden from the board to keep it focused.</param>
public sealed record GetDealBoardQuery(Guid? OwnerId, string? Search, int ClosedWithinDays = 90) : IRequest<DealBoardDto>;

public sealed record GetDealQuery(Guid Id) : IRequest<DealDetailDto>;

public sealed record CreateDealCommand(DealInput Input) : IRequest<DealDetailDto>;

public sealed record UpdateDealCommand(Guid Id, DealInput Input) : IRequest<DealDetailDto>;

public sealed record MoveDealCommand(Guid Id, MoveDealRequest Move) : IRequest<DealDetailDto>;

public sealed record DeleteDealCommand(Guid Id) : IRequest<bool>;

public sealed class DealInputValidator : AbstractValidator<DealInput>
{
    public DealInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CompanyId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThanOrEqualTo(0).LessThan(1_000_000_000);
        RuleFor(x => x.Currency).Length(3).Matches("^[A-Za-z]{3}$").When(x => !string.IsNullOrWhiteSpace(x.Currency))
            .WithMessage("Use a three-letter ISO currency code (e.g. USD).");
        RuleFor(x => x.Description).MaximumLength(4000);
        RuleFor(x => x.Stage).IsInEnum().When(x => x.Stage is not null);
    }
}

public sealed class CreateDealCommandValidator : AbstractValidator<CreateDealCommand>
{
    public CreateDealCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new DealInputValidator());
}

public sealed class UpdateDealCommandValidator : AbstractValidator<UpdateDealCommand>
{
    public UpdateDealCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new DealInputValidator());
}

public sealed class MoveDealCommandValidator : AbstractValidator<MoveDealCommand>
{
    public MoveDealCommandValidator()
    {
        RuleFor(x => x.Move.Stage).IsInEnum();
        RuleFor(x => x.Move.LostReason).MaximumLength(500);
    }
}

internal sealed class GetDealBoardQueryHandler(IAppDbContext db, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<GetDealBoardQuery, DealBoardDto>
{
    public async Task<DealBoardDto> HandleAsync(GetDealBoardQuery request, CancellationToken cancellationToken)
    {
        var closedCutoff = clock.GetUtcNow().AddDays(-Math.Clamp(request.ClosedWithinDays, 1, 3650));
        var query = db.Deals.AsNoTracking()
            .Where(d => (d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost) || d.ClosedAt >= closedCutoff);

        if (request.OwnerId is { } ownerId)
        {
            query = query.Where(d => d.OwnerId == ownerId);
        }

        if (Common.Paging.NormalizeSearch(request.Search) is { } term)
        {
            query = query.Where(d => d.Name.ToLower().Contains(term) || d.Company!.Name.ToLower().Contains(term));
        }

        var deals = await query
            .OrderBy(d => d.CloseDate)
            .ThenByDescending(d => d.Amount)
            .Select(CrmProjections.DealSummary(clock.Today()))
            .ToListAsync(cancellationToken);

        var owners = await users.ResolveAsync(deals.Select(d => d.OwnerId), cancellationToken);
        var withOwners = deals.WithOwners(owners);

        var columns = DealStages.Ordered.Select(stage =>
        {
            var inStage = withOwners.Where(d => d.Stage == stage).ToList();
            var total = inStage.Sum(d => d.Amount);
            return new DealBoardColumnDto(
                stage,
                stage.Label(),
                stage.DefaultProbability(),
                inStage.Count,
                total,
                decimal.Round(inStage.Sum(d => d.Amount * d.Probability / 100m), 2),
                inStage);
        }).ToList();

        var currency = await db.Tenants.Select(t => t.DefaultCurrency).FirstOrDefaultAsync(cancellationToken) ?? Currencies.Usd;
        return new DealBoardDto(currency, columns);
    }
}

internal sealed class GetDealQueryHandler(IAppDbContext db, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<GetDealQuery, DealDetailDto>
{
    public async Task<DealDetailDto> HandleAsync(GetDealQuery request, CancellationToken cancellationToken)
    {
        var row = await db.Deals.AsNoTracking()
                      .Where(d => d.Id == request.Id)
                      .Select(d => new { d.Description, d.LostReason, d.ClosedAt, d.CreatedAt, d.UpdatedAt })
                      .SingleOrDefaultAsync(cancellationToken)
                  ?? throw new NotFoundException("Deal", request.Id);

        var summary = await db.Deals.AsNoTracking()
            .Where(d => d.Id == request.Id)
            .Select(CrmProjections.DealSummary(clock.Today()))
            .SingleAsync(cancellationToken);

        var owners = await users.ResolveAsync([summary.OwnerId], cancellationToken);
        return new DealDetailDto(
            summary with { OwnerName = owners.NameOf(summary.OwnerId) },
            row.Description, row.LostReason, row.ClosedAt, row.CreatedAt, row.UpdatedAt);
    }
}

internal sealed class CreateDealCommandHandler(
    IAppDbContext db, CrmGuards guards, ICurrentUser currentUser, TimeProvider clock, ISender sender)
    : IRequestHandler<CreateDealCommand, DealDetailDto>
{
    public async Task<DealDetailDto> HandleAsync(CreateDealCommand request, CancellationToken cancellationToken)
    {
        var input = request.Input with { OwnerId = request.Input.OwnerId ?? currentUser.UserId };
        await DealMapping.ValidateReferencesAsync(input, guards, cancellationToken);

        var currency = input.Currency?.ToUpperInvariant()
                       ?? await db.Tenants.Select(t => t.DefaultCurrency).FirstOrDefaultAsync(cancellationToken)
                       ?? Currencies.Usd;

        var now = clock.GetUtcNow();
        var deal = new Deal { Name = input.Name.Trim(), CompanyId = input.CompanyId };
        DealMapping.Apply(deal, input with { Currency = currency });
        deal.SetStageHistory(DealStage.Qualification, now);
        if (input.Stage is { } stage && stage != DealStage.Qualification)
        {
            deal.MoveTo(stage, now);
        }

        db.Deals.Add(deal);
        db.Activities.Add(ActivityFactory.System(
            currentUser, now, ActivityKind.System, $"Deal created in {deal.Stage.Label()}", deal.CompanyId, dealId: deal.Id));
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetDealQuery(deal.Id), cancellationToken);
    }
}

internal sealed class UpdateDealCommandHandler(IAppDbContext db, CrmGuards guards, ISender sender)
    : IRequestHandler<UpdateDealCommand, DealDetailDto>
{
    public async Task<DealDetailDto> HandleAsync(UpdateDealCommand request, CancellationToken cancellationToken)
    {
        var deal = await db.Deals.SingleOrDefaultAsync(d => d.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Deal", request.Id);
        await DealMapping.ValidateReferencesAsync(request.Input, guards, cancellationToken);

        DealMapping.Apply(deal, request.Input with { Currency = request.Input.Currency?.ToUpperInvariant() ?? deal.Currency });
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetDealQuery(deal.Id), cancellationToken);
    }
}

internal sealed class MoveDealCommandHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock, ISender sender)
    : IRequestHandler<MoveDealCommand, DealDetailDto>
{
    public async Task<DealDetailDto> HandleAsync(MoveDealCommand request, CancellationToken cancellationToken)
    {
        var deal = await db.Deals.SingleOrDefaultAsync(d => d.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Deal", request.Id);

        var now = clock.GetUtcNow();
        var previous = deal.MoveTo(request.Move.Stage, now, request.Move.LostReason);
        if (previous is not null)
        {
            var subject = $"Stage changed: {previous.Value.Label()} → {deal.Stage.Label()}";
            var body = deal.Stage == DealStage.ClosedLost && !string.IsNullOrWhiteSpace(deal.LostReason)
                ? $"Lost reason: {deal.LostReason}"
                : null;
            db.Activities.Add(ActivityFactory.System(currentUser, now, ActivityKind.StageChange, subject, deal.CompanyId, dealId: deal.Id, body: body));
            await db.SaveChangesAsync(cancellationToken);
        }

        return await sender.SendAsync(new GetDealQuery(deal.Id), cancellationToken);
    }
}

internal sealed class DeleteDealCommandHandler(IAppDbContext db) : IRequestHandler<DeleteDealCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteDealCommand request, CancellationToken cancellationToken)
    {
        var deal = await db.Deals.SingleOrDefaultAsync(d => d.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Deal", request.Id);
        if (deal.Stage == DealStage.ClosedWon)
        {
            throw new BusinessRuleException("deal_won", "Won deals can't be deleted; they anchor revenue history.");
        }

        db.Deals.Remove(deal);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

internal static class DealMapping
{
    public static async Task ValidateReferencesAsync(DealInput input, CrmGuards guards, CancellationToken ct)
    {
        await guards.EnsureCompanyExistsAsync(input.CompanyId, ct);
        if (input.PrimaryContactId is { } contactId)
        {
            await guards.EnsureContactAsync(contactId, input.CompanyId, ct);
        }

        await guards.EnsureStaffUserAsync(input.OwnerId, "Owner", ct);
    }

    public static void Apply(Deal deal, DealInput input)
    {
        deal.Name = input.Name.Trim();
        deal.CompanyId = input.CompanyId;
        deal.PrimaryContactId = input.PrimaryContactId;
        deal.OwnerId = input.OwnerId;
        deal.Amount = decimal.Round(input.Amount, 2);
        deal.Currency = input.Currency ?? deal.Currency;
        deal.CloseDate = input.CloseDate;
        deal.Description = CompanyMapping.Clean(input.Description);
    }
}

internal static class ActivityFactory
{
    public static ActivityLog System(
        ICurrentUser actor,
        DateTimeOffset now,
        ActivityKind kind,
        string subject,
        Guid? companyId,
        Guid? dealId = null,
        Guid? contactId = null,
        string? body = null) => new()
    {
        Kind = kind,
        Subject = subject,
        Body = body,
        CompanyId = companyId,
        DealId = dealId,
        ContactId = contactId,
        ActorId = actor.UserId,
        ActorName = actor.DisplayName ?? actor.Email ?? "System",
        OccurredAt = now,
    };
}
