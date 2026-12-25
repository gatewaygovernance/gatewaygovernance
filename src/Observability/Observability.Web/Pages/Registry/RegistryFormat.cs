using System.Globalization;
using Registry.Contracts.AccessContracts;
using Registry.Contracts.Agents;
using Registry.Contracts.Catalog;

namespace Observability.Web.Pages.Registry;

/// <summary>
/// How registry values read on the pages: dates, waiting times, states and their colours.
/// </summary>
public static class RegistryFormat
{
    /// <summary>Days before a due date at which it is marked.</summary>
    public const int SoonDays = 60;

    /// <summary>Shown for a missing value.</summary>
    public const string None = "—";

    /// <summary>A date in UTC.</summary>
    /// <param name="value">Time.</param>
    /// <returns>The date, or a dash.</returns>
    public static string Date(DateTimeOffset? value) => value?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? None;

    /// <summary>When an agent must be reviewed: its recertification or the end of its approval, whichever is first.</summary>
    /// <param name="recertificationDue">Recertification due, if any.</param>
    /// <param name="expires">End of the approval, if any.</param>
    /// <returns>The earlier time, or <c>null</c>.</returns>
    public static DateTimeOffset? NextReview(DateTimeOffset? recertificationDue, DateTimeOffset? expires) =>
        recertificationDue is { } due && expires is { } end ? (due < end ? due : end) : recertificationDue ?? expires;

    /// <summary>Whole days from now until a time; negative once it has passed.</summary>
    /// <param name="value">Time.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Days.</returns>
    public static int Days(DateTimeOffset value, DateTimeOffset now) => value.UtcDateTime.Date.Subtract(now.UtcDateTime.Date).Days;

    /// <summary>How far away a due date is, in words.</summary>
    /// <param name="value">Time.</param>
    /// <param name="now">Current time.</param>
    /// <returns>Words.</returns>
    public static string Remaining(DateTimeOffset value, DateTimeOffset now) => Days(value, now) switch
    {
        < -1 and var days => $"{-days} days overdue",
        -1 => "1 day overdue",
        0 => "today",
        1 => "in 1 day",
        var days => $"in {days} days",
    };

    /// <summary>State class of a due date: overdue, soon or neither.</summary>
    /// <param name="value">Time, if any.</param>
    /// <param name="now">Current time.</param>
    /// <returns>CSS class.</returns>
    public static string DueClass(DateTimeOffset? value, DateTimeOffset now) => value is not { } due ? string.Empty : Days(due, now) switch
    {
        < 0 => "due-over",
        <= SoonDays => "due-soon",
        _ => string.Empty,
    };

    /// <summary>State class of an agent's lifecycle state.</summary>
    /// <param name="state">State.</param>
    /// <returns>CSS class.</returns>
    public static string Class(LifecycleState state) => state switch
    {
        LifecycleState.Active => "state-healthy",
        LifecycleState.Suspended => "state-failing",
        LifecycleState.Retiring => "state-degraded",
        _ => "state-unknown",
    };

    /// <summary>State class of a contract's status.</summary>
    /// <param name="status">Status.</param>
    /// <returns>CSS class.</returns>
    public static string Class(ContractStatus status) => status switch
    {
        ContractStatus.Approved => "state-healthy",
        ContractStatus.PendingReview or ContractStatus.Reviewed => "state-degraded",
        ContractStatus.Rejected or ContractStatus.Revoked => "state-failing",
        _ => "state-unknown",
    };

    /// <summary>State class of a server's status.</summary>
    /// <param name="status">Status.</param>
    /// <returns>CSS class.</returns>
    public static string Class(ServerStatus status) => status == ServerStatus.Active ? "state-healthy" : "state-unknown";

    /// <summary>State class of a tool's attestation.</summary>
    /// <param name="status">Status.</param>
    /// <returns>CSS class.</returns>
    public static string Class(ToolAttestationStatus status) => status switch
    {
        ToolAttestationStatus.Attested => "state-healthy",
        ToolAttestationStatus.Expired => "state-failing",
        _ => "state-degraded",
    };

    /// <summary>A contract status in words.</summary>
    /// <param name="status">Status.</param>
    /// <returns>Words.</returns>
    public static string Words(ContractStatus status) => status switch
    {
        ContractStatus.PendingReview => "Waiting for review",
        ContractStatus.Reviewed => "Waiting for approval",
        _ => status.ToString(),
    };

    /// <summary>A count with its noun.</summary>
    /// <param name="count">Count.</param>
    /// <param name="noun">Singular noun.</param>
    /// <returns>Text.</returns>
    public static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count} {noun}s";

    /// <summary>Values joined, or a dash.</summary>
    /// <param name="values">Values.</param>
    /// <returns>Text.</returns>
    public static string List(IEnumerable<string>? values) => values is not null && string.Join(", ", values) is { Length: > 0 } text ? text : None;
}
