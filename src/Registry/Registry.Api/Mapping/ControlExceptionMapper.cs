using Registry.Contracts.Controls;
using Registry.Domain.Controls;

namespace Registry.Api.Mapping;

/// <summary>
/// Maps control exceptions to their wire form.
/// </summary>
public static class ControlExceptionMapper
{
    /// <summary>
    /// Maps a control exception.
    /// </summary>
    /// <param name="exception">The record.</param>
    /// <returns>The response.</returns>
    public static ControlExceptionResponse ToResponse(this ControlException exception) => new(
        exception.Id,
        exception.Reference,
        exception.Component,
        exception.ControlId,
        exception.TargetKind,
        exception.TargetName,
        exception.Reason,
        exception.ExpiresOn,
        exception.Status.ToString(),
        exception.RequestedBy,
        exception.RequestedAt,
        exception.DecidedBy,
        exception.DecidedAt,
        exception.DecisionReason);
}
