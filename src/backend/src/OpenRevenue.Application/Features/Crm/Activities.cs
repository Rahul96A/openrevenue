using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

/// <summary>Timeline for exactly one record. Company timelines include entries logged on its deals and contacts.</summary>
public sealed record GetTimelineQuery(Guid? CompanyId, Guid? ContactId, Guid? DealId, int Take = 50) : IRequest<IReadOnlyList<ActivityDto>>;

public sealed record ListMyTasksQuery(bool IncludeCompleted = false) : IRequest<IReadOnlyList<ActivityDto>>;

public sealed record CreateActivityCommand(ActivityInput Input) : IRequest<ActivityDto>;

public sealed record SetTaskCompletedCommand(Guid Id, bool Completed) : IRequest<ActivityDto>;

public sealed record DeleteActivityCommand(Guid Id) : IRequest<bool>;

public sealed class GetTimelineQueryValidator : AbstractValidator<GetTimelineQuery>
{
    public GetTimelineQueryValidator()
    {
        RuleFor(x => x)
            .Must(x => new[] { x.CompanyId, x.ContactId, x.DealId }.Count(id => id is not null) == 1)
            .WithName("target")
            .WithMessage("Specify exactly one of companyId, contactId or dealId.");
        RuleFor(x => x.Take).InclusiveBetween(1, 200);
    }
}

public sealed class CreateActivityCommandValidator : AbstractValidator<CreateActivityCommand>
{
    public CreateActivityCommandValidator()
    {
        RuleFor(x => x.Input.Kind)
            .Must(ActivityLog.IsUserLoggable)
            .WithMessage("Only notes, calls, emails, meetings and tasks can be logged manually.");
        RuleFor(x => x.Input.Subject).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Input.Body).MaximumLength(8000);
        RuleFor(x => x.Input)
            .Must(i => i.CompanyId is not null || i.ContactId is not null || i.DealId is not null)
            .WithName("target")
            .WithMessage("Link the activity to a company, contact or deal.");
        RuleFor(x => x.Input.DueAt).Null().When(x => x.Input.Kind != ActivityKind.Task)
            .WithMessage("Only tasks have a due date.");
    }
}

internal sealed class GetTimelineQueryHandler(IAppDbContext db, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<GetTimelineQuery, IReadOnlyList<ActivityDto>>
{
    public async Task<IReadOnlyList<ActivityDto>> HandleAsync(GetTimelineQuery request, CancellationToken cancellationToken)
    {
        var query = db.Activities.AsNoTracking();
        query = request switch
        {
            { DealId: { } dealId } => query.Where(a => a.DealId == dealId),
            { ContactId: { } contactId } => query.Where(a => a.ContactId == contactId),
            { CompanyId: { } companyId } => query.Where(a => a.CompanyId == companyId),
            _ => query.Where(_ => false),
        };

        // Open tasks float to the top; everything else is newest first.
        var rows = await ActivityQueries.Project(db, query
                .OrderByDescending(a => a.Kind == ActivityKind.Task && a.CompletedAt == null)
                .ThenByDescending(a => a.OccurredAt)
                .Take(request.Take), clock.GetUtcNow())
            .ToListAsync(cancellationToken);

        return await ActivityQueries.WithAssigneesAsync(rows, users, cancellationToken);
    }
}

internal sealed class ListMyTasksQueryHandler(IAppDbContext db, ICurrentUser currentUser, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<ListMyTasksQuery, IReadOnlyList<ActivityDto>>
{
    public async Task<IReadOnlyList<ActivityDto>> HandleAsync(ListMyTasksQuery request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId ?? throw new UnauthorizedException("Not signed in.");
        var query = db.Activities.AsNoTracking().Where(a => a.Kind == ActivityKind.Task && a.AssigneeId == userId);
        if (!request.IncludeCompleted)
        {
            query = query.Where(a => a.CompletedAt == null);
        }

        var rows = await ActivityQueries.Project(db, query
                .OrderBy(a => a.CompletedAt != null)
                .ThenBy(a => a.DueAt == null)
                .ThenBy(a => a.DueAt)
                .Take(100), clock.GetUtcNow())
            .ToListAsync(cancellationToken);

        return await ActivityQueries.WithAssigneesAsync(rows, users, cancellationToken);
    }
}

internal sealed class CreateActivityCommandHandler(
    IAppDbContext db, CrmGuards guards, ICurrentUser currentUser, TimeProvider clock, IUserDirectory users)
    : IRequestHandler<CreateActivityCommand, ActivityDto>
{
    public async Task<ActivityDto> HandleAsync(CreateActivityCommand request, CancellationToken cancellationToken)
    {
        var input = request.Input;
        var companyId = input.CompanyId;

        // Derive the company from the deal/contact so company timelines roll everything up.
        if (input.DealId is { } dealId)
        {
            companyId = await guards.GetDealCompanyIdAsync(dealId, cancellationToken);
        }
        else if (input.ContactId is { } contactId)
        {
            companyId = await guards.EnsureContactAsync(contactId, null, cancellationToken) ?? companyId;
        }

        if (companyId is { } cid && input.DealId is null && input.ContactId is null)
        {
            await guards.EnsureCompanyExistsAsync(cid, cancellationToken);
        }

        var assigneeId = input.Kind == ActivityKind.Task ? input.AssigneeId ?? currentUser.UserId : null;
        await guards.EnsureStaffUserAsync(assigneeId, "Assignee", cancellationToken);

        var now = clock.GetUtcNow();
        var activity = new ActivityLog
        {
            Kind = input.Kind,
            Subject = input.Subject.Trim(),
            Body = CompanyMapping.Clean(input.Body),
            CompanyId = companyId,
            ContactId = input.ContactId,
            DealId = input.DealId,
            ActorId = currentUser.UserId,
            ActorName = currentUser.DisplayName ?? currentUser.Email ?? "Unknown",
            OccurredAt = input.OccurredAt is { } at && at <= now ? at : now,
            AssigneeId = assigneeId,
            DueAt = input.Kind == ActivityKind.Task ? input.DueAt : null,
        };

        db.Activities.Add(activity);
        await db.SaveChangesAsync(cancellationToken);
        return await ActivityQueries.LoadAsync(db, users, activity.Id, now, cancellationToken);
    }
}

internal sealed class SetTaskCompletedCommandHandler(IAppDbContext db, TimeProvider clock, IUserDirectory users)
    : IRequestHandler<SetTaskCompletedCommand, ActivityDto>
{
    public async Task<ActivityDto> HandleAsync(SetTaskCompletedCommand request, CancellationToken cancellationToken)
    {
        var task = await db.Activities.SingleOrDefaultAsync(a => a.Id == request.Id, cancellationToken)
                   ?? throw new NotFoundException("Task", request.Id);
        if (task.Kind != ActivityKind.Task)
        {
            throw new BusinessRuleException("not_a_task", "Only tasks can be completed.");
        }

        var now = clock.GetUtcNow();
        task.CompletedAt = request.Completed ? task.CompletedAt ?? now : null;
        await db.SaveChangesAsync(cancellationToken);
        return await ActivityQueries.LoadAsync(db, users, task.Id, now, cancellationToken);
    }
}

internal sealed class DeleteActivityCommandHandler(IAppDbContext db, ICurrentUser currentUser) : IRequestHandler<DeleteActivityCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteActivityCommand request, CancellationToken cancellationToken)
    {
        var activity = await db.Activities.SingleOrDefaultAsync(a => a.Id == request.Id, cancellationToken)
                       ?? throw new NotFoundException("Activity", request.Id);

        if (!ActivityLog.IsUserLoggable(activity.Kind))
        {
            throw new BusinessRuleException("system_activity", "System and AI entries are part of the audit trail and can't be deleted.");
        }

        if (activity.ActorId != currentUser.UserId && !currentUser.IsInRole(Domain.Identity.Roles.Admin))
        {
            throw new ForbiddenException("Only the author or an admin can delete this entry.");
        }

        db.Activities.Remove(activity);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

internal static class ActivityQueries
{
    public static IQueryable<ActivityDto> Project(IAppDbContext db, IQueryable<ActivityLog> query, DateTimeOffset now) =>
        query.Select(a => new ActivityDto(
            a.Id,
            a.Kind,
            a.Subject,
            a.Body,
            a.CompanyId,
            db.Companies.Where(c => c.Id == a.CompanyId).Select(c => c.Name).FirstOrDefault(),
            a.ContactId,
            db.Contacts.Where(c => c.Id == a.ContactId).Select(c => c.FirstName + " " + c.LastName).FirstOrDefault(),
            a.DealId,
            db.Deals.Where(d => d.Id == a.DealId).Select(d => d.Name).FirstOrDefault(),
            a.ActorName,
            a.OccurredAt,
            a.AssigneeId,
            null,
            a.DueAt,
            a.CompletedAt,
            a.Kind == ActivityKind.Task && a.CompletedAt == null && a.DueAt != null && a.DueAt < now));

    public static async Task<IReadOnlyList<ActivityDto>> WithAssigneesAsync(
        List<ActivityDto> rows, IUserDirectory users, CancellationToken ct)
    {
        var map = await users.ResolveAsync(rows.Select(r => r.AssigneeId), ct);
        return rows.Select(r => r with { AssigneeName = map.NameOf(r.AssigneeId) }).ToList();
    }

    public static async Task<ActivityDto> LoadAsync(IAppDbContext db, IUserDirectory users, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        var row = await Project(db, db.Activities.AsNoTracking().Where(a => a.Id == id), now).SingleAsync(ct);
        return (await WithAssigneesAsync([row], users, ct))[0];
    }
}
