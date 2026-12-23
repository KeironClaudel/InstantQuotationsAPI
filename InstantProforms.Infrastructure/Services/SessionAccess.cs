using System.Globalization;
using InstantProforms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace InstantProforms.Infrastructure.Services;

public static class SessionAccess
{
    // PostgreSQL timestamps retain microseconds, while .NET ticks represent 100 ns.
    public static string Version(DateTime? updated) =>
        ((updated?.Ticks ?? 0L) / 10).ToString(CultureInfo.InvariantCulture);

    public static async Task<bool> IsCurrentAsync(AppDbContext db, Guid user, Guid company,
        string? role, string? version, CancellationToken ct)
    {
        var current = await db.Users.Where(u => u.Id == user && u.CompanyId == company &&
                u.IsActive && u.Company.IsActive && u.Role.IsActive && u.Role.Name == role)
            .Select(u => new { u.UpdatedAtUtc }).SingleOrDefaultAsync(ct);
        return current is not null && Version(current.UpdatedAtUtc) == (version ?? "0");
    }
}
