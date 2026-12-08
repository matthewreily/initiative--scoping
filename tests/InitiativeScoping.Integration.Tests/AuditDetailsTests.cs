using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Services;
using Microsoft.Extensions.DependencyInjection;

namespace InitiativeScoping.Integration.Tests;

public class AuditDetailsTests
{
    [Fact]
    public void Changes_show_nested_before_after_added_removed_and_only_changed_fields()
    {
        var details = AuditDetails.Parse("""{"Before":{"Name":"Old","IsActive":true,"Stable":1,"Removed":2,"Nested":{"Name":"A"}},"After":{"Name":"New","IsActive":false,"Stable":1,"Added":null,"Nested":{"Name":"B"}},"Reason":"Correction"}""");
        Assert.Contains(new AuditFieldChange("Name", "Old", "New"), details.Fields);
        Assert.Contains(new AuditFieldChange("Nested Name", "A", "B"), details.Fields);
        Assert.Contains(new AuditFieldChange("Is Active", "Yes", "No"), details.Fields);
        Assert.Contains(new AuditFieldChange("Added", "Not recorded", "Not set"), details.Fields);
        Assert.Contains(new AuditFieldChange("Removed", "2", "Not recorded"), details.Fields);
        Assert.Contains(new AuditFieldChange("Reason", null, "Correction"), details.Fields);
        Assert.DoesNotContain(details.Fields, f => f.Field == "Stable");
        Assert.Equal("No field changes recorded.", AuditDetails.Parse("""{"Before":{"Name":"Same"},"After":{"Name":"Same"}}""").Message);
    }

    [Theory]
    [InlineData(null, "No details recorded.")]
    [InlineData("", "No details recorded.")]
    [InlineData("{broken", "Details could not be read.")]
    public void Missing_and_invalid_payloads_are_safe(string? json, string message) => Assert.StartsWith(message, AuditDetails.Parse(json).Message);

    [Theory]
    [InlineData("null", "Not set")]
    [InlineData("[1,2]", "1, 2")]
    [InlineData("\"Message\"", "Message")]
    [InlineData("{\"People\":[\"A\",\"B\"]}", "A, B")]
    public void Non_diff_payloads_are_readable(string json, string value) => Assert.Contains(AuditDetails.Parse(json).Fields, f => f.After == value);

    [Fact]
    public async Task Audit_page_encodes_readable_changes_and_keeps_raw_collapsed()
    {
        await using var f = new WebAppFactory();
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AuditEvents.AddRange(
            new AuditEvent { Entity = "ReadableTest", EntityId = "1", Action = "Update", UserId = "dev-user", DiffJson = """{"Before":{"Name":"Before name"},"After":{"Name":"<script>After name</script>"}}""" },
            new AuditEvent { Entity = "ReadableTest", EntityId = "2", Action = "Update", UserId = "dev-user", DiffJson = "{bad" },
            new AuditEvent { Entity = "ReadableTest", EntityId = "3", Action = "Create", UserId = "dev-user" });
        await db.SaveChangesAsync();
        var html = await f.CreateClient().GetStringAsync("/Audit?entity=ReadableTest");
        Assert.Contains("Before:", html);
        Assert.Contains("After:", html);
        Assert.Contains("Before name", html);
        Assert.Contains("&lt;script&gt;After name&lt;/script&gt;", html);
        Assert.DoesNotContain("<script>After name</script>", html);
        Assert.Contains("<details><summary class=\"small\">Raw</summary>", html);
        Assert.DoesNotContain("<details open", html);
        Assert.Contains("No details recorded.", html);
        Assert.Contains("Details could not be read.", html);
    }
}
