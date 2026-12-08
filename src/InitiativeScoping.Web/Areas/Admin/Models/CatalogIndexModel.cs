using System.Globalization;
using InitiativeScoping.Web.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace InitiativeScoping.Web.Areas.Admin.Models;

public record CatalogName
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public bool IsActive { get; init; }
}

public record CatalogListFilter(string Search, string State, int Page, int PageSize, int Total, List<int> Ids)
{
    public PagerModel Pager(IUrlHelper url) => new(Page, PageSize, Total,
        (page, size) => url.Action("Index", new { search = Search, state = State, page, size })!);

    public static async Task<CatalogListFilter> LoadAsync(IQueryable<CatalogName> query, string? search, string? state, int page, int? size, CancellationToken ct)
    {
        search = search?.Trim() ?? "";
        state = state is "inactive" or "all" ? state : "active";
        if (state != "all") query = query.Where(x => x.IsActive == (state == "active"));
        var names = await query.ToListAsync(ct);
        var matches = names.Where(x => search.Length == 0 || CultureInfo.InvariantCulture.CompareInfo.IndexOf(x.Name, search, CompareOptions.IgnoreCase) >= 0)
            .OrderBy(x => x.Name, StringComparer.Create(CultureInfo.InvariantCulture, true)).ThenBy(x => x.Id).ToList();
        var pageSize = Paging.NormalizeSize(size, 25);
        page = Paging.ClampPage(page, matches.Count, pageSize);
        return new(search, state, page, pageSize, matches.Count, matches.Skip((page - 1) * pageSize).Take(pageSize).Select(x => x.Id).ToList());
    }
}

public record CatalogIndexModel<T>(IReadOnlyList<T> Items, CatalogListFilter Filter)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
