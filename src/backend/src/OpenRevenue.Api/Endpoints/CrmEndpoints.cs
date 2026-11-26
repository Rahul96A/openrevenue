using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Endpoints;

public sealed record SetTaskCompletionRequest(bool Completed);

/// <summary>CRM endpoints. All require an internal (staff) user; data is scoped to the caller's tenant.</summary>
public static class CrmEndpoints
{
    public static IEndpointRouteBuilder MapCrmEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api").RequireAuthorization(Policies.Staff);

        MapCompanies(api.MapGroup("/companies").WithTags("Companies"));
        MapContacts(api.MapGroup("/contacts").WithTags("Contacts"));
        MapDeals(api.MapGroup("/deals").WithTags("Deals"));
        MapActivities(api);

        api.MapGet("/search", async Task<Ok<IReadOnlyList<SearchHit>>> (string q, int? limit, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GlobalSearchQuery(q, limit ?? 5), ct)))
            .WithTags("Search").WithName("GlobalSearch").WithSummary("Full-text search across companies, contacts, deals and notes")
            .ProducesValidationProblem();

        api.MapGet("/team", async Task<Ok<IReadOnlyList<UserSummary>>> (ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new ListTeamQuery(), ct)))
            .WithTags("Team").WithName("ListTeam").WithSummary("Internal users who can own records and tasks");

        api.MapGet("/crm/summary", async Task<Ok<CrmSummaryDto>> (ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetCrmSummaryQuery(), ct)))
            .WithTags("Dashboard").WithName("GetCrmSummary").WithSummary("Headline pipeline and task numbers for the home page");

        app.MapPost("/api/admin/reset-demo", async Task<Ok<DemoDataSummary>> (ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new ResetDemoCommand(), ct)))
            .RequireAuthorization(Policies.Admin)
            .WithTags("Admin").WithName("ResetDemo")
            .WithSummary("Re-seed the demo tenant's business data (users and settings are kept)")
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        return app;
    }

    private static void MapCompanies(RouteGroupBuilder group)
    {
        group.MapGet("/", async Task<Ok<PagedResult<CompanySummaryDto>>> (
                    string? search, Guid? ownerId, CompanySort? sort, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new ListCompaniesQuery(search, ownerId, sort ?? CompanySort.Name, page, pageSize), ct)))
            .WithName("ListCompanies");

        group.MapGet("/{id:guid}", async Task<Ok<CompanyDetailDto>> (Guid id, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetCompanyQuery(id), ct)))
            .WithName("GetCompany").ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", async Task<Created<CompanyDetailDto>> (CompanyInput input, ISender sender, CancellationToken ct) =>
            {
                var company = await sender.SendAsync(new CreateCompanyCommand(input), ct);
                return TypedResults.Created($"/api/companies/{company.Id}", company);
            })
            .WithName("CreateCompany").ProducesValidationProblem().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{id:guid}", async Task<Ok<CompanyDetailDto>> (Guid id, CompanyInput input, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new UpdateCompanyCommand(id, input), ct)))
            .WithName("UpdateCompany").ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.SendAsync(new DeleteCompanyCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteCompany").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static void MapContacts(RouteGroupBuilder group)
    {
        group.MapGet("/", async Task<Ok<PagedResult<ContactSummaryDto>>> (
                    string? search, Guid? companyId, Guid? ownerId, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new ListContactsQuery(search, companyId, ownerId, page, pageSize), ct)))
            .WithName("ListContacts");

        group.MapGet("/{id:guid}", async Task<Ok<ContactDetailDto>> (Guid id, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetContactQuery(id), ct)))
            .WithName("GetContact").ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", async Task<Created<ContactDetailDto>> (ContactInput input, ISender sender, CancellationToken ct) =>
            {
                var contact = await sender.SendAsync(new CreateContactCommand(input), ct);
                return TypedResults.Created($"/api/contacts/{contact.Contact.Id}", contact);
            })
            .WithName("CreateContact").ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPut("/{id:guid}", async Task<Ok<ContactDetailDto>> (Guid id, ContactInput input, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new UpdateContactCommand(id, input), ct)))
            .WithName("UpdateContact").ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.SendAsync(new DeleteContactCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteContact").ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static void MapDeals(RouteGroupBuilder group)
    {
        group.MapGet("/board", async Task<Ok<DealBoardDto>> (Guid? ownerId, string? search, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetDealBoardQuery(ownerId, search), ct)))
            .WithName("GetDealBoard").WithSummary("Pipeline grouped by stage (closed deals from the last 90 days)");

        group.MapGet("/{id:guid}", async Task<Ok<DealDetailDto>> (Guid id, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetDealQuery(id), ct)))
            .WithName("GetDeal").ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/", async Task<Created<DealDetailDto>> (DealInput input, ISender sender, CancellationToken ct) =>
            {
                var deal = await sender.SendAsync(new CreateDealCommand(input), ct);
                return TypedResults.Created($"/api/deals/{deal.Deal.Id}", deal);
            })
            .WithName("CreateDeal").ProducesValidationProblem().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPut("/{id:guid}", async Task<Ok<DealDetailDto>> (Guid id, DealInput input, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new UpdateDealCommand(id, input), ct)))
            .WithName("UpdateDeal").ProducesValidationProblem().ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapPost("/{id:guid}/move", async Task<Ok<DealDetailDto>> (Guid id, MoveDealRequest move, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new MoveDealCommand(id, move), ct)))
            .WithName("MoveDeal").WithSummary("Move a deal to another pipeline stage (logs a stage change)")
            .ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.SendAsync(new DeleteDealCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteDeal").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static void MapActivities(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/activities").WithTags("Activities");

        group.MapGet("/", async Task<Ok<IReadOnlyList<ActivityDto>>> (
                    Guid? companyId, Guid? contactId, Guid? dealId, int? take, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetTimelineQuery(companyId, contactId, dealId, take ?? 50), ct)))
            .WithName("GetTimeline").WithSummary("Timeline for one company, contact or deal").ProducesValidationProblem();

        group.MapPost("/", async Task<Created<ActivityDto>> (ActivityInput input, ISender sender, CancellationToken ct) =>
            {
                var activity = await sender.SendAsync(new CreateActivityCommand(input), ct);
                return TypedResults.Created($"/api/activities/{activity.Id}", activity);
            })
            .WithName("CreateActivity").WithSummary("Log a note, call, email, meeting or task").ProducesValidationProblem();

        group.MapPut("/{id:guid}/completion", async Task<Ok<ActivityDto>> (Guid id, SetTaskCompletionRequest body, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new SetTaskCompletedCommand(id, body.Completed), ct)))
            .WithName("SetTaskCompletion").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender sender, CancellationToken ct) =>
            {
                await sender.SendAsync(new DeleteActivityCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteActivity").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        api.MapGet("/tasks/mine", async Task<Ok<IReadOnlyList<ActivityDto>>> (bool? includeCompleted, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new ListMyTasksQuery(includeCompleted ?? false), ct)))
            .WithTags("Activities").WithName("ListMyTasks").WithSummary("Tasks assigned to the signed-in user");
    }
}
