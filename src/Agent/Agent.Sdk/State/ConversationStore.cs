using Agent.Sdk.Gateways;
using Agent.Sdk.Identity;
using Microsoft.Extensions.Options;

namespace Agent.Sdk.State;

/// <summary>
/// Where a conversation stands.
/// </summary>
public enum ConversationState
{
    /// <summary>The agent is working on it.</summary>
    Active,

    /// <summary>Handed to a person; the agent does not continue until a person returns it (AR-F15).</summary>
    HandedOff,

    /// <summary>The handoff was not acknowledged in time; the user was told to wait (AR-F14 hold).</summary>
    Held,

    /// <summary>Closed safely with next steps for the user (AR-F14 closure).</summary>
    Closed,
}

/// <summary>
/// One conversation with one person.
/// </summary>
/// <param name="Id">Conversation id.</param>
/// <param name="Persona">The person's persona.</param>
/// <param name="Messages">Messages after the system prompt, oldest first.</param>
/// <param name="State">Where it stands.</param>
/// <param name="HandoffId">The open handoff, if any.</param>
/// <param name="Notice">What the user is told while a person has the task.</param>
public sealed record Conversation(
    string Id,
    string Persona,
    IReadOnlyList<ChatMessage> Messages,
    ConversationState State = ConversationState.Active,
    string? HandoffId = null,
    string? Notice = null);

/// <summary>
/// Conversation state (AR-F06, AR-05): sealed with the agent's key, bound to the agent, the person and the conversation,
/// expiring with the session, deletable per person, and audited on every read, write and deletion. Storage keys hold a
/// keyed pseudonym of the person, never the identifier.
/// </summary>
/// <param name="blobs">Sealed storage.</param>
/// <param name="audit">Context audit.</param>
/// <param name="options">Agent options.</param>
public sealed class ConversationStore(SealedBlobs blobs, ContextAudit audit, IOptions<AgentOptions> options)
{
    private readonly AgentOptions _options = options.Value;

    /// <summary>
    /// Reads a conversation of the caller.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="id">Conversation id.</param>
    /// <returns>The conversation, or a new one.</returns>
    public async Task<Conversation> GetAsync(AgentCaller caller, string id)
    {
        var conversation = await LoadAsync(caller.SubjectKey, id);
        audit.Record(caller, ContextAudit.Read, id);
        return conversation ?? new Conversation(id, caller.Persona, []);
    }

    /// <summary>
    /// Writes a conversation of the caller, keeping the newest messages only.
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <param name="conversation">Conversation.</param>
    /// <returns>A task completing when stored.</returns>
    public async Task SaveAsync(AgentCaller caller, Conversation conversation)
    {
        await StoreAsync(caller.SubjectKey, conversation);
        audit.Record(caller, ContextAudit.Write, conversation.Id);
    }

    /// <summary>
    /// Deletes everything held for a person (AR-05 deletion on request).
    /// </summary>
    /// <param name="caller">The person.</param>
    /// <returns>How many conversations were deleted.</returns>
    public async Task<int> DeleteAsync(AgentCaller caller)
    {
        var deleted = await blobs.Blobs.DeleteIndexAsync(Index(caller.SubjectKey));
        audit.Record(caller, ContextAudit.Delete, null);
        return deleted;
    }

    /// <summary>
    /// Reads a conversation by the person's key, for a handoff step the person is not present for.
    /// </summary>
    /// <param name="subjectKey">The person's key.</param>
    /// <param name="id">Conversation id.</param>
    /// <returns>The conversation, or <c>null</c> once it expired.</returns>
    public Task<Conversation?> LoadAsync(string subjectKey, string id) => blobs.GetAsync<Conversation>(Key(subjectKey, id));

    /// <summary>
    /// Writes a conversation by the person's key, keeping the newest messages only.
    /// </summary>
    /// <param name="subjectKey">The person's key.</param>
    /// <param name="conversation">Conversation.</param>
    /// <returns>A task completing when stored.</returns>
    public Task StoreAsync(string subjectKey, Conversation conversation)
    {
        var max = _options.Conversation.MaxMessages;
        var kept = conversation.Messages.Count > max ? conversation with { Messages = [.. conversation.Messages.Skip(conversation.Messages.Count - max)] } : conversation;
        return blobs.SetAsync(Key(subjectKey, conversation.Id), kept, Index(subjectKey), _options.Conversation.Ttl);
    }

    /// <summary>
    /// The storage key of a conversation.
    /// </summary>
    private string Key(string subjectKey, string id) => $"{Index(subjectKey)}:{blobs.Pseudonym(id)}";

    /// <summary>
    /// The index key of a person.
    /// </summary>
    private string Index(string subjectKey) => $"agent:{_options.Key}:subject:{blobs.Pseudonym(subjectKey)}";
}
