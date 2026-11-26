using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

public sealed record ListContactsQuery(string? Search, Guid? CompanyId, Guid? OwnerId, int? Page, int? PageSize)
    : IRequest<PagedResult<ContactSummaryDto>>;

public sealed record GetContactQuery(Guid Id) : IRequest<ContactDetailDto>;

public sealed record CreateContactCommand(ContactInput Input) : IRequest<ContactDetailDto>;

public sealed record UpdateContactCommand(Guid Id, ContactInput Input) : IRequest<ContactDetailDto>;

public sealed record DeleteContactCommand(Guid Id) : IRequest<bool>;

public sealed class ContactInputValidator : AbstractValidator<ContactInput>
{
    public ContactInputValidator()
    {
        RuleFor(x => x.FirstName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.LastName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Email).EmailAddress().MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.Email));
        RuleFor(x => x.Phone).MaximumLength(50);
        RuleFor(x => x.JobTitle).MaximumLength(150);
    }
}

public sealed class CreateContactCommandValidator : AbstractValidator<CreateContactCommand>
{
    public CreateContactCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new ContactInputValidator());
}

public sealed class UpdateContactCommandValidator : AbstractValidator<UpdateContactCommand>
{
    public UpdateContactCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new ContactInputValidator());
}

internal sealed class ListContactsQueryHandler(IAppDbContext db, IUserDirectory users)
    : IRequestHandler<ListContactsQuery, PagedResult<ContactSummaryDto>>
{
    public async Task<PagedResult<ContactSummaryDto>> HandleAsync(ListContactsQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Contacts.AsNoTracking();

        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            query = query.Where(c =>
                (c.FirstName + " " + c.LastName).ToLower().Contains(term) ||
                (c.Email != null && c.Email.ToLower().Contains(term)) ||
                (c.JobTitle != null && c.JobTitle.ToLower().Contains(term)) ||
                (c.Company != null && c.Company.Name.ToLower().Contains(term)));
        }

        if (request.CompanyId is { } companyId)
        {
            query = query.Where(c => c.CompanyId == companyId);
        }

        if (request.OwnerId is { } ownerId)
        {
            query = query.Where(c => c.OwnerId == ownerId);
        }

        var result = await query
            .OrderBy(c => c.LastName).ThenBy(c => c.FirstName)
            .Select(CrmProjections.ContactSummary)
            .ToPagedResultAsync(page, pageSize, cancellationToken);

        var owners = await users.ResolveAsync(result.Items.Select(i => i.OwnerId), cancellationToken);
        return result with { Items = result.Items.WithOwners(owners) };
    }
}

internal sealed class GetContactQueryHandler(IAppDbContext db, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<GetContactQuery, ContactDetailDto>
{
    public async Task<ContactDetailDto> HandleAsync(GetContactQuery request, CancellationToken cancellationToken)
    {
        var contact = await db.Contacts.AsNoTracking()
                          .Where(c => c.Id == request.Id)
                          .Select(CrmProjections.ContactSummary)
                          .SingleOrDefaultAsync(cancellationToken)
                      ?? throw new NotFoundException("Contact", request.Id);
        var updatedAt = await db.Contacts.Where(c => c.Id == request.Id).Select(c => c.UpdatedAt).SingleAsync(cancellationToken);

        var deals = await db.Deals.AsNoTracking()
            .Where(d => d.PrimaryContactId == request.Id)
            .OrderBy(d => d.Stage == DealStage.ClosedWon || d.Stage == DealStage.ClosedLost)
            .ThenBy(d => d.CloseDate)
            .Select(CrmProjections.DealSummary(clock.Today()))
            .ToListAsync(cancellationToken);

        var owners = await users.ResolveAsync(deals.Select(d => d.OwnerId).Append(contact.OwnerId), cancellationToken);
        return new ContactDetailDto(contact with { OwnerName = owners.NameOf(contact.OwnerId) }, deals.WithOwners(owners), updatedAt);
    }
}

internal sealed class CreateContactCommandHandler(IAppDbContext db, CrmGuards guards, ICurrentUser currentUser, ISender sender)
    : IRequestHandler<CreateContactCommand, ContactDetailDto>
{
    public async Task<ContactDetailDto> HandleAsync(CreateContactCommand request, CancellationToken cancellationToken)
    {
        var input = request.Input with { OwnerId = request.Input.OwnerId ?? currentUser.UserId };
        await ContactMapping.ValidateReferencesAsync(input, guards, cancellationToken);

        var contact = new Contact { FirstName = input.FirstName.Trim(), LastName = input.LastName.Trim() };
        ContactMapping.Apply(contact, input);
        db.Contacts.Add(contact);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetContactQuery(contact.Id), cancellationToken);
    }
}

internal sealed class UpdateContactCommandHandler(IAppDbContext db, CrmGuards guards, ISender sender)
    : IRequestHandler<UpdateContactCommand, ContactDetailDto>
{
    public async Task<ContactDetailDto> HandleAsync(UpdateContactCommand request, CancellationToken cancellationToken)
    {
        var contact = await db.Contacts.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Contact", request.Id);
        await ContactMapping.ValidateReferencesAsync(request.Input, guards, cancellationToken);

        ContactMapping.Apply(contact, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetContactQuery(contact.Id), cancellationToken);
    }
}

internal sealed class DeleteContactCommandHandler(IAppDbContext db) : IRequestHandler<DeleteContactCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteContactCommand request, CancellationToken cancellationToken)
    {
        var contact = await db.Contacts.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Contact", request.Id);

        // Unlink from deals rather than blocking the delete.
        await foreach (var deal in db.Deals.Where(d => d.PrimaryContactId == contact.Id).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            deal.PrimaryContactId = null;
        }

        db.Contacts.Remove(contact);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

internal static class ContactMapping
{
    public static async Task ValidateReferencesAsync(ContactInput input, CrmGuards guards, CancellationToken ct)
    {
        if (input.CompanyId is { } companyId)
        {
            await guards.EnsureCompanyExistsAsync(companyId, ct);
        }

        await guards.EnsureStaffUserAsync(input.OwnerId, "Owner", ct);
    }

    public static void Apply(Contact contact, ContactInput input)
    {
        contact.FirstName = input.FirstName.Trim();
        contact.LastName = input.LastName.Trim();
        contact.Email = CompanyMapping.Clean(input.Email)?.ToLowerInvariant();
        contact.Phone = CompanyMapping.Clean(input.Phone);
        contact.JobTitle = CompanyMapping.Clean(input.JobTitle);
        contact.CompanyId = input.CompanyId;
        contact.OwnerId = input.OwnerId;
    }
}
