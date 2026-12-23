using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Registry.Infrastructure.Persistence;

/// <summary>
/// Classifies PostgreSQL errors surfaced through EF Core so the API can map them to HTTP responses.
/// </summary>
public static class PostgresErrors
{
    /// <summary>
    /// Returns whether a save failed because a unique constraint was violated (e.g. duplicate email or name).
    /// </summary>
    /// <param name="exception">The exception raised by <c>SaveChangesAsync</c>.</param>
    /// <returns><c>true</c> for unique violations.</returns>
    public static bool IsUniqueViolation(Exception exception) =>
        exception is DbUpdateException { InnerException: PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } };
}
