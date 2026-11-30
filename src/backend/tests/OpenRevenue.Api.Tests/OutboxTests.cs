using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Api.Endpoints;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Infrastructure.Outbound;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class OutboxTests(ApiFactory factory)
{
    [Fact]
    public async Task Outbox_sender_captures_emails_per_tenant_and_staff_can_read_them()
    {
        var subject = $"Outbox check {Guid.NewGuid():N}";
        var portalSubject = $"Portal link {Guid.NewGuid():N}";
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<OutboxEmailSender>();
            using (scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(DemoTenant.Id))
            {
                Assert.True(await sender.SendAsync(new EmailMessage("buyer@acme.test", "Acme Buyer", subject, "<p><a href=\"http://app.test/q/x\">View</a></p>", "View"), CancellationToken.None));
            }
        }

        // Anonymous flows (magic links) have no tenant in context: the recipient's account decides.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var sender = scope.ServiceProvider.GetRequiredService<OutboxEmailSender>();
            Assert.True(await sender.SendAsync(new EmailMessage(ApiFactory.AdminEmail, null, portalSubject, "<p>Sign in</p>", "Sign in"), CancellationToken.None));
            Assert.False(await sender.SendAsync(new EmailMessage("nobody@nowhere.test", null, "Dropped", "<p>x</p>", "x"), CancellationToken.None));
        }

        var rep = await factory.CreateAuthenticatedClientAsync("sam.rivera@northwind.test");
        var list = await rep.GetJsonAsync<OutboxListDto>("/api/outbox");
        Assert.NotNull(list);
        Assert.False(list.Enabled); // the test host delivers through its capturing sender, not the outbox
        var captured = Assert.Single(list.Emails, e => e.Subject == subject);
        Assert.Contains(list.Emails, e => e.Subject == portalSubject);
        Assert.DoesNotContain(list.Emails, e => e.Subject == "Dropped");

        var detail = await rep.GetJsonAsync<OutboxEmailDto>($"/api/outbox/{captured.Id}");
        Assert.Equal("buyer@acme.test", detail!.ToEmail);
        Assert.Contains("http://app.test/q/x", detail.HtmlBody);

        var customer = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/outbox")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"/api/outbox/{Guid.NewGuid()}")).StatusCode);
    }
}
