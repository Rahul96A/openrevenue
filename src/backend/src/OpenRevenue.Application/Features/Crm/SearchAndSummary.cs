using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

public sealed record GlobalSearchQuery(string Q, int PerTypeLimit = 5) : IRequest<IReadOnlyList<SearchHit>>;

public sealed class GlobalSearchQueryValidator : AbstractValidator<GlobalSearchQuery>
{
    public GlobalSearchQueryValidator()
    {
        RuleFor(x => x.Q).NotEmpty().MaximumLength(100);
        RuleFor(x => x.PerTypeLimit).InclusiveBetween(1, 20);
    }
}

internal sealed class GlobalSearchQueryHandler(ISearchService search) : IRequestHandler<GlobalSearchQuery, IReadOnlyList<SearchHit>>
{
    public Task<IReadOnlyList<SearchHit>> HandleAsync(GlobalSearchQuery request, CancellationToken cancellationToken) =>
        search.SearchAsync(request.Q, request.PerTypeLimit, cancellationToken);
}

public sealed record ListTeamQuery : IRequest<IReadOnlyList<UserSummary>>;

internal sealed class ListTeamQueryHandler(IUserDirectory users) : IRequestHandler<ListTeamQuery, IReadOnlyList<UserSummary>>
{
    public Task<IReadOnlyList<UserSummary>> HandleAsync(ListTeamQuery request, CancellationToken cancellationToken) =>
        users.ListStaffAsync(cancellationToken);
}

/// <summary>Headline CRM numbers for the home page. Full revenue reporting arrives in Phase 6.</summary>
public sealed record GetCrmSummaryQuery : IRequest<CrmSummaryDto>;

internal sealed class GetCrmSummaryQueryHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IRequestHandler<GetCrmSummaryQuery, CrmSummaryDto>
{
    public async Task<CrmSummaryDto> HandleAsync(GetCrmSummaryQuery request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var quarterStart = new DateTimeOffset(now.Year, ((now.Month - 1) / 3 * 3) + 1, 1, 0, 0, 0, TimeSpan.Zero);
        var since90 = now.AddDays(-90);

        var open = await db.Deals
            .Where(d => d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Amount = g.Sum(d => d.Amount), Weighted = g.Sum(d => d.Amount * d.Probability / 100m) })
            .SingleOrDefaultAsync(cancellationToken);

        var wonQuarter = await db.Deals
            .Where(d => d.Stage == DealStage.ClosedWon && d.ClosedAt >= quarterStart)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Amount = g.Sum(d => d.Amount) })
            .SingleOrDefaultAsync(cancellationToken);

        var closed90 = await db.Deals
            .Where(d => (d.Stage == DealStage.ClosedWon || d.Stage == DealStage.ClosedLost) && d.ClosedAt >= since90)
            .GroupBy(d => d.Stage)
            .Select(g => new { Stage = g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);
        var won90 = closed90.Where(c => c.Stage == DealStage.ClosedWon).Sum(c => c.Count);
        var total90 = closed90.Sum(c => c.Count);

        var userId = currentUser.UserId;
        var myTasks = db.Activities.Where(a => a.Kind == ActivityKind.Task && a.AssigneeId == userId && a.CompletedAt == null);
        var myOpen = await myTasks.CountAsync(cancellationToken);
        var myOverdue = await myTasks.CountAsync(a => a.DueAt != null && a.DueAt < now, cancellationToken);

        var currency = await db.Tenants.Select(t => t.DefaultCurrency).FirstOrDefaultAsync(cancellationToken) ?? Currencies.Usd;

        return new CrmSummaryDto(
            currency,
            open?.Count ?? 0,
            open?.Amount ?? 0,
            decimal.Round(open?.Weighted ?? 0, 2),
            wonQuarter?.Count ?? 0,
            wonQuarter?.Amount ?? 0,
            total90 == 0 ? 0 : decimal.Round((decimal)won90 / total90, 4),
            myOpen,
            myOverdue);
    }
}

public sealed record ResetDemoCommand : IRequest<DemoDataSummary>;

internal sealed class ResetDemoCommandHandler(IDemoDataService demo) : IRequestHandler<ResetDemoCommand, DemoDataSummary>
{
    public Task<DemoDataSummary> HandleAsync(ResetDemoCommand request, CancellationToken cancellationToken) =>
        demo.ResetAsync(cancellationToken);
}
