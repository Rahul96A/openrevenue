using Bogus;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Infrastructure.Persistence.Seed;

/// <summary>
/// Deterministic CRM demo data (fixed Bogus seed, hand-written B2B copy — never LLM-generated):
/// 40 companies, 120 contacts, 60 deals across every stage, and a realistic activity timeline
/// with open/overdue tasks for each seller. Dates are relative to "now" so the demo always looks current.
/// </summary>
public sealed class DemoCrmSeeder(AppDbContext db, TimeProvider clock)
{
    public const int RandomSeed = 20261126;
    public const int CompanyCount = 40;
    public const int ContactCount = 120;
    public const int DealCount = 60;

    private static readonly string[] Industries =
        ["Software", "Manufacturing", "Healthcare", "Financial Services", "Retail", "Logistics", "Education", "Media", "Energy", "Hospitality"];

    private static readonly (string Country, string[] Cities, int Weight)[] Locations =
    [
        ("US", ["New York", "Austin", "Chicago", "Seattle", "Denver", "Boston", "Atlanta", "San Diego"], 6),
        ("GB", ["London", "Manchester", "Bristol"], 2),
        ("DE", ["Berlin", "Munich", "Hamburg"], 1),
        ("CA", ["Toronto", "Vancouver"], 1),
    ];

    private static readonly string[] JobTitles =
    [
        "VP of Finance", "Controller", "Head of Revenue Operations", "Procurement Manager", "CFO", "Director of Sales",
        "IT Manager", "Operations Director", "Billing Specialist", "COO", "Head of Customer Success", "Finance Manager",
    ];

    private static readonly string[] DealThemes =
    [
        "Platform subscription", "Pro seats expansion", "Enterprise plan", "Analytics add-on", "Onboarding & training",
        "Annual renewal", "API access tier", "Premium support upgrade",
    ];

    private static readonly string[] LostReasons =
    [
        "Chose a competitor", "Budget frozen for this fiscal year", "No decision — champion left", "Missing ERP integration",
    ];

    private static readonly string[] NoteTemplates =
    [
        "Champion confirmed budget is approved. Main concern is migrating historical invoices from spreadsheets.",
        "Finance wants net-45 payment terms and a single consolidated invoice per quarter.",
        "Security review requested: SSO, audit logs and data residency. Sent our security overview.",
        "They currently quote in Word and bill in a separate tool — reconciliation takes three days each month.",
        "Procurement asked for a multi-year option with a price lock. Worth exploring a 2-year term.",
        "Strong interest in automated dunning; their AR over 60 days doubled last quarter.",
        "Decision committee: CFO, Controller and Head of RevOps. Next step is a tailored demo.",
        "Asked whether we support usage-based add-ons alongside seat licences.",
    ];

    private static readonly string[] CallSubjects =
        ["Discovery call", "Pricing walkthrough", "Check-in on evaluation", "Call with finance team", "Negotiation call"];

    private static readonly string[] EmailSubjects =
        ["Sent pricing overview", "Shared case study", "Followed up on proposal", "Sent security questionnaire answers", "Recap of last meeting"];

    private static readonly string[] MeetingSubjects =
        ["Product demo", "Stakeholder workshop", "Technical deep dive", "Executive alignment meeting"];

    private static readonly string[] TaskSubjects =
        ["Follow up on proposal", "Send revised pricing", "Book demo with finance team", "Confirm legal contact", "Prepare renewal options", "Share implementation plan"];

    /// <summary>Seeds CRM data for the tenant currently in context. <paramref name="staff"/> maps seed emails to user ids.</summary>
    public async Task<DemoDataSummary> SeedAsync(IReadOnlyDictionary<string, Guid> staff, CancellationToken cancellationToken)
    {
        var faker = new Faker("en") { Random = new Randomizer(RandomSeed) };
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var startOfToday = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);

        var sam = staff["sam.rivera@northwind.test"];
        var jordan = staff["jordan.lee@northwind.test"];
        var admin = staff["admin@northwind.test"];
        Guid[] ownerPool = [sam, sam, jordan, jordan, admin];
        var names = new Dictionary<Guid, string>
        {
            [sam] = "Sam Rivera",
            [jordan] = "Jordan Lee",
            [admin] = "Avery Admin",
        };

        // ---- Companies -------------------------------------------------------------------------
        var companies = new List<Company>
        {
            Anchor("Acme Corporation", "acme.test", "Manufacturing", "Chicago", "US", 850, sam),
            Anchor("Globex Industries", "globex.test", "Energy", "Austin", "US", 2400, jordan),
            Anchor("Initech", "initech.test", "Software", "Austin", "US", 320, sam),
        };
        var usedNames = companies.Select(c => c.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        while (companies.Count < CompanyCount)
        {
            var name = faker.Company.CompanyName();
            if (!usedNames.Add(name))
            {
                continue;
            }

            var location = faker.Random.WeightedRandom(Locations, Locations.Select(l => (float)l.Weight).ToArray());
            var employees = faker.PickRandom(15, 40, 85, 150, 320, 650, 1200, 2600, 5400);
            var domain = $"{Slug(name)}.example";
            companies.Add(new Company
            {
                Name = name,
                Domain = domain,
                Website = $"https://www.{domain}",
                Industry = faker.PickRandom(Industries),
                EmployeeCount = employees,
                AnnualRevenue = Math.Round(employees * faker.Random.Decimal(90, 260) / 10m) * 10_000m, // nearest 10k
                Phone = faker.Phone.PhoneNumber("+1 ###-###-####"),
                City = faker.PickRandom(location.Cities),
                Country = location.Country,
                Description = faker.Company.CatchPhrase() + ".",
                OwnerId = faker.PickRandom(ownerPool),
            });
        }

        // Accounts were added over the last ~2 years; contacts shortly after their company.
        foreach (var company in companies)
        {
            company.CreatedAt = now.AddDays(-faker.Random.Int(400, 720));
        }

        db.Companies.AddRange(companies);

        // ---- Contacts ------------------------------------------------------------------------
        var contacts = new List<Contact>
        {
            AnchorContact("Riley", "Chen", "buyer@acme.test", "Procurement Manager", companies[0]),
            AnchorContact("Casey", "Nguyen", "ap@globex.test", "Accounts Payable Lead", companies[1]),
            AnchorContact("Drew", "Okafor", "ops@initech.test", "Head of Operations", companies[2]),
        };

        // Two contacts per company minimum, then spread the remainder.
        var perCompany = companies.ToDictionary(c => c.Id, c => contacts.Count(x => x.CompanyId == c.Id));
        var assignments = companies.SelectMany(c => Enumerable.Repeat(c, Math.Max(0, 2 - perCompany[c.Id]))).ToList();
        while (contacts.Count + assignments.Count < ContactCount)
        {
            assignments.Add(faker.PickRandom(companies));
        }

        foreach (var company in assignments)
        {
            var first = faker.Name.FirstName();
            var last = faker.Name.LastName();
            contacts.Add(new Contact
            {
                FirstName = first,
                LastName = last,
                Email = $"{Slug(first)}.{Slug(last)}@{company.Domain}",
                Phone = faker.Phone.PhoneNumber("+1 ###-###-####"),
                JobTitle = faker.PickRandom(JobTitles),
                CompanyId = company.Id,
                OwnerId = company.OwnerId,
            });
        }

        var companyCreated = companies.ToDictionary(c => c.Id, c => c.CreatedAt);
        foreach (var contact in contacts)
        {
            contact.CreatedAt = companyCreated[contact.CompanyId!.Value].AddDays(faker.Random.Int(0, 30));
        }

        db.Contacts.AddRange(contacts);
        var contactsByCompany = contacts.GroupBy(c => c.CompanyId!.Value).ToDictionary(g => g.Key, g => g.ToList());

        // ---- Deals -----------------------------------------------------------------------------
        var stagePlan = new List<DealStage>();
        stagePlan.AddRange(Enumerable.Repeat(DealStage.Qualification, 12));
        stagePlan.AddRange(Enumerable.Repeat(DealStage.Discovery, 10));
        stagePlan.AddRange(Enumerable.Repeat(DealStage.Proposal, 10));
        stagePlan.AddRange(Enumerable.Repeat(DealStage.Negotiation, 8));
        stagePlan.AddRange(Enumerable.Repeat(DealStage.ClosedWon, 14));
        stagePlan.AddRange(Enumerable.Repeat(DealStage.ClosedLost, 6));

        // Anchor deals used by the demo script first, then shuffle the rest across companies.
        var dealSpecs = new List<(Company Company, DealStage Stage, string? Theme)>
        {
            (companies[0], DealStage.Negotiation, "Pro seats expansion"),
            (companies[0], DealStage.ClosedWon, "Platform subscription"),
            (companies[1], DealStage.Proposal, "Enterprise plan"),
            (companies[1], DealStage.ClosedWon, "Annual renewal"),
            (companies[2], DealStage.Discovery, "Analytics add-on"),
            (companies[2], DealStage.ClosedWon, "Platform subscription"),
        };
        foreach (var spec in dealSpecs)
        {
            stagePlan.Remove(spec.Stage);
        }

        foreach (var stage in faker.Random.Shuffle(stagePlan))
        {
            dealSpecs.Add((faker.PickRandom(companies.Skip(3).ToList()), stage, null));
        }

        var deals = new List<Deal>();
        // Spread closed deals so the last 90 days show a realistic mix of wins and losses.
        var recentWon = 0;
        var recentLost = 0;
        var activities = new List<ActivityLog>();
        foreach (var (company, stage, theme) in dealSpecs)
        {
            var contact = faker.PickRandom(contactsByCompany[company.Id]);
            var ownerId = faker.Random.Bool(0.85f) ? company.OwnerId!.Value : faker.PickRandom(ownerPool);
            var amount = faker.Random.Int(8, 240) * 500m;
            var deal = new Deal
            {
                Name = $"{company.Name} — {theme ?? faker.PickRandom(DealThemes)}",
                CompanyId = company.Id,
                PrimaryContactId = contact.Id,
                OwnerId = ownerId,
                Amount = amount,
                Currency = "USD",
            };

            DateTimeOffset createdAt;
            if (stage.IsClosed())
            {
                var recent = stage == DealStage.ClosedWon ? recentWon++ < 5 : recentLost++ < 3;
                var closedAt = now.AddDays(-(recent ? faker.Random.Int(4, 80) : faker.Random.Int(95, 360))).AddHours(-faker.Random.Int(0, 20));
                createdAt = closedAt.AddDays(-faker.Random.Int(20, 90));
                deal.CloseDate = DateOnly.FromDateTime(closedAt.UtcDateTime);
                deal.SetStageHistory(stage, closedAt, stage == DealStage.ClosedLost ? faker.PickRandom(LostReasons) : null);
            }
            else
            {
                var stageChangedAt = now.AddDays(-faker.Random.Int(1, 40));
                createdAt = stageChangedAt.AddDays(-faker.Random.Int(5, 45) * ((int)stage + 1) / 2.0);
                deal.CloseDate = today.AddDays(faker.Random.Int(-12, 120));
                deal.SetStageHistory(stage, stageChangedAt);
            }

            deal.CreatedAt = createdAt;
            deals.Add(deal);
            var actor = names[ownerId];
            var contactName = contact.FullName;

            activities.Add(Entry(ActivityKind.System, "Deal created in Qualification", null, deal, contact, ownerId, actor, createdAt));

            // 1–3 logged touches between creation and the current stage.
            var touches = faker.Random.Int(1, 3);
            for (var i = 0; i < touches; i++)
            {
                var at = Between(faker, createdAt, deal.StageChangedAt);
                var kind = faker.PickRandom(ActivityKind.Call, ActivityKind.Email, ActivityKind.Meeting, ActivityKind.Note);
                var (subject, body) = kind switch
                {
                    ActivityKind.Call => ($"{faker.PickRandom(CallSubjects)} with {contactName}", faker.PickRandom(NoteTemplates)),
                    ActivityKind.Email => (faker.PickRandom(EmailSubjects), (string?)null),
                    ActivityKind.Meeting => ($"{faker.PickRandom(MeetingSubjects)} — {company.Name}", faker.PickRandom(NoteTemplates)),
                    _ => ("Note", faker.PickRandom(NoteTemplates)),
                };
                activities.Add(Entry(kind, subject, body, deal, contact, ownerId, actor, at));
            }

            if (stage != DealStage.Qualification)
            {
                var subject = $"Stage changed: {PreviousStage(stage).Label()} → {stage.Label()}";
                var body = stage == DealStage.ClosedLost ? $"Lost reason: {deal.LostReason}" : null;
                activities.Add(Entry(ActivityKind.StageChange, subject, body, deal, null, ownerId, actor, deal.StageChangedAt));
            }

            // Tasks: open (some overdue) on active deals, completed ones on closed deals.
            if (!stage.IsClosed() && faker.Random.Bool(0.6f))
            {
                var task = Entry(ActivityKind.Task, faker.PickRandom(TaskSubjects), null, deal, contact, ownerId, actor, deal.StageChangedAt);
                task.AssigneeId = ownerId;
                task.DueAt = startOfToday.AddDays(faker.Random.Int(-6, 12)).AddHours(15);
                activities.Add(task);
            }
            else if (stage.IsClosed() && faker.Random.Bool(0.4f))
            {
                var task = Entry(ActivityKind.Task, faker.PickRandom(TaskSubjects), null, deal, contact, ownerId, actor, deal.StageChangedAt.AddDays(-7));
                task.AssigneeId = ownerId;
                task.DueAt = deal.StageChangedAt.AddDays(-2);
                task.CompletedAt = deal.StageChangedAt.AddDays(-3);
                activities.Add(task);
            }
        }

        // A couple of open tasks for the admin persona so their home page isn't empty.
        foreach (var deal in deals.Where(d => !d.Stage.IsClosed()).Take(2))
        {
            var task = Entry(ActivityKind.Task, "Review discount request", "Rep asked for an extra 5% to close this quarter.",
                deal, null, admin, names[admin], now.AddDays(-1));
            task.AssigneeId = admin;
            task.DueAt = startOfToday.AddDays(1).AddHours(12);
            activities.Add(task);
        }

        // Company-level notes on the anchor accounts.
        activities.Add(CompanyNote(companies[0], "Acme is consolidating three regional billing systems; wants one invoice per entity.", sam, names[sam], now.AddDays(-20)));
        activities.Add(CompanyNote(companies[1], "Globex AP team pays by ACH only, net-30. Prefers invoices emailed to the AP inbox.", jordan, names[jordan], now.AddDays(-12)));
        activities.Add(CompanyNote(companies[2], "Initech is cost-sensitive; lead with ROI on time saved in month-end close.", sam, names[sam], now.AddDays(-5)));

        db.Deals.AddRange(deals);
        foreach (var activity in activities)
        {
            activity.CreatedAt = activity.OccurredAt;
        }

        db.Activities.AddRange(activities);
        await db.SaveChangesAsync(cancellationToken);

        return new DemoDataSummary(companies.Count, contacts.Count, deals.Count, activities.Count);

        ActivityLog Entry(ActivityKind kind, string subject, string? body, Deal deal, Contact? contact, Guid actorId, string actorName, DateTimeOffset at) => new()
        {
            Kind = kind,
            Subject = subject,
            Body = body,
            CompanyId = deal.CompanyId,
            DealId = deal.Id,
            ContactId = contact?.Id,
            ActorId = actorId,
            ActorName = actorName,
            OccurredAt = at,
        };
    }

    private static Company Anchor(string name, string domain, string industry, string city, string country, int employees, Guid ownerId) => new()
    {
        Name = name,
        Domain = domain,
        Website = $"https://www.{domain}",
        Industry = industry,
        EmployeeCount = employees,
        AnnualRevenue = employees * 180_000m,
        Phone = "+1 555-010-" + (1000 + employees % 9000).ToString()[..4],
        City = city,
        Country = country,
        Description = $"Key demo account ({industry.ToLowerInvariant()}).",
        OwnerId = ownerId,
    };

    private static Contact AnchorContact(string first, string last, string email, string title, Company company) => new()
    {
        FirstName = first,
        LastName = last,
        Email = email,
        JobTitle = title,
        Phone = "+1 555-010-2000",
        CompanyId = company.Id,
        OwnerId = company.OwnerId,
    };

    private static ActivityLog CompanyNote(Company company, string body, Guid actorId, string actorName, DateTimeOffset at) => new()
    {
        Kind = ActivityKind.Note,
        Subject = "Account note",
        Body = body,
        CompanyId = company.Id,
        ActorId = actorId,
        ActorName = actorName,
        OccurredAt = at,
    };

    private static DealStage PreviousStage(DealStage stage) => stage switch
    {
        DealStage.ClosedWon or DealStage.ClosedLost => DealStage.Negotiation,
        _ => stage - 1,
    };

    private static DateTimeOffset Between(Faker faker, DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            return start;
        }

        var span = end - start;
        return start + TimeSpan.FromMinutes(faker.Random.Double(0.1, 0.9) * span.TotalMinutes);
    }

    private static string Slug(string value) =>
        new string(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()) is { Length: > 0 } slug ? slug : "company";
}
