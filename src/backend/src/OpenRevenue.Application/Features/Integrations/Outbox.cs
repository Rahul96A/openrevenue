using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;

namespace OpenRevenue.Application.Features.Integrations;

public sealed record OutboxEmailSummaryDto(Guid Id, string ToEmail, string? ToName, string Subject, DateTimeOffset CreatedAt);

public sealed record OutboxEmailDto(Guid Id, string ToEmail, string? ToName, string Subject, string HtmlBody, string TextBody, DateTimeOffset CreatedAt);

/// <summary>Latest captured emails of the current tenant (tenant filter applies), newest first.</summary>
public sealed record ListOutboxEmailsQuery(int Take = 50) : IRequest<IReadOnlyList<OutboxEmailSummaryDto>>;

public sealed record GetOutboxEmailQuery(Guid Id) : IRequest<OutboxEmailDto>;

internal sealed class OutboxHandlers(IAppDbContext db) :
    IRequestHandler<ListOutboxEmailsQuery, IReadOnlyList<OutboxEmailSummaryDto>>,
    IRequestHandler<GetOutboxEmailQuery, OutboxEmailDto>
{
    public async Task<IReadOnlyList<OutboxEmailSummaryDto>> HandleAsync(ListOutboxEmailsQuery request, CancellationToken cancellationToken) =>
        await db.OutboxEmails.AsNoTracking()
            .OrderByDescending(e => e.CreatedAt)
            .Take(Math.Clamp(request.Take, 1, 200))
            .Select(e => new OutboxEmailSummaryDto(e.Id, e.ToEmail, e.ToName, e.Subject, e.CreatedAt))
            .ToListAsync(cancellationToken);

    public async Task<OutboxEmailDto> HandleAsync(GetOutboxEmailQuery request, CancellationToken cancellationToken) =>
        await db.OutboxEmails.AsNoTracking()
            .Where(e => e.Id == request.Id)
            .Select(e => new OutboxEmailDto(e.Id, e.ToEmail, e.ToName, e.Subject, e.HtmlBody, e.TextBody, e.CreatedAt))
            .FirstOrDefaultAsync(cancellationToken)
        ?? throw new NotFoundException("Email", request.Id);
}
