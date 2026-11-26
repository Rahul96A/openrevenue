using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

public enum CompanySort
{
    Name,
    Recent,
    Pipeline,
}

public sealed record ListCompaniesQuery(string? Search, Guid? OwnerId, CompanySort Sort, int? Page, int? PageSize)
    : IRequest<PagedResult<CompanySummaryDto>>;

public sealed record GetCompanyQuery(Guid Id) : IRequest<CompanyDetailDto>;

public sealed record CreateCompanyCommand(CompanyInput Input) : IRequest<CompanyDetailDto>;

public sealed record UpdateCompanyCommand(Guid Id, CompanyInput Input) : IRequest<CompanyDetailDto>;

public sealed record DeleteCompanyCommand(Guid Id) : IRequest<bool>;

public sealed class CompanyInputValidator : AbstractValidator<CompanyInput>
{
    public CompanyInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Domain).MaximumLength(253)
            .Matches(@"^(?!-)[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)+$").When(x => !string.IsNullOrWhiteSpace(x.Domain))
            .WithMessage("Enter a domain like example.com (no protocol).");
        RuleFor(x => x.Industry).MaximumLength(100);
        RuleFor(x => x.EmployeeCount).GreaterThanOrEqualTo(0).LessThan(10_000_000);
        RuleFor(x => x.AnnualRevenue).GreaterThanOrEqualTo(0);
        RuleFor(x => x.Phone).MaximumLength(50);
        RuleFor(x => x.Website).MaximumLength(2048)
            .Must(w => Uri.TryCreate(w, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            .When(x => !string.IsNullOrWhiteSpace(x.Website))
            .WithMessage("Enter a full URL starting with https://.");
        RuleFor(x => x.City).MaximumLength(100);
        RuleFor(x => x.Region).MaximumLength(100);
        RuleFor(x => x.Country).Length(2).Matches("^[A-Za-z]{2}$").When(x => !string.IsNullOrWhiteSpace(x.Country))
            .WithMessage("Use a two-letter country code (e.g. US).");
        RuleFor(x => x.Description).MaximumLength(4000);
    }
}

public sealed class CreateCompanyCommandValidator : AbstractValidator<CreateCompanyCommand>
{
    public CreateCompanyCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new CompanyInputValidator());
}

public sealed class UpdateCompanyCommandValidator : AbstractValidator<UpdateCompanyCommand>
{
    public UpdateCompanyCommandValidator() => RuleFor(x => x.Input).NotNull().SetValidator(new CompanyInputValidator());
}

internal sealed class ListCompaniesQueryHandler(IAppDbContext db, IUserDirectory users)
    : IRequestHandler<ListCompaniesQuery, PagedResult<CompanySummaryDto>>
{
    public async Task<PagedResult<CompanySummaryDto>> HandleAsync(ListCompaniesQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Companies.AsNoTracking();

        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            query = query.Where(c =>
                c.Name.ToLower().Contains(term) ||
                (c.Domain != null && c.Domain.ToLower().Contains(term)) ||
                (c.Industry != null && c.Industry.ToLower().Contains(term)) ||
                (c.City != null && c.City.ToLower().Contains(term)));
        }

        if (request.OwnerId is { } ownerId)
        {
            query = query.Where(c => c.OwnerId == ownerId);
        }

        // Sort on the entity: EF can't translate ordering by members of a positional record after projection.
        query = request.Sort switch
        {
            CompanySort.Recent => query.OrderByDescending(c => c.CreatedAt).ThenBy(c => c.Name),
            CompanySort.Pipeline => query
                .OrderByDescending(c => c.Deals
                    .Where(d => d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost)
                    .Sum(d => (decimal?)d.Amount) ?? 0)
                .ThenBy(c => c.Name),
            _ => query.OrderBy(c => c.Name),
        };

        var projected = query.Select(c => new CompanySummaryDto(
            c.Id,
            c.Name,
            c.Domain,
            c.Industry,
            c.City,
            c.Country,
            c.OwnerId,
            null,
            c.Contacts.Count,
            c.Deals.Count(d => d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost),
            c.Deals.Where(d => d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost).Sum(d => (decimal?)d.Amount) ?? 0,
            c.CreatedAt));

        var result = await projected.ToPagedResultAsync(page, pageSize, cancellationToken);
        var owners = await users.ResolveAsync(result.Items.Select(i => i.OwnerId), cancellationToken);
        return result with { Items = result.Items.Select(i => i with { OwnerName = owners.NameOf(i.OwnerId) }).ToList() };
    }
}

internal sealed class GetCompanyQueryHandler(IAppDbContext db, IUserDirectory users, TimeProvider clock)
    : IRequestHandler<GetCompanyQuery, CompanyDetailDto>
{
    public async Task<CompanyDetailDto> HandleAsync(GetCompanyQuery request, CancellationToken cancellationToken)
    {
        var company = await db.Companies.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Company", request.Id);

        var contacts = await db.Contacts.AsNoTracking()
            .Where(c => c.CompanyId == company.Id)
            .OrderBy(c => c.LastName).ThenBy(c => c.FirstName)
            .Select(CrmProjections.ContactSummary)
            .ToListAsync(cancellationToken);

        var deals = await db.Deals.AsNoTracking()
            .Where(d => d.CompanyId == company.Id)
            .OrderBy(d => d.Stage == DealStage.ClosedWon || d.Stage == DealStage.ClosedLost)
            .ThenBy(d => d.CloseDate)
            .Select(CrmProjections.DealSummary(clock.Today()))
            .ToListAsync(cancellationToken);

        var owners = await users.ResolveAsync(
            contacts.Select(c => c.OwnerId).Concat(deals.Select(d => d.OwnerId)).Append(company.OwnerId), cancellationToken);

        return new CompanyDetailDto(
            company.Id, company.Name, company.Domain, company.Industry, company.EmployeeCount, company.AnnualRevenue,
            company.Phone, company.Website, company.City, company.Region, company.Country, company.Description,
            company.OwnerId, owners.NameOf(company.OwnerId), company.CreatedAt, company.UpdatedAt,
            contacts.WithOwners(owners), deals.WithOwners(owners));
    }
}

internal sealed class CreateCompanyCommandHandler(IAppDbContext db, CrmGuards guards, ICurrentUser currentUser, ISender sender)
    : IRequestHandler<CreateCompanyCommand, CompanyDetailDto>
{
    public async Task<CompanyDetailDto> HandleAsync(CreateCompanyCommand request, CancellationToken cancellationToken)
    {
        var ownerId = request.Input.OwnerId ?? currentUser.UserId;
        await guards.EnsureStaffUserAsync(ownerId, "Owner", cancellationToken);

        var company = new Company { Name = request.Input.Name.Trim() };
        CompanyMapping.Apply(company, request.Input with { OwnerId = ownerId });
        db.Companies.Add(company);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetCompanyQuery(company.Id), cancellationToken);
    }
}

internal sealed class UpdateCompanyCommandHandler(IAppDbContext db, CrmGuards guards, ISender sender)
    : IRequestHandler<UpdateCompanyCommand, CompanyDetailDto>
{
    public async Task<CompanyDetailDto> HandleAsync(UpdateCompanyCommand request, CancellationToken cancellationToken)
    {
        var company = await db.Companies.SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Company", request.Id);
        await guards.EnsureStaffUserAsync(request.Input.OwnerId, "Owner", cancellationToken);

        CompanyMapping.Apply(company, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return await sender.SendAsync(new GetCompanyQuery(company.Id), cancellationToken);
    }
}

internal sealed class DeleteCompanyCommandHandler(IAppDbContext db) : IRequestHandler<DeleteCompanyCommand, bool>
{
    public async Task<bool> HandleAsync(DeleteCompanyCommand request, CancellationToken cancellationToken)
    {
        var company = await db.Companies
                          .Include(c => c.Contacts)
                          .Include(c => c.Deals)
                          .SingleOrDefaultAsync(c => c.Id == request.Id, cancellationToken)
                      ?? throw new NotFoundException("Company", request.Id);

        if (company.Deals.Any(d => d.Stage == DealStage.ClosedWon))
        {
            throw new BusinessRuleException("company_has_won_deals", "Companies with won deals can't be deleted; they anchor revenue history.");
        }

        // Soft delete cascades to the company's contacts and deals so nothing is left orphaned.
        db.Deals.RemoveRange(company.Deals);
        db.Contacts.RemoveRange(company.Contacts);
        db.Companies.Remove(company);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

internal static class CompanyMapping
{
    public static void Apply(Company company, CompanyInput input)
    {
        company.Name = input.Name.Trim();
        company.Domain = Clean(input.Domain)?.ToLowerInvariant();
        company.Industry = Clean(input.Industry);
        company.EmployeeCount = input.EmployeeCount;
        company.AnnualRevenue = input.AnnualRevenue;
        company.Phone = Clean(input.Phone);
        company.Website = Clean(input.Website);
        company.City = Clean(input.City);
        company.Region = Clean(input.Region);
        company.Country = Clean(input.Country)?.ToUpperInvariant();
        company.Description = Clean(input.Description);
        company.OwnerId = input.OwnerId;
    }

    public static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
