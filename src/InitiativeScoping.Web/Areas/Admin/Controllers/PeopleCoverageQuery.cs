using InitiativeScoping.Domain.Entities;
using InitiativeScoping.Infrastructure.Persistence;
using InitiativeScoping.Web.Areas.Admin.Models;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Controllers;

public static class PeopleCoverageQuery
{
    public static IQueryable<PersonListItem> Apply(AppDbContext db, IQueryable<Person> people, string coverage)
    {
        var query = db.Database.IsSqlite()
            ? people.Select(p => new PersonListItem
            {
                Person = p,
                PodPercent = (decimal)Math.Round(db.PodMembers.Where(m => m.PersonId == p.Id && m.Pod!.IsActive).Sum(m => (double?)m.MembershipPercent) ?? 0, 8),
                EntryCount = db.ActualEntries.Count(e => e.PersonId == p.Id)
            })
            : people.Select(p => new PersonListItem
            {
                Person = p,
                PodPercent = db.PodMembers.Where(m => m.PersonId == p.Id && m.Pod!.IsActive).Sum(m => (decimal?)m.MembershipPercent) ?? 0,
                EntryCount = db.ActualEntries.Count(e => e.PersonId == p.Id)
            });
        return coverage switch
        {
            "none" => query.Where(p => p.PodPercent == 0),
            "under" => query.Where(p => p.PodPercent < 100),
            "over" => query.Where(p => p.PodPercent > 100),
            _ => query
        };
    }
}
