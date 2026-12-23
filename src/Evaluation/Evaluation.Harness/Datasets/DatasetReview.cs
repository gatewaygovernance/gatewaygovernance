namespace Evaluation.Harness.Datasets;

/// <summary>
/// The review of pending items (EV-F15, EV-F16): a named reviewer approves or rejects each one, and the decision, the
/// reviewer and the time stay on the item, so the dataset itself records who let it run.
/// </summary>
public static class DatasetReview
{
    /// <summary>Review status of an item waiting for a reviewer.</summary>
    public const string Pending = "pending";

    /// <summary>Review status of an item that may run.</summary>
    public const string Approved = "approved";

    /// <summary>Review status of an item that may not run.</summary>
    public const string Rejected = "rejected";

    /// <summary>
    /// Records a decision on pending items.
    /// </summary>
    /// <param name="dataset">Dataset.</param>
    /// <param name="itemIds">Items decided.</param>
    /// <param name="reviewer">Reviewer's name.</param>
    /// <param name="approve">Whether they are approved.</param>
    /// <param name="now">Current time.</param>
    /// <returns>The dataset with the decisions.</returns>
    /// <exception cref="InvalidOperationException">When an item is unknown or not pending, or no reviewer is named.</exception>
    public static Dataset Decide(Dataset dataset, IReadOnlyCollection<string> itemIds, string reviewer, bool approve, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(reviewer)) throw new InvalidOperationException("A review needs the reviewer's name.");
        var byId = dataset.Items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        foreach (var id in itemIds)
        {
            if (!byId.TryGetValue(id, out var item)) throw new InvalidOperationException($"No item '{id}' in {dataset.Reference}.");
            if (item.Review != Pending) throw new InvalidOperationException($"{id} is '{item.Review}', not pending.");
        }

        var decided = itemIds.ToHashSet(StringComparer.Ordinal);
        return dataset with
        {
            Items = [.. dataset.Items.Select(i => decided.Contains(i.Id) ? i with { Review = approve ? Approved : Rejected, ReviewedBy = reviewer.Trim(), ReviewedAt = now } : i)],
        };
    }
}
