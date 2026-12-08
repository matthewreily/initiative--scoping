using System.Net;
using System.Text.RegularExpressions;
using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Domain.Enums;
using InitiativeScoping.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using InitiativeScoping.Web;

namespace InitiativeScoping.Integration.Tests;

public class InitiativeTests(WebAppFactory factory) : IClassFixture<WebAppFactory>
{
    private static readonly WebApplicationFactoryClientOptions NoRedirect = new() { AllowAutoRedirect = false };
    private static readonly Regex TokenRegex = new("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"", RegexOptions.Compiled);
    private static readonly Regex DetailsRegex = new("/Initiatives/Details/(\\d+)", RegexOptions.Compiled);

    [Fact]
    public async Task Index_and_create_render()
    {
        var client = factory.CreateClient();
        (await client.GetAsync("/Initiatives")).EnsureSuccessStatusCode();
        var create = await client.GetStringAsync("/Initiatives/Create");
        Assert.Matches("<option selected=\"selected\" value=\"TShirt\">|<option value=\"TShirt\" selected", create);
    }

    [Fact]
    public async Task Viewer_cannot_create_but_can_view()
    {
        await using var viewerFactory = new ViewerOnlyFactory();
        var client = viewerFactory.CreateClient();
        (await client.GetAsync("/Initiatives")).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Initiatives/Create")).StatusCode);
    }

    [Fact]
    public async Task Viewer_who_is_owner_member_still_cannot_edit()
    {
        await using var viewerFactory = new ViewerOnlyFactory();
        int id;
        using (var scope = viewerFactory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var initiative = new Initiative
            {
                Name = "Viewer owned", BusinessUnitId = (await db.BusinessUnits.FirstAsync()).Id, TargetStart = new DateOnly(2026, 1, 1),
                CreatedBy = "dev-user", CreatedAt = DateTimeOffset.UtcNow,
                Members = [new InitiativeMember { UserId = "dev-user", Role = InitiativeMemberRole.Owner }]
            };
            db.Initiatives.Add(initiative);
            await db.SaveChangesAsync();
            id = initiative.Id;
        }

        var client = viewerFactory.CreateClient(NoRedirect);
        var details = await client.GetAsync($"/Initiatives/Details/{id}");
        Assert.Equal(HttpStatusCode.OK, details.StatusCode);
        Assert.DoesNotContain("/Initiatives/AddPhase/", await details.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/Initiatives/Edit/{id}")).StatusCode);
    }

    [Fact]
    public async Task Create_adds_creator_as_owner_and_writes_audit()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Audit test");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var initiative = await db.Initiatives.Include(i => i.Members).SingleAsync(i => i.Id == id);
        Assert.Equal("dev-user", initiative.CreatedBy);
        Assert.Contains(initiative.Members, m => m.UserId == "dev-user" && m.Role == InitiativeMemberRole.Owner);
        Assert.True(await db.AuditEvents.AnyAsync(a => a.Entity == nameof(Initiative) && a.EntityId == id.ToString() && a.Action == "Create"));
    }

    [Fact]
    public async Task Relative_sizing_requires_size_key()
    {
        var client = factory.CreateClient(NoRedirect);
        var response = await PostFormAsync(client, "/Initiatives/Create", "/Initiatives/Create", new()
        {
            ["Name"] = "No size", ["BusinessUnitId"] = (await SeededBusinessUnitIdAsync()).ToString(),
            ["SizingMethod"] = nameof(SizingMethod.TShirt), ["TargetStart"] = "2026-01-05"
        });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Size is required", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Relative_sizing_only_accepts_sizes_with_a_template()
    {
        var client = factory.CreateClient(NoRedirect);
        var buId = (await SeededBusinessUnitIdAsync()).ToString();

        var form = await client.GetStringAsync("/Initiatives/Create");
        Assert.Contains("<select class=\"form-select\" id=\"size-key\"", form);
        Assert.Contains("data-method=\"TShirt\"", form);
        Assert.DoesNotContain("value=\"XXXL\"", form);

        var undefined = await PostFormAsync(client, "/Initiatives/Create", "/Initiatives/Create", new()
        {
            ["Name"] = "Undefined size", ["BusinessUnitId"] = buId,
            ["SizingMethod"] = nameof(SizingMethod.TShirt), ["SizeKey"] = "XXXL", ["TargetStart"] = "2026-01-05"
        });
        Assert.Equal(HttpStatusCode.OK, undefined.StatusCode);
        Assert.Contains("not a defined TShirt size", await undefined.Content.ReadAsStringAsync());

        var defined = await PostFormAsync(client, "/Initiatives/Create", "/Initiatives/Create", new()
        {
            ["Name"] = "Defined size", ["BusinessUnitId"] = buId,
            ["SizingMethod"] = nameof(SizingMethod.TShirt), ["SizeKey"] = "L", ["TargetStart"] = "2026-01-05"
        });
        Assert.Equal(HttpStatusCode.Redirect, defined.StatusCode);
    }

    [Fact]
    public async Task Invalid_inline_add_redisplays_field_errors_and_posted_values()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Inline validation test");
        var details = $"/Initiatives/Details/{id}";

        var addPhase = await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new()
        {
            ["Name"] = "Backwards", ["PlannedStart"] = "2026-04-30", ["PlannedEnd"] = "2026-03-01"
        });
        Assert.Equal(HttpStatusCode.Redirect, addPhase.StatusCode);

        var html = await client.GetStringAsync(details);
        Assert.Contains("data-inline-form-errors", html);
        Assert.Contains("\"form\":\"add-phase-form\"", html);
        Assert.Contains("Planned end must be on or after planned start.", html);
        Assert.Contains("\"Name\":\"Backwards\"", html);
        Assert.DoesNotContain("\"__RequestVerificationToken\":", html);

        // State is one-shot: the next load is clean.
        Assert.DoesNotContain("data-inline-form-errors", await client.GetStringAsync(details));
    }

    [Fact]
    public async Task Phases_and_allocations_produce_priced_forecast()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Forecast test");
        var details = $"/Initiatives/Details/{id}";

        var addPhase = await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new()
        {
            ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30"
        });
        Assert.Equal(HttpStatusCode.Redirect, addPhase.StatusCode);
        Assert.Contains("No allocations yet", await client.GetStringAsync(details));

        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        var addAllocation = await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "2", ["EstimatedHours"] = "100"
        });
        Assert.Equal(HttpStatusCode.Redirect, addAllocation.StatusCode);

        var html = await client.GetStringAsync(details);
        Assert.DoesNotContain("No allocations yet", html);
        // Seeded rate: Senior internal = 60 + 20*3 = 120/h; 2 x 100h x 120 = 24,000
        Assert.Contains("200.0", html);
        Assert.Contains("24,000", html);
        Assert.DoesNotContain("Unpriced", html);
    }

    [Fact]
    public async Task Combination_without_published_rate_is_rejected_when_a_card_is_effective()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Unpriced test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Offshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });

        var html = await client.GetStringAsync(details);
        Assert.Contains("No published rate for that resource type", html);
        Assert.Contains("on 2026-03-01", html);
        Assert.Contains("No allocations yet.", html);
    }

    [Fact]
    public async Task Allocation_form_shows_initiative_business_unit_and_location_dropdown()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "BU form test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });

        Assert.Contains($"/Initiatives/AddAllocation/{id}", await client.GetStringAsync(details));
        var html = await client.GetStringAsync($"/Initiatives/AddAllocation/{id}");
        Assert.Matches("<select[^>]*id=\"BusinessUnitId\"[^>]*>\\s*<option selected=\"selected\" value=\"\\d+\">Boarding</option>", html);
        Assert.Contains("id=\"Location\"", html);
        Assert.Contains("<option selected=\"selected\">Onshore</option>", html);
        Assert.Contains("id=\"rate-preview\"", html);
        Assert.DoesNotContain("No published rate card has any rates yet", html);
    }

    [Fact]
    public async Task Explain_traces_a_priced_line_to_its_rate_card_hours_and_formula()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Explain test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "2", ["EstimatedHours"] = "100"
        });

        var detailsHtml = await client.GetStringAsync(details);
        Assert.Contains($"/Initiatives/Explain/{id}#phase-{phaseId}", detailsHtml);
        Assert.Contains($"/Initiatives/Explain/{id}#allocation-", detailsHtml);
        Assert.Contains("Why this number?", detailsHtml);

        var html = await client.GetStringAsync($"/Initiatives/Explain/{id}");
        Assert.Contains($"id=\"phase-{phaseId}\"", html);
        Assert.Contains("2 × 100.00 h each", html);
        Assert.Contains("200.0 h × $120.00", html);
        Assert.Contains("$24,000", html);
        Assert.Contains("/Admin/RateCards/Details/", html);
        Assert.Contains("2026-03-01 → 2026-04-30 (61 calendar days", html);
        Assert.DoesNotContain("blended", html);
        Assert.DoesNotContain("Unpriced", html);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Initiatives/Explain/999999")).StatusCode);
    }

    [Fact]
    public async Task OnePager_summarises_schedule_forecast_and_budget_without_the_app_chrome()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "One-pager test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "2", ["EstimatedHours"] = "100"
        });

        Assert.Contains($"/Initiatives/OnePager/{id}", await client.GetStringAsync(details));

        var html = await client.GetStringAsync($"/Initiatives/OnePager/{id}");
        Assert.Contains("Initiative one-pager", html);
        Assert.Contains("One-pager test", html);
        Assert.Contains("id=\"print-button\"", html);
        Assert.Contains("id=\"one-pager-phases\"", html);
        Assert.Contains("2026-03-01", html);
        Assert.Contains("$24,000", html);
        Assert.Contains("No baseline yet", html);
        Assert.Contains("No approved budget", html);
        Assert.Contains("Software Engineer", html);
        Assert.Contains("id=\"one-pager-months\"", html);
        Assert.DoesNotContain("class=\"navbar", html);
        Assert.DoesNotContain("skip-link", html);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/Initiatives/OnePager/999999")).StatusCode);
    }

    [Fact]
    public async Task Explain_says_why_a_line_is_unpriced()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Explain unpriced");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2020-03-01", ["PlannedEnd"] = "2020-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Offshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });

        var html = await client.GetStringAsync($"/Initiatives/Explain/{id}");
        Assert.Contains("Unpriced", html);
        Assert.Contains("no rate card covers these dates", html);
        Assert.Contains("1 unpriced (counted as $0)", html);
    }

    [Fact]
    public async Task Any_combination_is_accepted_but_unpriced_when_no_card_prices_the_business_unit_on_the_phase_start()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "No card test");
        var details = $"/Initiatives/Details/{id}";
        // Seeded card is effective from Jan 1 of the current year, so a phase in 2020 has no effective card.
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2020-03-01", ["PlannedEnd"] = "2020-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        var add = await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Offshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });
        Assert.Equal(HttpStatusCode.Redirect, add.StatusCode);

        var html = await client.GetStringAsync(details);
        Assert.Contains("Unpriced", html);
        Assert.Contains("Incomplete", html);
    }

    [Fact]
    public async Task Editing_an_allocation_to_an_unpriced_combination_is_rejected_but_saving_it_unchanged_is_allowed()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Edit allocation test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");
        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });
        int allocationId;
        using (var scope = factory.Services.CreateScope())
        {
            allocationId = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.SingleAsync(a => a.InitiativeId == id)).Id;
        }

        var edit = $"/Initiatives/EditAllocation/{allocationId}";
        var page = await client.GetStringAsync(edit);
        Assert.Contains("Participating business units: <strong>Boarding</strong>", page);
        Assert.Matches("<select[^>]*id=\"BusinessUnitId\"[^>]*name=\"BusinessUnitId\"", page);
        Assert.Matches("<select[^>]*id=\"Location\"[^>]*name=\"Location\"", page);
        Assert.DoesNotMatch("<input[^>]*name=\"Location\"", page);

        var rejected = await PostFormAsync(client, edit, edit, new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Offshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Contains("No published rate for that resource type", await rejected.Content.ReadAsStringAsync());

        var unchanged = await PostFormAsync(client, edit, edit, new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "3", ["EstimatedHours"] = "10"
        });
        Assert.Equal(HttpStatusCode.Redirect, unchanged.StatusCode);
    }

    [Fact]
    public async Task Unpriced_allocation_can_be_moved_to_another_participating_business_unit()
    {
        var client = factory.CreateClient(NoRedirect);
        int partnerId, allocationId, phaseId, typeId;
        using (var seed = factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<AppDbContext>();
            var partner = new BusinessUnit { Name = $"Partner {Guid.NewGuid():N}"[..20] };
            db.BusinessUnits.Add(partner);
            await db.SaveChangesAsync();
            partnerId = partner.Id;
        }

        var create = await PostFormAsync(client, "/Initiatives/Create", "/Initiatives/Create", new()
        {
            ["Name"] = "Move BU test", ["BusinessUnitId"] = (await SeededBusinessUnitIdAsync()).ToString(),
            ["ParticipatingBusinessUnitIds"] = partnerId.ToString(),
            ["SizingMethod"] = nameof(SizingMethod.Direct), ["TargetStart"] = "2026-02-02"
        });
        var id = int.Parse(DetailsRegex.Match(create.Headers.Location!.ToString()).Groups[1].Value);
        await PostFormAsync(client, $"/Initiatives/Details/{id}", $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");

        // Legacy allocation whose combination (Offshore internal) has no published rate.
        using (var seed = factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<AppDbContext>();
            var allocation = new InitiativeAllocation
            {
                InitiativeId = id, PhaseId = phaseId, BusinessUnitId = await SeededBusinessUnitIdAsync(), ResourceTypeId = typeId,
                SeniorityId = 3, Location = "Offshore", ResourcingClassId = ResourcingClass.InternalId, Quantity = 1, EstimatedHours = 10m
            };
            db.InitiativeAllocations.Add(allocation);
            await db.SaveChangesAsync();
            allocationId = allocation.Id;
        }

        var edit = $"/Initiatives/EditAllocation/{allocationId}";
        var moved = await PostFormAsync(client, edit, edit, new()
        {
            ["PhaseId"] = phaseId.ToString(), ["BusinessUnitId"] = partnerId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "3",
            ["Location"] = "Offshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });
        Assert.True(moved.StatusCode == HttpStatusCode.Redirect, await moved.Content.ReadAsStringAsync());

        using var verify = factory.Services.CreateScope();
        var saved = await verify.ServiceProvider.GetRequiredService<AppDbContext>().InitiativeAllocations.SingleAsync(a => a.Id == allocationId);
        Assert.Equal(partnerId, saved.BusinessUnitId);
    }

    [Fact]
    public async Task Edit_allocation_form_posts_the_vendor_select()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Vendor select test");
        await PostFormAsync(client, $"/Initiatives/Details/{id}", $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "Software Engineer");

        int allocationId;
        using (var seed = factory.Services.CreateScope())
        {
            var db = seed.ServiceProvider.GetRequiredService<AppDbContext>();
            var allocation = new InitiativeAllocation
            {
                InitiativeId = id, PhaseId = phaseId, BusinessUnitId = await SeededBusinessUnitIdAsync(), ResourceTypeId = typeId,
                SeniorityId = 3, Location = "Onshore", ResourcingClassId = ResourcingClass.VendorId, Quantity = 1, EstimatedHours = 10m
            };
            db.InitiativeAllocations.Add(allocation);
            await db.SaveChangesAsync();
            allocationId = allocation.Id;
        }

        var html = await client.GetStringAsync($"/Initiatives/EditAllocation/{allocationId}");
        var vendorSelect = Regex.Match(html, "<select [^>]*id=\"VendorId\"[^>]*>").Value;
        Assert.NotEmpty(vendorSelect);
        Assert.DoesNotContain("disabled", vendorSelect);
        Assert.DoesNotContain("data-locked", vendorSelect);
        Assert.DoesNotContain("hasAttribute('data-locked')", html);
    }

    [Fact]
    public async Task Edit_pages_render_as_bare_fragments_for_side_panel_requests_and_full_pages_otherwise()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Panel test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, _) = await FirstPhaseAndTypeAsync(id, "QA Analyst");

        var detailsHtml = await client.GetStringAsync(details);
        Assert.Matches($"<a [^>]*data-panel=\"Edit phase\"[^>]*href=\"/Initiatives/EditPhase/{phaseId}\"|<a [^>]*href=\"/Initiatives/EditPhase/{phaseId}\"[^>]*data-panel=\"Edit phase\"", detailsHtml);
        Assert.Contains("id=\"side-panel\"", detailsHtml);

        var fullPage = await client.GetStringAsync($"/Initiatives/EditPhase/{phaseId}");
        Assert.Contains("class=\"navbar-brand\"", fullPage);
        Assert.Contains("breadcrumb", fullPage);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/Initiatives/EditPhase/{phaseId}");
        request.Headers.Add(SidePanel.Header, "1");
        var fragment = await (await client.SendAsync(request)).Content.ReadAsStringAsync();
        Assert.DoesNotContain("class=\"navbar-brand\"", fragment);
        Assert.DoesNotContain("breadcrumb", fragment);
        Assert.Contains("data-bs-dismiss=\"offcanvas\"", fragment);
        Assert.Contains("__RequestVerificationToken", fragment);

        // Blank name in the panel (no client validation there) must redisplay the form, not crash.
        var token = TokenRegex.Match(fragment).Groups[1].Value;
        using var post = new HttpRequestMessage(HttpMethod.Post, $"/Initiatives/EditPhase/{phaseId}")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token, ["Name"] = "", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30"
            })
        };
        post.Headers.Add(SidePanel.Header, "1");
        var invalid = await client.SendAsync(post);
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        var invalidHtml = await invalid.Content.ReadAsStringAsync();
        Assert.Contains("required", invalidHtml);
        Assert.DoesNotContain("class=\"navbar-brand\"", invalidHtml);
    }

    [Fact]
    public async Task Phase_date_change_records_history_and_phase_with_allocations_cannot_be_deleted()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "History test");
        var details = $"/Initiatives/Details/{id}";
        await PostFormAsync(client, details, $"/Initiatives/AddPhase/{id}", new() { ["Name"] = "Build", ["PlannedStart"] = "2026-03-01", ["PlannedEnd"] = "2026-04-30" });
        var (phaseId, typeId) = await FirstPhaseAndTypeAsync(id, "QA Analyst");
        int vendorId;
        using (var seedScope = factory.Services.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            var vendor = new Vendor { Name = $"Vendor {Guid.NewGuid():N}" };
            seedDb.Vendors.Add(vendor);
            await seedDb.SaveChangesAsync();
            vendorId = vendor.Id;
        }

        var edit = await PostFormAsync(client, $"/Initiatives/EditPhase/{phaseId}", $"/Initiatives/EditPhase/{phaseId}", new()
        {
            ["Name"] = "Build", ["PlannedStart"] = "2026-03-15", ["PlannedEnd"] = "2026-05-15", ["Reason"] = "Vendor delay"
        });
        Assert.Equal(HttpStatusCode.Redirect, edit.StatusCode);

        var invalid = await PostFormAsync(client, $"/Initiatives/EditPhase/{phaseId}", $"/Initiatives/EditPhase/{phaseId}", new()
        {
            ["Name"] = "Build", ["PlannedStart"] = "2026-06-01", ["PlannedEnd"] = "2026-05-01"
        });
        Assert.Equal(HttpStatusCode.OK, invalid.StatusCode);
        Assert.Contains("on or after", await invalid.Content.ReadAsStringAsync());

        await PostFormAsync(client, details, $"/Initiatives/AddAllocation/{id}", new()
        {
            ["PhaseId"] = phaseId.ToString(), ["ResourceTypeId"] = typeId.ToString(), ["SeniorityId"] = "2",
            ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.VendorId.ToString(), ["VendorId"] = vendorId.ToString(), ["Quantity"] = "1", ["EstimatedHours"] = "10"
        });
        await PostFormAsync(client, details, $"/Initiatives/DeletePhase/{phaseId}", new());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var phase = await db.Phases.Include(p => p.DateHistory).SingleAsync(p => p.Id == phaseId);
        var history = Assert.Single(phase.DateHistory);
        Assert.Equal(new DateOnly(2026, 3, 1), history.OldStart);
        Assert.Equal(new DateOnly(2026, 5, 15), history.NewEnd);
        Assert.Equal("Vendor delay", history.Reason);
        Assert.Equal("dev-user", history.ChangedBy);
    }

    [Fact]
    public async Task Apply_size_creates_template_phases_and_allocations_summing_to_conversion_hours()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Sizing test");
        var details = $"/Initiatives/Details/{id}";

        var response = await PostFormAsync(client, details, $"/Initiatives/ApplySize/{id}", new()
        {
            ["Method"] = nameof(SizingMethod.TShirt), ["SizeKey"] = "L", ["Location"] = "Onshore",
            ["ResourcingClassId"] = ResourcingClass.InternalId.ToString(), ["Replace"] = "true"
        });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var initiative = await db.Initiatives.Include(i => i.Phases).Include(i => i.Allocations).SingleAsync(i => i.Id == id);
        Assert.Equal(["Discovery", "Build", "Launch"], initiative.Phases.OrderBy(p => p.Sequence).Select(p => p.Name));
        Assert.Equal(6, initiative.Allocations.Count);
        Assert.Equal(480m, initiative.Allocations.Sum(a => a.Quantity * a.EstimatedHours));
        Assert.All(initiative.Allocations, a => Assert.Equal(70m, a.CapexPercent));
        Assert.Equal(SizingMethod.TShirt, initiative.SizingMethod);
        Assert.Equal("L", initiative.SizeKey);

        var missing = await PostFormAsync(client, details, $"/Initiatives/ApplySize/{id}", new()
        {
            ["Method"] = nameof(SizingMethod.TShirt), ["SizeKey"] = "XXXL", ["Location"] = "Onshore", ["ResourcingClassId"] = ResourcingClass.InternalId.ToString()
        });
        Assert.Equal(HttpStatusCode.Redirect, missing.StatusCode);
        Assert.Contains("No sizing conversion", await client.GetStringAsync(details));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task New_members_default_to_Contributor_and_Owner_can_still_be_chosen(bool owner)
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Default member role");
        var details = $"/Initiatives/Details/{id}";
        var html = await client.GetStringAsync(details);
        var select = Regex.Match(html, "<select[^>]*id=\"role\"[\\s\\S]*?</select>").Value;
        Assert.Matches($"<option(?=[^>]*selected)(?=[^>]*value=\"{(int)InitiativeMemberRole.Contributor}\")[^>]*>Contributor</option>", select);
        var userId = $"member-{Guid.NewGuid():N}";
        Dictionary<string, string> fields = new() { ["UserId"] = userId };
        if (owner) fields["Role"] = nameof(InitiativeMemberRole.Owner);
        Assert.Equal(HttpStatusCode.Redirect, (await PostFormAsync(client, details, $"/Initiatives/AddMember/{id}", fields)).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var member = await db.InitiativeMembers.SingleAsync(m => m.InitiativeId == id && m.UserId == userId);
        Assert.Equal(owner ? InitiativeMemberRole.Owner : InitiativeMemberRole.Contributor, member.Role);
    }

    [Fact]
    public async Task Last_owner_cannot_be_removed()
    {
        var client = factory.CreateClient(NoRedirect);
        var id = await CreateInitiativeAsync(client, "Members test");
        var details = $"/Initiatives/Details/{id}";

        await PostFormAsync(client, details, $"/Initiatives/RemoveMember/{id}", new() { ["userId"] = "dev-user" });
        Assert.Contains("at least one Owner", await client.GetStringAsync(details));

        await PostFormAsync(client, details, $"/Initiatives/AddMember/{id}", new() { ["UserId"] = "alice", ["Role"] = nameof(InitiativeMemberRole.Contributor) });
        Assert.Contains("alice", await client.GetStringAsync(details));
    }

    private async Task<int> CreateInitiativeAsync(HttpClient client, string name)
    {
        var response = await PostFormAsync(client, "/Initiatives/Create", "/Initiatives/Create", new()
        {
            ["Name"] = name, ["BusinessUnitId"] = (await SeededBusinessUnitIdAsync()).ToString(),
            ["SizingMethod"] = nameof(SizingMethod.Direct), ["TargetStart"] = "2026-02-02"
        });
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var match = DetailsRegex.Match(response.Headers.Location!.ToString());
        Assert.True(match.Success, $"Unexpected redirect {response.Headers.Location}");
        return int.Parse(match.Groups[1].Value);
    }

    private async Task<int> SeededBusinessUnitIdAsync()
    {
        using var scope = factory.Services.CreateScope();
        return (await scope.ServiceProvider.GetRequiredService<AppDbContext>().BusinessUnits.FirstAsync(b => b.Name == "Boarding")).Id;
    }

    private async Task<(int PhaseId, int ResourceTypeId)> FirstPhaseAndTypeAsync(int initiativeId, string typeName)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var phaseId = (await db.Phases.FirstAsync(p => p.InitiativeId == initiativeId)).Id;
        var typeId = (await db.ResourceTypes.FirstAsync(t => t.Name == typeName)).Id;
        return (phaseId, typeId);
    }

    private static async Task<HttpResponseMessage> PostFormAsync(HttpClient client, string tokenPage, string postUrl, Dictionary<string, string> fields)
    {
        var html = await client.GetStringAsync(tokenPage);
        var match = TokenRegex.Match(html);
        Assert.True(match.Success, $"No antiforgery token found on {tokenPage}");
        fields["__RequestVerificationToken"] = match.Groups[1].Value;
        return await client.PostAsync(postUrl, new FormUrlEncodedContent(fields));
    }
}
