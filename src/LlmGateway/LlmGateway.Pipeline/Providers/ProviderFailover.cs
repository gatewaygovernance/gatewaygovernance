using LlmGateway.Pipeline.Errors;
using LlmGateway.Pipeline.Model;
using LlmGateway.Pipeline.Routing;
using Microsoft.Extensions.Logging;

namespace LlmGateway.Pipeline.Providers;

/// <summary>
/// Calls a route's bindings in order. A binding that is unreachable, overloaded, failing or slow fails over to the
/// next binding of the same model version; a different model is never tried (resolved question 9). A refusal is not
/// retried elsewhere. Provider bodies are never relayed.
/// </summary>
/// <param name="providers">Adapters.</param>
/// <param name="logger">Logger.</param>
public sealed class ProviderFailover(ModelProviderRegistry providers, ILogger<ProviderFailover> logger)
{
    /// <summary>
    /// Runs a call over the route's bindings until one succeeds.
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="context">Call context, with the route resolved; <see cref="LlmContext.ServedBy"/> is set.</param>
    /// <param name="call">The call.</param>
    /// <returns>The result.</returns>
    /// <exception cref="LlmRejection">When every binding failed or one refused.</exception>
    public async Task<T> CallAsync<T>(LlmContext context, Func<IModelProvider, ProviderBinding, CancellationToken, Task<T>> call)
    {
        UpstreamException? last = null;
        foreach (var binding in context.RequiredRoute.Bindings)
        {
            context.ServedBy = binding;
            try
            {
                return await call(providers.For(binding), binding, context.Http.RequestAborted);
            }
            catch (UpstreamException ex) when (ex.CanFailOver)
            {
                Failed(context, binding, ex);
                last = ex;
            }
            catch (UpstreamException ex)
            {
                throw Rejection(ex);
            }
        }

        throw Rejection(last ?? new UpstreamException(UpstreamFailure.Unavailable, "No binding was tried."));
    }

    /// <summary>
    /// Opens a stream and reads its first event, failing over until a binding starts streaming. Nothing has reached
    /// the agent yet, so failing over is still invisible to it.
    /// </summary>
    /// <param name="context">Call context, with the route resolved.</param>
    /// <param name="request">Chat request.</param>
    /// <returns>The open stream, positioned on its first event (<c>null</c> when the stream was empty).</returns>
    /// <exception cref="LlmRejection">When every binding failed or one refused.</exception>
    public async Task<(IAsyncEnumerator<ChatStreamEvent> Events, ChatStreamEvent? First)> OpenStreamAsync(LlmContext context, ChatRequest request)
    {
        UpstreamException? last = null;
        foreach (var binding in context.RequiredRoute.Bindings)
        {
            context.ServedBy = binding;
            var events = providers.For(binding).StreamAsync(binding, request, context.Http.RequestAborted).GetAsyncEnumerator(context.Http.RequestAborted);
            try
            {
                return (events, await events.MoveNextAsync() ? events.Current : null);
            }
            catch (UpstreamException ex) when (ex.CanFailOver)
            {
                await events.DisposeAsync();
                Failed(context, binding, ex);
                last = ex;
            }
            catch (UpstreamException ex)
            {
                await events.DisposeAsync();
                throw Rejection(ex);
            }
        }

        throw Rejection(last ?? new UpstreamException(UpstreamFailure.Unavailable, "No binding was tried."));
    }

    /// <summary>
    /// Maps a provider failure to the refusal the agent sees.
    /// </summary>
    /// <param name="failure">Failure.</param>
    /// <returns>The refusal.</returns>
    public static LlmRejection Rejection(UpstreamException failure) => failure.Failure switch
    {
        UpstreamFailure.Timeout => new LlmRejection(504, LlmReasons.UpstreamTimeout, "The model provider did not answer in time."),
        UpstreamFailure.Refused => LlmRejection.BadGateway(LlmReasons.UpstreamError, $"The model provider refused the request (status {failure.Status})."),
        _ => LlmRejection.Unavailable(LlmReasons.UpstreamUnavailable, "The model provider is unavailable."),
    };

    /// <summary>
    /// Records a failed attempt before the next binding is tried: a timed-out one is kept for budget settlement.
    /// </summary>
    private void Failed(LlmContext context, ProviderBinding binding, UpstreamException ex)
    {
        Log(binding, ex);
        context.FailedOver = true;
        if (ex.Failure == UpstreamFailure.Timeout) context.TimedOutBindings.Add(binding);
    }

    /// <summary>
    /// Logs a failover (binding and status only).
    /// </summary>
    private void Log(ProviderBinding binding, UpstreamException ex) =>
        logger.LogWarning("Provider binding {Binding} for {Model} failed ({Failure}, status {Status}); trying the next binding.", binding.Name, binding.Model, ex.Failure, ex.Status);
}
