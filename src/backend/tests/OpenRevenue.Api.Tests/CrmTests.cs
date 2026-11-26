using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Tenants;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class CrmTests(ApiFactory factory)
{
    private const string Rep = "sam.rivera@northwind.test";

    [Fact]
    public async Task Seed_produces_the_documented_demo_shape()
    {
        var client = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);

        var board = await client.GetJsonAsync<DealBoardDto>("/api/deals/board");
        var acme = await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?search=acme");

        Assert.NotNull(board);
        Assert.Equal(DealStages.Ordered.Count, board.Columns.Count);
        Assert.All(board.Columns.Where(c => !c.Stage.IsClosed()), c => Assert.True(c.Count > 0, $"{c.Stage} is empty"));
        Assert.Contains(acme!.Items, c => c.Name == "Acme Corporation" && c.ContactCount >= 2 && c.OpenDealCount >= 1);

        var byPipeline = await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?sort=Pipeline&pageSize=10");
        Assert.Equal(byPipeline!.Items.OrderByDescending(c => c.OpenPipelineAmount).Select(c => c.Id), byPipeline.Items.Select(c => c.Id));
        var recent = await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?sort=Recent&page=2&pageSize=5");
        Assert.Equal(2, recent!.Page);
        Assert.Equal(5, recent.Items.Count);
    }

    [Fact]
    public async Task Company_contact_deal_lifecycle_logs_stage_changes()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Rep);

        var company = await (await client.PostJsonAsync("/api/companies",
                new CompanyInput("Lifecycle Labs", "lifecycle.example", "Software", 42, null, null, null, "Denver", null, "us", null, null)))
            .ReadJsonAsync<CompanyDetailDto>();
        Assert.Equal("US", company.Country);
        Assert.NotNull(company.OwnerId); // defaults to the creator

        var contact = await (await client.PostJsonAsync("/api/contacts",
                new ContactInput("Pat", "Example", "PAT@lifecycle.example", null, "CFO", company.Id, null)))
            .ReadJsonAsync<ContactDetailDto>();
        Assert.Equal("pat@lifecycle.example", contact.Contact.Email);

        var deal = await (await client.PostJsonAsync("/api/deals",
                new DealInput("Lifecycle Labs — Platform", company.Id, contact.Contact.Id, null, 12_500m, null, null, null, null)))
            .ReadJsonAsync<DealDetailDto>();
        Assert.Equal(DealStage.Qualification, deal.Deal.Stage);
        Assert.Equal("USD", deal.Deal.Currency);

        var moved = await (await client.PostJsonAsync($"/api/deals/{deal.Deal.Id}/move", new MoveDealRequest(DealStage.Proposal, null)))
            .ReadJsonAsync<DealDetailDto>();
        Assert.Equal(DealStage.Proposal, moved.Deal.Stage);
        Assert.Equal(50, moved.Deal.Probability);

        var lost = await (await client.PostJsonAsync($"/api/deals/{deal.Deal.Id}/move", new MoveDealRequest(DealStage.ClosedLost, "Went with spreadsheets")))
            .ReadJsonAsync<DealDetailDto>();
        Assert.NotNull(lost.ClosedAt);
        Assert.Equal("Went with spreadsheets", lost.LostReason);

        // Deal timeline and the company roll-up both show the audit trail.
        var dealTimeline = await client.GetJsonAsync<List<ActivityDto>>($"/api/activities?dealId={deal.Deal.Id}");
        Assert.Contains(dealTimeline!, a => a.Kind == ActivityKind.StageChange && a.Subject.Contains("Qualification → Proposal"));
        Assert.Contains(dealTimeline!, a => a.Kind == ActivityKind.StageChange && a.Body == "Lost reason: Went with spreadsheets");

        var note = await (await client.PostJsonAsync("/api/activities",
                new ActivityInput(ActivityKind.Note, "Pricing feedback", "Asked about annual prepay", null, null, deal.Deal.Id, null, null, null)))
            .ReadJsonAsync<ActivityDto>();
        Assert.Equal(company.Id, note.CompanyId); // derived from the deal
        Assert.Equal("Sam Rivera", note.ActorName);

        var companyTimeline = await client.GetJsonAsync<List<ActivityDto>>($"/api/activities?companyId={company.Id}");
        Assert.Contains(companyTimeline!, a => a.Id == note.Id && a.DealName == "Lifecycle Labs — Platform");

        // Deleting the company cascades soft deletes.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/companies/{company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/deals/{deal.Deal.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/contacts/{contact.Contact.Id}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_and_cross_company_contacts_are_rejected()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Rep);

        var invalid = await client.PostJsonAsync("/api/companies",
            new CompanyInput("", "https://bad domain", null, -1, null, null, "not-a-url", null, null, "USA", null, null));
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var body = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("input.Name", body);
        Assert.Contains("input.Domain", body);

        var acme = (await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?search=acme"))!.Items.Single();
        var globex = (await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?search=globex"))!.Items.Single();
        var globexContact = (await client.GetJsonAsync<PagedResult<ContactSummaryDto>>($"/api/contacts?companyId={globex.Id}"))!.Items.First();

        var mismatch = await client.PostJsonAsync("/api/deals",
            new DealInput("Wrong contact", acme.Id, globexContact.Id, null, 1000m, null, null, null, null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mismatch.StatusCode);
        Assert.Contains("contact_company_mismatch", await mismatch.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Full_text_search_finds_records_by_prefix()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Rep);

        var hits = await client.GetJsonAsync<List<SearchHit>>("/api/search?q=acm");
        Assert.Contains(hits!, h => h.Type == SearchResultType.Company && h.Title == "Acme Corporation");

        var people = await client.GetJsonAsync<List<SearchHit>>("/api/search?q=riley%20che");
        Assert.Contains(people!, h => h.Type == SearchResultType.Contact && h.Title == "Riley Chen");

        var notes = await client.GetJsonAsync<List<SearchHit>>("/api/search?q=consolidating");
        Assert.Contains(notes!, h => h.Type == SearchResultType.Note && h.TargetType == SearchResultType.Company);

        Assert.Empty((await client.GetJsonAsync<List<SearchHit>>("/api/search?q=%26%7C!"))!);
    }

    [Fact]
    public async Task Records_of_another_tenant_are_invisible()
    {
        // Arrange: a second tenant with its own company, written directly through the DbContext.
        Guid foreignCompanyId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tenants = scope.ServiceProvider.GetRequiredService<ITenantContext>();
            var other = new Tenant { Name = "Other Co", Slug = $"other-{Guid.NewGuid():N}"[..20] };
            db.Tenants.Add(other);
            await db.SaveChangesAsync();
            using (tenants.UseTenant(other.Id))
            {
                var company = new Company { Name = "Zebracorn Secret Holdings" };
                db.Companies.Add(company);
                await db.SaveChangesAsync();
                foreignCompanyId = company.Id;
            }
        }

        var client = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/companies/{foreignCompanyId}")).StatusCode);
        Assert.Empty((await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?search=zebracorn"))!.Items);
        Assert.Empty((await client.GetJsonAsync<List<SearchHit>>("/api/search?q=zebracorn"))!);
        var crossTenantContact = await client.PostJsonAsync("/api/contacts",
            new ContactInput("Eve", "Intruder", null, null, null, foreignCompanyId, null));
        Assert.Equal(HttpStatusCode.NotFound, crossTenantContact.StatusCode);
    }

    [Fact]
    public async Task Customers_cannot_use_the_crm_and_only_admins_can_reset()
    {
        var customer = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/companies")).StatusCode);

        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Equal(HttpStatusCode.Forbidden, (await rep.PostAsync("/api/admin/reset-demo", null)).StatusCode);
    }

    [Fact]
    public async Task Tasks_can_be_listed_and_completed()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Rep);

        var tasks = await client.GetJsonAsync<List<ActivityDto>>("/api/tasks/mine");
        Assert.NotEmpty(tasks!);
        Assert.All(tasks!, t => Assert.Null(t.CompletedAt));

        var done = await (await client.PutJsonAsync($"/api/activities/{tasks![0].Id}/completion", new { completed = true }))
            .ReadJsonAsync<ActivityDto>();
        Assert.NotNull(done.CompletedAt);
        Assert.DoesNotContain((await client.GetJsonAsync<List<ActivityDto>>("/api/tasks/mine"))!, t => t.Id == done.Id);

        var summary = await client.GetJsonAsync<CrmSummaryDto>("/api/crm/summary");
        Assert.True(summary!.OpenDealCount > 0);
        Assert.True(summary.OpenPipelineAmount > 0);
        Assert.InRange(summary.WinRateLast90Days, 0m, 1m);
    }

    [Fact]
    public async Task Admin_can_reset_the_demo_tenant_to_the_seed()
    {
        var client = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        await client.PostJsonAsync("/api/companies",
            new CompanyInput("Temporary Co", null, null, null, null, null, null, null, null, null, null, null));

        var summary = await (await client.PostAsync("/api/admin/reset-demo", null)).ReadJsonAsync<DemoDataSummary>();

        Assert.Equal(DemoCrmSeeder.CompanyCount, summary.Companies);
        Assert.Equal(DemoCrmSeeder.ContactCount, summary.Contacts);
        Assert.Equal(DemoCrmSeeder.DealCount, summary.Deals);
        var companies = await client.GetJsonAsync<PagedResult<CompanySummaryDto>>("/api/companies?pageSize=100");
        Assert.Equal(DemoCrmSeeder.CompanyCount, companies!.TotalCount);
        Assert.DoesNotContain(companies.Items, c => c.Name == "Temporary Co");
    }
}
